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

using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin;
using QuickLook.Helpers;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;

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
    private static ViewWindowManager _instance;

    private string _invokedPath = string.Empty;
    private string _materializedPath;
    private bool _shellPreviewPending;
    private ViewerWindow _viewerWindow;
    private bool _isReplacingFailedWindow;
    private int _previewGeneration;
    private CancellationTokenSource _materializeCts;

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
        {
            if (!_shellPreviewPending)
                return;

            AbandonShellCopy();
            _shellPreviewPending = false;
            StopFocusMonitor();
            return;
        }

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
            if ((_viewerWindow.IsVisible || _shellPreviewPending)
                && (string.IsNullOrEmpty(path) || NativeMethods.VirtualItemInfo.IsSameItem(path, _invokedPath)))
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

    internal void ForgetCurrentWindow()
    {
        StopFocusMonitor();

        if (!string.IsNullOrEmpty(_materializedPath))
        {
            _viewerWindow.DeleteContentOnClose = true;
            _materializedPath = null;
        }
        else
            AbandonShellCopy();

        _viewerWindow.Pinned = true;

        InitNewViewerWindow();

        PreviewDetached?.Invoke();
    }

    public void SwitchPreview(string path = null)
    {
        if (!_viewerWindow.IsVisible && !_shellPreviewPending)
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

        var isVirtual = NativeMethods.VirtualItemInfo.TryParse(path, out var virtualItem);

        if (!isVirtual && !IsPureClsid(path))
        {
            var isDirectory = Directory.Exists(path);
            if (!isDirectory && !File.Exists(path))
                return PreviewResult.NotFound;

            // Check extension filtering before proceeding (skip for directories)
            if (!isDirectory && !ExtensionFilterHelper.IsExtensionAllowed(path))
                return PreviewResult.Filtered;
        }
        else if (isVirtual && !virtualItem.IsFolder && !IsShellNameAllowed(virtualItem.EffectiveName))
        {
            return PreviewResult.Filtered;
        }

        if ((_viewerWindow.IsVisible || _shellPreviewPending)
            && NativeMethods.VirtualItemInfo.IsSameItem(path, _invokedPath))
            return PreviewResult.Unchanged;

        var generation = AbandonShellCopy();

        _invokedPath = path;

        RunFocusMonitor();

        // The image/video plugins need a real file. Copy first and open that plugin once,
        // instead of showing the info panel and replacing it when the copy finishes.
        if (isVirtual && virtualItem.CanMaterialize && generation == Volatile.Read(ref _previewGeneration))
        {
            _shellPreviewPending = true;
            StartMaterialize(path, virtualItem, generation);
            return PreviewResult.Opened;
        }

        _shellPreviewPending = false;

        var matchedPlugin = PluginManager.GetInstance().FindMatch(path);

        BeginShowNewWindow(path, matchedPlugin);

        PreviewInvoked?.Invoke();

        return PreviewResult.Opened;
    }

    private static bool IsShellNameAllowed(string name)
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

    private int AbandonShellCopy()
    {
        var generation = Interlocked.Increment(ref _previewGeneration);
        var cts = Volatile.Read(ref _materializeCts);
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        return generation;
    }

    private void ReleaseMaterializedFile()
    {
        var path = _materializedPath;
        _materializedPath = null;
        ShellItemMaterializer.DeleteTree(path);
    }

    private void StartMaterialize(string identity, NativeMethods.VirtualItemInfo info, int generation)
    {
        var cts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _materializeCts, cts);
        try
        {
            previous?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        var window = _viewerWindow;
        var thread = new Thread(() =>
        {
            string materialized = null;
            var oleInitialized = false;
            try
            {
                // Shell copy/stream calls need OLE, not only the CoInitialize done for an STA thread.
                oleInitialized = OleInitialize(IntPtr.Zero) == 0;
                materialized = ShellItemMaterializer.TryMaterialize(info, cts.Token);
                try
                {
                    window.Dispatcher.BeginInvoke(new Action(() =>
                        ApplyMaterializedPreview(window, identity, materialized, generation)));
                }
                catch (InvalidOperationException)
                {
                    ShellItemMaterializer.DeleteTree(materialized);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                ShellItemMaterializer.DeleteTree(materialized);
                try
                {
                    window.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (generation == Volatile.Read(ref _previewGeneration) && window == _viewerWindow)
                            window.ContextObject.IsBusy = false;
                    }));
                }
                catch (InvalidOperationException)
                {
                }
            }
            finally
            {
                if (oleInitialized)
                    OleUninitialize();
            }
        })
        {
            IsBackground = true,
            Name = "QuickLook.ShellItem",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private void ApplyMaterializedPreview(ViewerWindow window, string identity, string materialized, int generation)
    {
        _shellPreviewPending = false;

        if (generation != Volatile.Read(ref _previewGeneration) || window != _viewerWindow)
        {
            ShellItemMaterializer.DeleteTree(materialized);
            return;
        }

        if (string.IsNullOrEmpty(materialized) || !File.Exists(materialized))
        {
            BeginShowNewWindow(identity, PluginManager.GetInstance().FindMatch(identity));
            PreviewInvoked?.Invoke();
            return;
        }

        var plugin = PluginManager.GetInstance().FindMatch(materialized);
        BeginShowNewWindow(identity, plugin, materialized);
        PreviewInvoked?.Invoke();
    }

    public void InvokePluginPreview(string plugin, string path = null)
    {
        if (string.IsNullOrEmpty(path))
            path = _invokedPath;

        if (!IsPhysicalPathPreviewable(path))
            return;

        RunFocusMonitor();

        var matchedPlugin = PluginManager.GetInstance().LoadedPlugins.Find(p =>
        {
            return p.GetType().Assembly.GetName().Name == plugin;
        });

        if (matchedPlugin != null)
        {
            _invokedPath = path;
            BeginShowNewWindow(path, matchedPlugin);
        }
    }

    public void ReloadPreview()
    {
        if (!_viewerWindow.IsVisible || string.IsNullOrEmpty(_invokedPath)
            || NativeMethods.VirtualItemInfo.IsVirtual(_invokedPath))
            return;

        var matchedPlugin = PluginManager.GetInstance().FindMatch(_invokedPath);

        BeginShowNewWindow(_invokedPath, matchedPlugin);
    }

    public void ToggleFullscreen()
    {
        if (!_viewerWindow.IsVisible)
            return;

        _viewerWindow.ToggleFullscreen();
    }

    private void BeginShowNewWindow(string path, IViewer matchedPlugin, string contentPath = null)
    {
        var previous = _materializedPath;
        var keepPrevious = !string.IsNullOrEmpty(contentPath)
            && string.Equals(contentPath, previous, StringComparison.OrdinalIgnoreCase);

        _viewerWindow.UnloadPlugin();

        if (!keepPrevious)
        {
            _materializedPath = null;
            ShellItemMaterializer.DeleteTree(previous);
        }

        if (!string.IsNullOrEmpty(contentPath))
            _materializedPath = contentPath;

        _viewerWindow.BeginShow(matchedPlugin, path, CurrentPluginFailed, contentPath);
    }

    private void CurrentPluginFailed(string path, ExceptionDispatchInfo e)
    {
        var plugin = _viewerWindow.Plugin?.GetType();
        var retryWithDefaultPlugin = plugin != PluginManager.GetInstance().DefaultPlugin.GetType();

        // The same preview reopens with the default plugin, so this close is not reported as PreviewClosed
        _isReplacingFailedWindow = retryWithDefaultPlugin;
        try
        {
            _viewerWindow.Close();
        }
        finally
        {
            _isReplacingFailedWindow = false;
        }

        var name = NativeMethods.VirtualItemInfo.TryParse(path, out var vInfo)
            ? vInfo.EffectiveName
            : (path?.StartsWith("::") == true ? path : (path != null ? Path.GetFileName(path) : string.Empty));

        TrayIconManager.ShowNotification($"Failed to preview {name}",
            "Consider reporting this incident to QuickLook’s author.", true);

        Debug.WriteLine(e.SourceException.ToString());
        ProcessHelper.WriteLog(e.SourceException.ToString());

        if (retryWithDefaultPlugin)
            BeginShowNewWindow(path, PluginManager.GetInstance().DefaultPlugin);
        else if (!NativeMethods.VirtualItemInfo.IsVirtual(path))
            e.Throw();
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

            AbandonShellCopy();
            ReleaseMaterializedFile();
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

        // Plugins pick their theme-dependent colors while loading, so the content has to be loaded again
        if (_viewerWindow.CurrentTheme != previousTheme
         && _viewerWindow.IsVisible
         && _viewerWindow.Plugin is { } plugin
         && !string.IsNullOrEmpty(_invokedPath))
        {
            var content = _materializedPath;
            if (!string.IsNullOrEmpty(content) && !File.Exists(content))
                content = null;

            BeginShowNewWindow(_invokedPath, plugin, content);
        }
    }

    public static ViewWindowManager GetInstance()
    {
        return _instance ??= new ViewWindowManager();
    }

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(IntPtr reserved);

    [DllImport("ole32.dll")]
    private static extern void OleUninitialize();
}
