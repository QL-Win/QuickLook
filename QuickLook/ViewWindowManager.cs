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

using QuickLook.Common.ExtensionMethods;
using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin;
using QuickLook.Helpers;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace QuickLook;

public enum PreviewResult
{
    Opened,
    Unchanged,
    NotFound,
    Filtered,
}

public class ViewWindowManager : IDisposable
{
    private sealed class PendingPreparation
    {
        private int _cancelled;

        public PendingPreparation(ViewerWindow window, PreparingPreview preview)
        {
            Window = window;
            Preview = preview;
            Cancellation = new CancellationTokenSource();
        }

        public ViewerWindow Window { get; }
        public PreparingPreview Preview { get; }
        public CancellationTokenSource Cancellation { get; }
        public bool IsCancelled => Volatile.Read(ref _cancelled) != 0;

        public void Cancel()
        {
            if (Interlocked.Exchange(ref _cancelled, 1) != 0)
                return;

            try
            {
                Cancellation.Cancel();
            }
            catch (Exception)
            {
                // ignored
            }
        }
    }

    private static ViewWindowManager _instance;

    private string _invokedPath = string.Empty;
    private string _previewPath = string.Empty;
    private string _materializedTempFile;
    private PendingPreparation _pendingPreparation;
    private ViewerWindow _viewerWindow;
    private bool _isReplacingFailedWindow;
    private nint _lastExplorerHwnd; // Explorer window focused before the preview opened

    internal ViewWindowManager()
    {
        InitNewViewerWindow();
    }

    /// <summary>
    /// Raised on the UI thread after a new path starts loading in the managed viewer window.
    /// </summary>
    internal event Action PreviewInvoked;

    /// <summary>
    /// Raised on the UI thread after the managed viewer window closes.
    /// </summary>
    internal event Action PreviewClosed;

    /// <summary>
    /// Raised on the UI thread after the managed viewer window is pinned and stops being managed.
    /// </summary>
    internal event Action PreviewDetached;

    internal bool IsPreviewVisible => _viewerWindow.IsVisible;

    internal string InvokedPath => _invokedPath;

    public void Dispose()
    {
        CancelPendingMaterialization();
        ReleasePreviousMaterializedFile();
        StopFocusMonitor();
    }

    public void RunAndClosePreview()
    {
        if (!_viewerWindow.IsVisible)
            return;

        // if the current focus is in Desktop or explorer windows, just close the preview window and leave the task to System.
        var focus = NativeMethods.QuickLook.GetFocusedWindowType();
        if (focus != NativeMethods.QuickLook.FocusedWindowType.Invalid)
        {
            StopFocusMonitor();
            _viewerWindow.Close();
            return;
        }

        // if the focus is in the preview window, run it
        if (!WindowHelper.IsForegroundWindowBelongToSelf())
            return;

        StopFocusMonitor();
        _viewerWindow.RunAndClose();
    }

    public void ClosePreview()
    {
        if (!_viewerWindow.IsVisible)
            return;

        StopFocusMonitor();
        _viewerWindow.Close();
    }

    public void TogglePreview(string path = null, string options = null)
    {
        if (string.IsNullOrEmpty(path))
            path = NativeMethods.QuickLook.GetCurrentSelection();

        if (!string.IsNullOrEmpty(options))
            InvokePreviewWithOption(path, options);
        else
            if (_viewerWindow.IsVisible && (string.IsNullOrEmpty(path) || NativeMethods.VirtualItemInfo.IsSameItem(path, _invokedPath)))
                ClosePreview();
            else
                InvokePreview(path);
    }

    private void RunFocusMonitor()
    {
        FocusMonitor.GetInstance().Start();
    }

    private void StopFocusMonitor()
    {
        FocusMonitor.GetInstance().Stop();
    }

