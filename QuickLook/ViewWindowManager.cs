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
    private ViewerWindow _viewerWindow;
    private bool _isReplacingFailedWindow;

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

    /// <summary>
    /// True while the preview holds edits that are not saved yet. A plugin's view reports them through a
    /// public bool HasUnsavedChanges property (plugins don't share an interface for it).
    /// </summary>
    internal bool HasUnsavedChanges()
    {
        if (!_viewerWindow.IsVisible)
            return false;

        var content = _viewerWindow.ContextObject?.ViewerContent;
        return content?.GetType().GetProperty("HasUnsavedChanges")?.GetValue(content) is true;
    }

    /// <summary>
    /// True when the last Escape only took the keyboard focus out of the preview's editor (the view
    /// reports it through a public bool ConsumeEscape() method), so it must not also close the preview.
    /// </summary>
    internal bool ConsumeEscape()
    {
        if (!_viewerWindow.IsVisible)
            return false;

        var content = _viewerWindow.ContextObject?.ViewerContent;
        return content?.GetType().GetMethod("ConsumeEscape", Type.EmptyTypes)?.Invoke(content, null) is true;
    }

    /// <summary>
    /// Closes the preview and opens the selected file with the program associated with its "edit" verb,
    /// or with its default program when it has none.
    /// </summary>
    public void EditAndClosePreview(string path = null)
    {
        if (string.IsNullOrEmpty(path))
            path = NativeMethods.QuickLook.GetCurrentSelection();
        if (string.IsNullOrEmpty(path))
            path = _invokedPath;

        ClosePreview();

        if (string.IsNullOrEmpty(path) || Directory.Exists(path) || path.StartsWith("::"))
            return;

        KeyboardLog.Write($"Edit: opening the selection ({Path.GetExtension(path)})");

        foreach (var verb in new[] { "edit", null })
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(path)
                {
                    Verb = verb,
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(path),
                });
                return;
            }
            catch (Exception e)
            {
                // no "edit" verb registered for this type: fall back to the default program
                KeyboardLog.Write($"Edit: verb '{verb ?? "default"}' failed: {e.Message}");
            }
        }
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

        KeyboardLog.Write(string.IsNullOrEmpty(path)
            ? $"Toggle: no selection returned (visible={_viewerWindow.IsVisible})"
            : $"Toggle: selection received (visible={_viewerWindow.IsVisible}, same={path == _invokedPath})");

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

    internal void ForgetCurrentWindow()
    {
        StopFocusMonitor();

        _viewerWindow.Pinned = true;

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

        if (!NativeMethods.VirtualItemInfo.IsVirtual(path) && !IsPureClsid(path))
        {
            var isDirectory = Directory.Exists(path);
            if (!isDirectory && !File.Exists(path))
                return PreviewResult.NotFound;

            // Check extension filtering before proceeding (skip for directories)
            if (!isDirectory && !ExtensionFilterHelper.IsExtensionAllowed(path))
                return PreviewResult.Filtered;
        }

        if (_viewerWindow.IsVisible && NativeMethods.VirtualItemInfo.IsSameItem(path, _invokedPath))
            return PreviewResult.Unchanged;

        _invokedPath = path;

        RunFocusMonitor();

        var matchedPlugin = PluginManager.GetInstance().FindMatch(path);

        BeginShowNewWindow(path, matchedPlugin);

        PreviewInvoked?.Invoke();

        return PreviewResult.Opened;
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

    private void BeginShowNewWindow(string path, IViewer matchedPlugin)
    {
        _viewerWindow.UnloadPlugin();

        _viewerWindow.BeginShow(matchedPlugin, path, CurrentPluginFailed);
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
            BeginShowNewWindow(_invokedPath, plugin);
    }

    public static ViewWindowManager GetInstance()
    {
        return _instance ??= new ViewWindowManager();
    }
}
