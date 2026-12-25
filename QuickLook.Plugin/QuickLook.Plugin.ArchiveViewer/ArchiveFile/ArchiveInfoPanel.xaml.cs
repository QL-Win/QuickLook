// Copyright © 2017-2026 QL-Win Contributors
//
// This file is part of QuickLook program.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using PureSharpCompress.Archives;
using PureSharpCompress.Common;
using PureSharpCompress.Readers;
using QuickLook.Common.Annotations;
using QuickLook.Common.ExtensionMethods;
using QuickLook.Common.Helpers;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace QuickLook.Plugin.ArchiveViewer.ArchiveFile;

public partial class ArchiveInfoPanel : UserControl, IDisposable, INotifyPropertyChanged
{
    private const int MaxFolderDepth = 32;

    private readonly Dictionary<string, ArchiveFileEntry> _folderEntries = [];
    private readonly Dictionary<string, ArchiveFileEntry> _fileEntries = [];
    private readonly CancellationTokenSource _loadCts = new();
    private volatile bool _disposed;
    private double _loadPercent;
    private ulong _archiveFileSize;
    private string _archiveType = string.Empty;

    public ArchiveInfoPanel(string path)
    {
        InitializeComponent();

        // design-time only
        Resources.MergedDictionaries.Clear();

        lblLoading.Content = ArchiveTranslation.Get("Archive_Loading", "Loading archive…");
        totalSizeLabel.Text = ArchiveTranslation.Get("Archive_Total", "Total");

        BeginLoadArchive(path);
    }

