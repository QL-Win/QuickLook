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
using QuickLook.Common.NativeMethods;
using QuickLook.Common.Plugin;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace QuickLook.Plugin.MediaInfoViewer;

public partial class MediaInfoWindow : Window
{
    private static readonly Dictionary<string, MediaInfoWindow> OpenWindows = new(StringComparer.OrdinalIgnoreCase);

    private readonly MediaInfoTablePanel _panel;
    private readonly Func<string, string> _informFunc;
    private string _currentPath;

    private MediaInfoWindow(string path, Func<string, string> informFunc)
    {
        _currentPath = path;
        _informFunc = informFunc;

        InitializeComponent();

        FontFamily = new FontFamily(TranslationHelper.Get("UI_FontFamily", failsafe: "Segoe UI"));
        if (Application.Current?.MainWindow?.Icon is ImageSource icon)
            Icon = icon;

        var context = new ContextObject { Source = this };
        var isDark = OSThemeHelper.AppsUseDarkTheme();

        if (isDark)
        {
            context.Theme = Themes.Dark;
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
            Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0));
        }
        else
        {
            context.Theme = Themes.Light;
            Background = new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFA));
            Foreground = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));
        }

        _panel = new MediaInfoTablePanel(SafeInform(path), context)
        {
            Background = Brushes.Transparent,
            Foreground = Foreground,
            Margin = new Thickness(12, 8, 12, 8),
        };
        _panel.Drop += OnPanelDrop;
        RootGrid.Children.Add(_panel);

        UpdateWindowTitle(path);

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            TrySetImmersiveDarkTitleBar(hwnd, isDark);
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };

        Closed += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_currentPath)
                && OpenWindows.TryGetValue(_currentPath, out var existing)
                && ReferenceEquals(existing, this))
            {
                OpenWindows.Remove(_currentPath);
            }
        };
    }

    public static void ShowForPath(string path, Func<string, string> informFunc)
    {
        if (string.IsNullOrWhiteSpace(path) || informFunc == null)
            return;

        void OpenOnUiThread()
        {
            if (OpenWindows.TryGetValue(path, out var existing))
            {
                if (existing.WindowState == WindowState.Minimized)
                    existing.WindowState = WindowState.Normal;
                existing.Show();
                existing.Activate();
                return;
            }

            var win = new MediaInfoWindow(path, informFunc);
            OpenWindows[path] = win;
            win.Show();
            win.Activate();
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            Application.Current.Dispatcher.BeginInvoke(new Action(OpenOnUiThread));
        else
            OpenOnUiThread();
    }

    private void OnPanelDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        if (e.Data.GetData(DataFormats.FileDrop) is string[] files
            && files.FirstOrDefault() is string newPath
            && File.Exists(newPath))
        {
            if (string.Equals(_currentPath, newPath, StringComparison.OrdinalIgnoreCase))
            {
                _panel.Text = SafeInform(newPath);
                return;
            }

            if (OpenWindows.TryGetValue(newPath, out var targetWindow) && !ReferenceEquals(targetWindow, this))
            {
                if (targetWindow.WindowState == WindowState.Minimized)
                    targetWindow.WindowState = WindowState.Normal;
                targetWindow.Show();
                targetWindow.Activate();
                targetWindow._panel.Text = targetWindow.SafeInform(newPath);
                return;
            }

            if (!string.IsNullOrEmpty(_currentPath)
                && OpenWindows.TryGetValue(_currentPath, out var existing)
                && ReferenceEquals(existing, this))
            {
                OpenWindows.Remove(_currentPath);
            }

            _currentPath = newPath;
            OpenWindows[newPath] = this;
            UpdateWindowTitle(newPath);
            _panel.Text = SafeInform(newPath);
        }
    }

    private string SafeInform(string path)
    {
        try
        {
            return _informFunc(path);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private void UpdateWindowTitle(string path)
    {
        var translationFile = Path.Combine(
            Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty,
            "Translations.config");
        var label = TranslationHelper.Get("MW_MediaInfoWindowTitle", translationFile, failsafe: "Media Info");
        Title = $"{Path.GetFileName(path)} - {label}";
    }

    private static void TrySetImmersiveDarkTitleBar(IntPtr hwnd, bool enabled)
    {
        if (hwnd == IntPtr.Zero || Environment.OSVersion.Version < new Version(10, 0, 17763))
            return;

        var dark = enabled ? 1 : 0;
        var attr = Environment.OSVersion.Version < new Version(10, 0, 18985)
            ? (uint)Dwmapi.WindowAttribute.UseImmersiveDarkModeOld
            : (uint)Dwmapi.WindowAttribute.UseImmersiveDarkMode;

        Dwmapi.DwmSetWindowAttribute(hwnd, attr, ref dark, Marshal.SizeOf(typeof(int)));
    }
}