    public void RefocusAndSendKey(string sendKey)
    {
        if (!_viewerWindow.IsVisible || _lastExplorerHwnd == 0)
            return;

        // The pipe message is writable by any process in the session: accept only
        // the four arrow tokens instead of arbitrary SendKeys syntax.
        if (sendKey != "{UP}" && sendKey != "{DOWN}" && sendKey != "{LEFT}" && sendKey != "{RIGHT}")
            return;

        // Return focus to Explorer, keep tracking file changes, forward the key.
        if (!NativeMethods.User32.SetForegroundWindow(_lastExplorerHwnd))
            return;

        RunFocusMonitor();

        System.Windows.Forms.SendKeys.SendWait(sendKey);
    }

    internal void ForgetCurrentWindow()
    {
        StopFocusMonitor();

        var window = _viewerWindow;
        window.Pinned = true;

        // Transfer the pending preparation and any materialized copy to the pinned window: it is now
        // detached from the manager, so a later preview in the new managed window must not cancel the
        // preparation or schedule deletion of the file the pinned window is still showing.
        var session = _pendingPreparation;

        if (session != null && session.Window == window)
        {
            _pendingPreparation = null;
            window.Closed += (sender, e) => session.Cancel();
        }

        var pinnedTempFile = _materializedTempFile;

        if (!string.IsNullOrEmpty(pinnedTempFile))
        {
            _materializedTempFile = null;
            window.Closed += (sender, e) => ScheduleTempFileCleanup(pinnedTempFile);
        }

        InitNewViewerWindow();

        PreviewDetached?.Invoke();
    }

    public void SwitchPreview(string path = null)
    {
        if (!_viewerWindow.IsVisible)
            return;

        if (string.IsNullOrEmpty(path))
            path = NativeMethods.QuickLook.GetCurrentSelection();

        if (string.IsNullOrEmpty(path))
            return;

        InvokePreview(path);
    }

    public void InvokePreviewWithOption(string path = null, string options = null)
    {
        InvokePreview(path);

        if (string.IsNullOrWhiteSpace(options)) return;

        var cli = new CommandLineParser(options.Split(','));

        ApplyPreviewOptions(cli.Has("top"), cli.Has("pin"));
    }

    internal void ApplyPreviewOptions(bool topmost, bool pin)
    {
        if (topmost)
        {
            _viewerWindow.Topmost = true;
            _viewerWindow.buttonTop.Tag = "Top";
        }
        if (pin)
        {
            _viewerWindow.Pinned = true;
            ForgetCurrentWindow();
        }
    }

    private static bool IsPureClsid(string path) =>
        path?.StartsWith("::{", StringComparison.Ordinal) == true &&
        Guid.TryParseExact(path.Substring(2), "B", out _);

    private static bool IsPhysicalPathPreviewable(string path) =>
        Directory.Exists(path) || (File.Exists(path) && ExtensionFilterHelper.IsExtensionAllowed(path));