    public double LoadPercent
    {
        get => _loadPercent;
        private set
        {
            if (value == _loadPercent) return;
            _loadPercent = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    ///     Cancels the background listing. Must be called on the UI thread (the plugin calls it from
    ///     <see cref="ViewerWindow" /> cleanup).
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        try
        {
            _loadCts.Cancel();
            _loadCts.Dispose();
        }
        catch (Exception)
        {
            // ignored
        }

        fileListView.Dispose();
        GC.SuppressFinalize(this);
    }

    public event PropertyChangedEventHandler PropertyChanged;

    private async void BeginLoadArchive(string path)
    {
        var token = _loadCts.Token;

        try
        {
            var archiveSize = 0L;

            try
            {
                archiveSize = new FileInfo(path).Length;
            }
            catch (Exception)
            {
                // The archive may have been removed between routing and loading; report it as a load error.
            }

            _archiveFileSize = (ulong)Math.Max(0L, archiveSize);

            var root = await Task.Run(() => LoadArchive(path, token), token).ConfigureAwait(true);

            if (_disposed || token.IsCancellationRequested)
                return;

            ApplyLoadedArchive(root);
        }
        catch (OperationCanceledException)
        {
            // The preview was replaced or closed while the archive was being read.
        }
        catch (CryptographicException e)
        {
            ShowLoadError(e, "Archive_LoadPasswordProtected",
                "This archive is password-protected or has encrypted headers.");
        }
        catch (Exception e)
        {
            ShowLoadError(e, "Archive_LoadFailed",
                "Preview failed. The archive is damaged or unsupported.");
        }
    }

    private ArchiveFileEntry LoadArchive(string path, CancellationToken token)
    {
        _folderEntries.Clear();
        _fileEntries.Clear();

        var root = new ArchiveFileEntry(GetFileNameSafe(path), true);
        _folderEntries.Add(string.Empty, root);

        using var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        var lastProgress = -1.0;

        void ReportProgress()
        {
            ThrowIfCancelled(token);

            if (fileStream.Length <= 0)
                return;

            // Never report 100% before ApplyLoadedArchive runs: the loading overlay is driven by
            // LoadPercent == 100, and archive streams frequently reach their end while entries are still
            // being enumerated (for example tar.gz is already at 100% right after Open).
            var percent = Math.Min(99.0, 100.0 * fileStream.Position / fileStream.Length);

            if (percent - lastProgress < 0.5)
                return;

            lastProgress = percent;
            ReportLoadPercent(percent);
        }

        // ReaderFactory is slow... so limit its usage
        if (IsTarContainer(path))
        {
            using var reader = ReaderFactory.Open(fileStream, new ChardetReaderOptions());

            ThrowIfCancelled(token);
            _archiveType = reader.ArchiveType.ToString();

            while (reader.MoveToNextEntry())
            {
                ThrowIfCancelled(token);
                ReportProgress();
                ProcessByLevel(reader.Entry);
            }
        }
        else
        {
            using var archive = ArchiveFactory.Open(fileStream, new ChardetReaderOptions());

            ThrowIfCancelled(token);
            _archiveType = archive.Type.ToString();

            foreach (var entry in archive.Entries)
            {
                ThrowIfCancelled(token);
                ReportProgress();
                ProcessByLevel(entry);
            }
        }

        // Folder entries do not report their own uncompressed size. Total the children once so the
        // tree can show a useful size for folders as well, and so the archive total is computed from
        // the files only (folders would otherwise be counted twice).
        AggregateFolderSizes(root, token);

        return root;
    }

    private static bool IsTarContainer(string path)
    {
        return path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".tar.bz2", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".tar.lz", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".tar.xz", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Adds one archive entry to the tree. The archive can contain duplicate paths, entries with no
    ///     key, unusual characters or paths whose separators differ from Windows conventions; none of
    ///     these may abort the listing of the remaining entries.
    /// </summary>
    private void ProcessByLevel(IEntry entry)
    {
        if (entry == null)
            return;

        var fragments = GetPathFragments(entry.Key);

        if (fragments.Length == 0)
            return;

        // PAX extended headers are metadata records stored as pseudo-entries in tar archives
        // (for example "././@PaxHeader"); they are not real files and must not appear in the listing.
        var leafName = fragments[fragments.Length - 1];

        if (leafName.StartsWith("@PaxHeader", StringComparison.Ordinal)
         || leafName.StartsWith("@LongLink", StringComparison.Ordinal))
            return;

        var modified = entry.LastModifiedTime ?? default;
        var folderCount = entry.IsDirectory ? fragments.Length : fragments.Length - 1;

        // Extremely deep archive paths are flattened at MaxFolderDepth: this keeps the tree usable and
        // bounds the recursion in GetDepth/AggregateFolderSizes for malicious archives.
        if (folderCount > MaxFolderDepth)
            folderCount = MaxFolderDepth;

        var parentFolder = _folderEntries[string.Empty];
        var parentKey = string.Empty;
        var fullKey = string.Empty;

        for (var i = 0; i < folderCount; i++)
        {
            fullKey = parentKey.Length == 0 ? fragments[i] : parentKey + "\\" + fragments[i];

            if (!_folderEntries.TryGetValue(fullKey, out var folder))
            {
                folder = new ArchiveFileEntry(Extensions.ToDisplayName(fragments[i]), true, parentFolder)
                {
                    ModifiedDate = modified
                };

                _folderEntries[fullKey] = folder;
            }
            else if (folder.ModifiedDate == default && modified != default)
            {
                folder.ModifiedDate = modified;
            }

            parentFolder = folder;
            parentKey = fullKey;
        }

        if (entry.IsDirectory)
            return;

        // Keep a separate key space for files: an archive may contain both a file "x" and a folder
        // "x" (with children "x/y"). The display name is disambiguated by ArchiveFileEntry.
        var fileKey = string.Join("\\", fragments);
        var size = entry.Size > 0 ? (ulong)entry.Size : 0UL;

        if (_fileEntries.TryGetValue(fileKey, out var existing))
        {
            // Some archives store the same path more than once (for example an updated file stored
            // twice). Keep one row per path and use the latest metadata instead of failing the preview.
            existing.Encrypted = entry.IsEncrypted;
            existing.Size = size;

            if (modified != default)
                existing.ModifiedDate = modified;

            return;
        }

        _fileEntries.Add(fileKey, new ArchiveFileEntry(Extensions.ToDisplayName(leafName), false, parentFolder)
        {
            Encrypted = entry.IsEncrypted,
            Size = size,
            ModifiedDate = modified
        });
    }

    private static string GetFileNameSafe(string path)
    {
        try
        {
            var name = Path.GetFileName(path);

            return string.IsNullOrEmpty(name) ? path : name;
        }
        catch (Exception)
        {
            return path;
        }
    }

    private static string[] GetPathFragments(string path)
    {
        if (string.IsNullOrEmpty(path))
            return [];

        var raw = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

        if (raw.Length == 0)
            return [];

        var fragments = new List<string>(raw.Length);

        foreach (var fragment in raw)
        {
            // "." segments are used by tar for the current directory ("./sub/file"); they are not real
            // folder names. ".." and absolute-looking segments are kept for display only (never used
            // for extraction here).
            if (fragment != ".")
                fragments.Add(fragment);
        }

        return fragments.ToArray();
    }

    private ulong AggregateFolderSizes(ArchiveFileEntry entry, CancellationToken token)
    {
        ThrowIfCancelled(token);

        if (!entry.IsFolder)
            return entry.Size;

        ulong total = 0;

        foreach (var child in entry.Children.Keys)
        {
            var childSize = AggregateFolderSizes(child, token);
            total = childSize > ulong.MaxValue - total ? ulong.MaxValue : total + childSize;
        }

        entry.Size = total;
        return total;
    }

    private void ApplyLoadedArchive(ArchiveFileEntry root)
    {
        // Root is stored in the folder map; every other folder plus every unique file path is counted.
        var folders = _folderEntries.Count - 1;
        var files = _fileEntries.Count;
        var totalUncompressed = root.Size;
        var totalForDisplay = totalUncompressed > (ulong)long.MaxValue
            ? long.MaxValue
            : (long)totalUncompressed;

        fileListView.SetDataContext(root.Children.Keys);

        var summaryParts = new List<string>
        {
            $"{_archiveType} {ArchiveTranslation.Get("Archive_ArchiveWord", "archive")}"
        };

        if (folders > 0)
        {
            summaryParts.Add(string.Format(
                ArchiveTranslation.Get("Archive_FoldersLabel", "Folders: {0}"), folders));
        }

        if (files > 0)
        {
            summaryParts.Add(string.Format(
                ArchiveTranslation.Get("Archive_FilesLabel", "Files: {0}"), files));
        }

        archiveCount.Text = string.Join("  ·  ", summaryParts);
        archiveSizeC.Text = string.Format(
            ArchiveTranslation.Get("Archive_CompressedSize", "Compressed size: {0}"),
            ((long)_archiveFileSize).ToPrettySize(2));
        totalSizeLabel.Text = ArchiveTranslation.Get("Archive_Total", "Total");
        totalSizeValue.Text = totalForDisplay.ToPrettySize(2);

        var isEmpty = folders == 0 && files == 0;

        emptyText.Text = ArchiveTranslation.Get("Archive_Empty", "This archive is empty.");
        emptyText.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;

        LoadPercent = 100d;
    }

    private void ShowLoadError(Exception e, string translationKey, string fallback)
    {
        try
        {
            ProcessHelper.WriteLog(e.ToString());
        }
        catch (Exception)
        {
            // Logging must never turn a corrupt archive into an unhandled exception.
        }

        if (_disposed)
            return;

        void ShowError()
        {
            if (_disposed)
                return;

            try
            {
                // Force the loading/error overlay to stay visible even if progress had reached its cap.
                LoadPercent = 0d;
                lblLoading.Content = ArchiveTranslation.Get(translationKey, fallback);
                loadingBar.Visibility = Visibility.Collapsed;
            }
            catch (Exception)
            {
                // The window may already be closing.
            }
        }

        try
        {
            if (Dispatcher.CheckAccess())
                ShowError();
            else
                Dispatcher.BeginInvoke(new Action(ShowError));
        }
        catch (Exception)
        {
            // The dispatcher may already be shutting down.
        }
    }

    private void ReportLoadPercent(double percent)
    {
        if (_disposed)
            return;

        try
        {
            if (Dispatcher.CheckAccess())
            {
                LoadPercent = percent;
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_disposed)
                        LoadPercent = percent;
                }));
            }
        }
        catch (Exception)
        {
            // The dispatcher may already be shutting down.
        }
    }

    private void ThrowIfCancelled(CancellationToken token)
    {
        if (_disposed || token.IsCancellationRequested)
            throw new OperationCanceledException(token);
    }

    [NotifyPropertyChangedInvocator]
    protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
