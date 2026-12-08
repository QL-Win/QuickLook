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
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace QuickLook.Plugin.MediaInfoViewer;

/// <summary>
/// Non-modal MediaInfo window. Owned by the preview window so focusing it does not
/// count as leaving QuickLook, and so it closes together with that preview.
/// </summary>
public class MediaInfoWindow : Window
{
    private static readonly Dictionary<string, MediaInfoWindow> OpenWindows = new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<string, string> _inform;
    private readonly MediaInfoTablePanel _panel;
    private string _path;

    private MediaInfoWindow(string path, Window owner, Func<string, string> inform)
    {
        _path = path;
        _inform = inform;

        Title = BuildTitle(path);
        Width = 760;
        Height = 560;
        MinWidth = 460;
        MinHeight = 320;
        WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = true;
        UseLayoutRounding = true;
        Owner = owner;
        if (owner?.Icon is ImageSource icon)
            Icon = icon;

        var isDark = OSThemeHelper.AppsUseDarkTheme();
        var context = new ContextObject { Theme = isDark ? Themes.Dark : Themes.Light };
        Background = new SolidColorBrush(isDark ? Color.FromRgb(0x1E, 0x1E, 0x1E) : Color.FromRgb(0xFA, 0xFA, 0xFA));
        Foreground = new SolidColorBrush(isDark ? Color.FromRgb(0xF0, 0xF0, 0xF0) : Color.FromRgb(0x14, 0x14, 0x14));
        FontFamily = new FontFamily(TranslationHelper.Get("UI_FontFamily", failsafe: "Segoe UI"));

        _panel = new MediaInfoTablePanel(SafeInform(path), context)
        {
            Background = Brushes.Transparent,
            Foreground = Foreground,
            Margin = new Thickness(12, 8, 12, 8),
        };
        Content = _panel;

        SourceInitialized += (_, _) => TrySetImmersiveDarkTitleBar(new WindowInteropHelper(this).Handle, isDark);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;

            Close();
            e.Handled = true;
        };
        Closed += (_, _) =>
        {
            if (OpenWindows.TryGetValue(_path, out var existing) && ReferenceEquals(existing, this))
                OpenWindows.Remove(_path);
        };
    }

    public static void Show(string path, Window owner, Func<string, string> inform)
    {
        if (string.IsNullOrWhiteSpace(path) || inform == null)
            return;

        void Open()
        {
            if (OpenWindows.TryGetValue(path, out var existing))
            {
                if (existing.WindowState == WindowState.Minimized)
                    existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }

            var window = new MediaInfoWindow(path, owner, inform);
            OpenWindows[path] = window;
            window.Show();
            window.Activate();
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(Open);
        else
            Open();
    }

    private string SafeInform(string path)
    {
        try
        {
            return _inform(path);
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static string BuildTitle(string path)
    {
        var translationFile = Path.Combine(
            Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty,
            "Translations.config");
        var label = TranslationHelper.Get("MW_MediaInfoWindowTitle", translationFile, failsafe: "Media Info");
        return $"{Path.GetFileName(path)} - {label}";
    }

    private static void TrySetImmersiveDarkTitleBar(IntPtr hwnd, bool enabled)
    {
        if (hwnd == IntPtr.Zero || Environment.OSVersion.Version < new Version(10, 0, 17763))
            return;

        var dark = enabled ? 1 : 0;
        var attribute = Environment.OSVersion.Version < new Version(10, 0, 18985)
            ? (uint)Dwmapi.WindowAttribute.UseImmersiveDarkModeOld
            : (uint)Dwmapi.WindowAttribute.UseImmersiveDarkMode;
        Dwmapi.DwmSetWindowAttribute(hwnd, attribute, ref dark, Marshal.SizeOf(typeof(int)));
    }
}