    public PreviewResult InvokePreview(string path = null)
    {
        if (string.IsNullOrEmpty(path))
            path = NativeMethods.QuickLook.GetCurrentSelection();

        if (string.IsNullOrEmpty(path))
            return PreviewResult.NotFound;

        if (NativeMethods.VirtualItemInfo.IsVirtual(path))
        {
            if (_viewerWindow.IsVisible && NativeMethods.VirtualItemInfo.IsSameItem(path, _invokedPath))
                return PreviewResult.Unchanged;

            // #1995 hands MTP selections over as ::QL_VIRTUAL plus the absolute PIDL. Files are copied
            // through the preparing panel; folders and oversized items stay on the info panel.
            if (NativeMethods.VirtualItemInfo.TryParse(path, out var virtualItem)
                && virtualItem.CanMaterialize
                && IsDisplayNameAllowed(virtualItem.EffectiveName))
            {
                ShowPreparingPreview(path);
                PreviewInvoked?.Invoke();
                return PreviewResult.Opened;
            }

            if (NativeMethods.VirtualItemInfo.TryParse(path, out virtualItem)
                && !virtualItem.IsFolder
                && !IsDisplayNameAllowed(virtualItem.EffectiveName))
                return PreviewResult.Filtered;

            ShowPreview(path, path, useDefaultPlugin: false);
            PreviewInvoked?.Invoke();
            return PreviewResult.Opened;
        }

        var isDirectory = Directory.Exists(path);

        if (!isDirectory && !File.Exists(path))
        {
            if (IsPureClsid(path))
            {
                // Recycle Bin / This PC / ... are handled by CLSIDViewer.
                if (_viewerWindow.IsVisible && NativeMethods.VirtualItemInfo.IsSameItem(path, _invokedPath))
                    return PreviewResult.Unchanged;

                ShowPreview(path, path, useDefaultPlugin: false);
                PreviewInvoked?.Invoke();
                return PreviewResult.Opened;
            }

            if (_viewerWindow.IsVisible && NativeMethods.VirtualItemInfo.IsSameItem(path, _invokedPath))
                return PreviewResult.Unchanged;

            // A shell parsing name (MTP phone, zip folder, ...) or another non-Win32 path: show the
            // placeholder immediately and let the background worker resolve the item. The UI dispatcher
            // never walks the shell namespace. Unresolvable plain paths are dropped by the worker.
            ShowPreparingPreview(path);
            PreviewInvoked?.Invoke();
            return PreviewResult.Opened;
        }

        if (!isDirectory && !ExtensionFilterHelper.IsExtensionAllowed(path))
            return PreviewResult.Filtered;

        if (_viewerWindow.IsVisible && NativeMethods.VirtualItemInfo.IsSameItem(path, _invokedPath))
            return PreviewResult.Unchanged;

        ShowPreview(path, path, useDefaultPlugin: false);
        PreviewInvoked?.Invoke();
        return PreviewResult.Opened;
    }

    /// <summary>
    ///     Shows a preview that needs no shell copy (a local file/folder, an info panel item, ...).
    /// </summary>
    private void ShowPreview(string invokedPath, string previewPath, bool useDefaultPlugin)
    {
        CancelPendingMaterialization();
        ReleasePreviousMaterializedFile();

        _invokedPath = invokedPath;
        _previewPath = previewPath;

        // Remember which Explorer window had focus, for arrow-key navigation.
        _lastExplorerHwnd = NativeMethods.User32.GetForegroundWindow();

        RunFocusMonitor();

        var matchedPlugin = useDefaultPlugin
            ? CreateDefaultPluginInstance()
            : PluginManager.GetInstance().FindMatch(previewPath);

        BeginShowInWindow(_viewerWindow, previewPath, matchedPlugin, invokedPath);
    }

    /// <summary>
    ///     Shows the info panel immediately and copies the shell item on a background STA worker. The
    ///     copy result replaces the placeholder only when this request is still active for its window.
    /// </summary>
    private void ShowPreparingPreview(string shellPath)
    {
        CancelPendingMaterialization();
        ReleasePreviousMaterializedFile();

        var preparing = new PreparingPreview();

        _invokedPath = shellPath;
        _previewPath = shellPath;

        // Remember which Explorer window had focus, for arrow-key navigation.
        _lastExplorerHwnd = NativeMethods.User32.GetForegroundWindow();

        RunFocusMonitor();
        BeginShowNewWindow(shellPath, preparing);

        var session = new PendingPreparation(_viewerWindow, preparing);
        _pendingPreparation = session;

        StartMaterialization(shellPath, session);
    }

    private void StartMaterialization(string shellPath, PendingPreparation session)
    {
        var token = session.Cancellation.Token;

        var worker = new Thread(() =>
        {
            string tempFile = null;
            var cancelled = false;

            var oleInitialized = false;
            try
            {
                oleInitialized = OleInitialize(IntPtr.Zero) == 0;

                var hasMetadata = ShellItemHelper.TryGetShellItemMetadata(shellPath,
                    out var displayName, out var isFolder, out var knownSize, out _, out _);

                if (hasMetadata && !string.IsNullOrEmpty(displayName))
                    UpdatePreparingInfo(session, displayName);

                if (!hasMetadata && !shellPath.StartsWith("::", StringComparison.Ordinal))
                {
                    // An unresolvable plain path (neither a file, a folder nor a shell namespace name):
                    // drop the placeholder instead of opening the info panel for something that does not exist.
                    PostUnresolvable(session);
                    return;
                }

                var canReadUnknownSize = NativeMethods.VirtualItemInfo.TryParse(shellPath, out var virtualItem)
                    && virtualItem.CanMaterialize
                    && virtualItem.FileSize == null;

                if (!hasMetadata
                 || isFolder
                 || knownSize > ShellItemHelper.MaxMaterializedSize
                 || (knownSize < 0 && !canReadUnknownSize))
                {
                    // Nothing is copied for a folder, an oversized item, or an item whose size is unknown
                    // and that has no PIDL stream to cap the read. The info panel shows the shell metadata.
                    PostCompletion(session, shellPath, null);
                    return;
                }

                tempFile = ShellItemHelper.TryMaterialize(shellPath, token,
                    (copied, expected) => ReportCopyProgress(session, copied, expected));
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
            finally
            {
                // Read the token before disposing its source, then release it.
                cancelled = token.IsCancellationRequested;
                session.Cancellation.Dispose();

                if (oleInitialized)
                    OleUninitialize();
            }

            if (cancelled)
            {
                // Superseded or cancelled: the partial copy is discarded.
                if (!string.IsNullOrEmpty(tempFile))
                    ScheduleTempFileCleanup(tempFile);

                return;
            }

            PostCompletion(session, shellPath, tempFile);
        })
        {
            IsBackground = true,
            Name = "QuickLook shell item copy"
        };

        // Shell.Application and IFileOperation expect an STA thread.
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    private void CompleteMaterialization(string invokedPath, string tempFile, PendingPreparation session)
    {
        if (_pendingPreparation == session)
            _pendingPreparation = null;

        var ownerWindow = session.Window;

        if (string.IsNullOrEmpty(tempFile) || !File.Exists(tempFile))
        {
            // The copy failed (timeout, device disconnected, ...). Never hand a partial file to a plugin:
            // show the shell metadata instead.
            CompleteWithDefaultPlugin(invokedPath, ownerWindow);
            return;
        }

        if (!ExtensionFilterHelper.IsExtensionAllowed(tempFile))
        {
            ShellItemHelper.TryDeleteTempFile(tempFile);
            CompleteWithDefaultPlugin(invokedPath, ownerWindow);
            return;
        }

        var matchedPlugin = PluginManager.GetInstance().FindMatch(tempFile);

        if (matchedPlugin is Plugin.InfoPanel.Plugin)
        {
            // No plugin can preview this file; the info panel shows the real shell metadata, so the
            // temporary copy is not needed at all.
            ShellItemHelper.TryDeleteTempFile(tempFile);
            CompleteWithDefaultPlugin(invokedPath, ownerWindow);
            return;
        }

        if (ownerWindow == _viewerWindow)
        {
            ReleasePreviousMaterializedFile();

            _invokedPath = invokedPath;
            _previewPath = tempFile;
            _materializedTempFile = tempFile;

            RunFocusMonitor();
        }
        else
        {
            // The preparation window was pinned (and detached from the manager) while the copy was
            // running. Keep this temporary copy alive until the detached window closes.
            var tempFileToDelete = tempFile;
            ownerWindow.Closed += (sender, e) => ScheduleTempFileCleanup(tempFileToDelete);
        }

        // The fallback info panel for a failed plugin should show the original shell item instead of the
        // temporary copy created for it.
        BeginShowInWindow(ownerWindow, tempFile, matchedPlugin, invokedPath);
    }

    private void CompleteWithDefaultPlugin(string invokedPath, ViewerWindow ownerWindow)
    {
        if (ownerWindow == _viewerWindow)
        {
            ShowPreview(invokedPath, invokedPath, useDefaultPlugin: true);
            return;
        }

        BeginShowInWindow(ownerWindow, invokedPath, CreateDefaultPluginInstance(), invokedPath);
    }

    private void ReportCopyProgress(PendingPreparation session, long copiedBytes, long expectedBytes)
    {
        if (session.IsCancelled)
            return;

        var status = expectedBytes > 0
            ? $"Preparing preview… {copiedBytes.ToPrettySize(2)} of {expectedBytes.ToPrettySize(2)}"
            : $"Preparing preview… {copiedBytes.ToPrettySize(2)}";

        var dispatcher = Application.Current?.Dispatcher;

        dispatcher?.BeginInvoke(new Action(() =>
        {
            if (!session.IsCancelled && session.Window.IsVisible)
                session.Preview.SetStatus(status);
        }));
    }

    /// <summary>
    ///     Applies the result of the background preparation on the UI thread, but only when this request is
    ///     still active and the window that owns the preparation is still open.
    /// </summary>
    private void PostCompletion(PendingPreparation session, string shellPath, string tempFile)
    {
        var dispatcher = Application.Current?.Dispatcher;

        if (dispatcher == null)
            return;

        dispatcher.BeginInvoke(new Action(() =>
        {
            if (session.IsCancelled || !session.Window.IsVisible)
            {
                // A newer preview replaced the managed placeholder (or the window was closed) while this
                // copy was running.
                if (!string.IsNullOrEmpty(tempFile))
                    ScheduleTempFileCleanup(tempFile);

                return;
            }

            CompleteMaterialization(shellPath, tempFile, session);
        }));
    }

    private void PostUnresolvable(PendingPreparation session)
    {
        var dispatcher = Application.Current?.Dispatcher;

        dispatcher?.BeginInvoke(new Action(() =>
        {
            if (session.IsCancelled || !session.Window.IsVisible)
                return;

            if (session.Window == _viewerWindow && _pendingPreparation != session)
                return;

            if (_pendingPreparation == session)
                _pendingPreparation = null;

            // Drop the placeholder without showing a preview for a path that does not exist.
            session.Window.Close();
        }));
    }

    /// <summary>
    ///     Updates the placeholder title/name once the background resolution knows the shell display name.
    /// </summary>
    private void UpdatePreparingInfo(PendingPreparation session, string displayName)
    {
        if (session.IsCancelled)
            return;

        var dispatcher = Application.Current?.Dispatcher;

        dispatcher?.BeginInvoke(new Action(() =>
        {
            if (session.IsCancelled || !session.Window.IsVisible)
                return;

            session.Preview.SetTitle(displayName);
            session.Preview.SetDisplayName(displayName);
        }));
    }

    /// <summary>
    ///     Cancels the managed shell item copy that is currently running, if any. A pinned (detached)
    ///     window owns its own preparation and is only cancelled when that window closes.
    /// </summary>
    private void CancelPendingMaterialization()
    {
        var session = _pendingPreparation;
        _pendingPreparation = null;

        session?.Cancel();
    }

    /// <summary>
    ///     Drops the temporary copy owned by the managed preview that is being replaced. The previous
    ///     plugin may still be reading that file asynchronously, so removal is deferred.
    /// </summary>
    private void ReleasePreviousMaterializedFile()
    {
        var previousTempFile = _materializedTempFile;
        _materializedTempFile = null;

        if (!string.IsNullOrEmpty(previousTempFile))
            ScheduleTempFileCleanup(previousTempFile);
    }

    private static void ScheduleTempFileCleanup(string tempFile)
    {
        ShellItemHelper.ScheduleTempFileCleanup(tempFile);
    }

    /// <summary>
    ///     Creates a fresh instance of the default plugin for every preview. Reusing the single instance
    ///     stored in <see cref="PluginManager.DefaultPlugin" /> would let a closing pinned window stop the
    ///     info panel of a newer preview.
    /// </summary>
    private static IViewer CreateDefaultPluginInstance()
    {
        var defaultPlugin = PluginManager.GetInstance().DefaultPlugin;

        return defaultPlugin.GetType().CreateInstance<IViewer>();
    }

    public void InvokePluginPreview(string plugin, string path = null)
    {
        var hasExplicitPath = !string.IsNullOrEmpty(path);

        if (!hasExplicitPath)
        {
            // For a shell item the preview is shown from the materialized temporary copy; prefer it while
            // it still exists, following the same rule as ReloadPreview.
            path = _previewPath;

            if (string.IsNullOrEmpty(path) || (!File.Exists(path) && !Directory.Exists(path)))
                path = _invokedPath;
        }

        if (!IsPhysicalPathPreviewable(path))
            return;

        RunFocusMonitor();

        var matchedPlugin = PluginManager.GetInstance().LoadedPlugins.Find(p =>
        {
            return p.GetType().Assembly.GetName().Name == plugin;
        });

        if (matchedPlugin != null)
        {
            // Only replace the pending preparation once a valid plugin preview is ready to be shown.
            CancelPendingMaterialization();

            if (!string.Equals(path, _materializedTempFile, StringComparison.OrdinalIgnoreCase))
                ReleasePreviousMaterializedFile();

            _previewPath = path;
            if (hasExplicitPath)
                _invokedPath = path;

            var fallbackPath = hasExplicitPath ? path : _invokedPath;

            BeginShowInWindow(_viewerWindow, path, matchedPlugin, fallbackPath);
        }
    }

    public void ReloadPreview()
    {
        if (!_viewerWindow.IsVisible || string.IsNullOrEmpty(_invokedPath)
            || NativeMethods.VirtualItemInfo.IsVirtual(_invokedPath))
            return;

        if (_pendingPreparation != null && _pendingPreparation.Window == _viewerWindow)
        {
            // A copy is still pending: restart the preparation instead of cancelling it and matching
            // plugins against the raw shell parsing name.
            ShowPreparingPreview(_invokedPath);
            return;
        }

        CancelPendingMaterialization();

        // For shell-only items the preview is shown from a materialized temporary file; prefer it while
        // it still exists and fall back to the original path otherwise.
        var previewPath = _previewPath;

        if (string.IsNullOrEmpty(previewPath) || (!File.Exists(previewPath) && !Directory.Exists(previewPath)))
            previewPath = _invokedPath;

        if (!string.Equals(previewPath, _materializedTempFile, StringComparison.OrdinalIgnoreCase))
            ReleasePreviousMaterializedFile();

        _previewPath = previewPath;

        var matchedPlugin = PluginManager.GetInstance().FindMatch(previewPath);

        BeginShowInWindow(_viewerWindow, previewPath, matchedPlugin, _invokedPath);
    }

    public void ToggleFullscreen()
    {
        if (!_viewerWindow.IsVisible)
            return;

        _viewerWindow.ToggleFullscreen();
    }

    private void BeginShowNewWindow(string path, IViewer matchedPlugin)
    {
        BeginShowInWindow(_viewerWindow, path, matchedPlugin, path);
    }

    private void BeginShowInWindow(ViewerWindow window, string path, IViewer matchedPlugin, string fallbackPath)
    {
        window.UnloadPlugin();

        window.BeginShow(matchedPlugin, path, (failedPath, e) => CurrentPluginFailed(window, failedPath, fallbackPath, e));
    }

    private void CurrentPluginFailed(ViewerWindow window, string path, string fallbackPath, ExceptionDispatchInfo e)
    {
        var plugin = window.Plugin?.GetType();
        var retryWithDefaultPlugin = plugin != PluginManager.GetInstance().DefaultPlugin.GetType();
        var isManagedWindow = window == _viewerWindow;

        if (isManagedWindow)
        {
            // The same preview reopens with the default plugin, so this close is not reported as PreviewClosed
            _isReplacingFailedWindow = retryWithDefaultPlugin;
            try
            {
                window.Close();
            }
            finally
            {
                _isReplacingFailedWindow = false;
            }
        }

        var name = NativeMethods.VirtualItemInfo.TryParse(path, out var vInfo)
            ? vInfo.EffectiveName
            : (path?.StartsWith("::") == true ? path : (path != null ? Path.GetFileName(path) : string.Empty));

        TrayIconManager.ShowNotification($"Failed to preview {name}",
            "Consider reporting this incident to QuickLook’s author.", true);

        Debug.WriteLine(e.SourceException.ToString());
        ProcessHelper.WriteLog(e.SourceException.ToString());

        if (retryWithDefaultPlugin)
        {
            if (isManagedWindow)
            {
                // Show the fallback info panel for the original shell item (not the temporary copy).
                _previewPath = fallbackPath;

                if (!string.Equals(fallbackPath, path, StringComparison.OrdinalIgnoreCase))
                    ReleasePreviousMaterializedFile();

                BeginShowNewWindow(fallbackPath, CreateDefaultPluginInstance());
            }
            else
            {
                // Detached (pinned) window: keep the fallback in that window, never reopen it in the
                // managed window.
                BeginShowInWindow(window, fallbackPath, CreateDefaultPluginInstance(), fallbackPath);
            }
        }
        else if (!isManagedWindow)
        {
            window.Close();
        }
        else if (!NativeMethods.VirtualItemInfo.IsVirtual(path))
        {
            e.Throw();
        }
    }

    private void InitNewViewerWindow()
    {
        _viewerWindow = new ViewerWindow();
        _viewerWindow.Closed += (sender, e) =>
        {
            if (ProcessHelper.IsShuttingDown())
                return;
            if (sender is not ViewerWindow w)
                return;
            // Only skip if the window was already forgotten by ForgetCurrentWindow,
            // which sets Pinned=true AND replaces _viewerWindow with a new instance.
            if (w.Pinned && _viewerWindow != w)
                return;
            CancelPendingMaterialization();
            if (!_isReplacingFailedWindow)
                ReleasePreviousMaterializedFile();
            StopFocusMonitor();
            InitNewViewerWindow();
            if (!_isReplacingFailedWindow)
                PreviewClosed?.Invoke();
        };
    }

    public void ApplyAppTheme()
    {
        if (_viewerWindow == null)
            return;

        var previousTheme = _viewerWindow.CurrentTheme;

        // Keep the theme forced by the plugin, e.g. dark for videos
        _viewerWindow.SwitchTheme(_viewerWindow.ContextObject.Theme);

        // Plugins pick their theme-dependent colors while loading, so the content has to be loaded again.
        // A pending shell-item placeholder is left alone: recreating PreparingPreview would reset its
        // title and status, and the final plugin picks up the theme when the copy completes.
        if (_viewerWindow.CurrentTheme != previousTheme
         && _viewerWindow.IsVisible
         && _viewerWindow.Plugin is { } plugin
         && plugin is not PreparingPreview
         && !string.IsNullOrEmpty(_invokedPath))
        {
            var previewPath = _previewPath;

            if (string.IsNullOrEmpty(previewPath) || (!File.Exists(previewPath) && !Directory.Exists(previewPath)))
                previewPath = _invokedPath;

            BeginShowInWindow(_viewerWindow, previewPath, plugin, _invokedPath);
        }
    }

    public static ViewWindowManager GetInstance()
    {
        return _instance ??= new ViewWindowManager();
    }

    private static bool IsDisplayNameAllowed(string name)
    {
        try
        {
            return ExtensionFilterHelper.IsExtensionAllowed(name);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(IntPtr reserved);

    [DllImport("ole32.dll")]
    private static extern void OleUninitialize();
}
