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

using QuickLook.Common.Commands;
using QuickLook.Common.Helpers;
using QuickLook.Helpers;
using QuickLook.Properties;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using Wpf.Ui.Violeta.Win32;
using OSThemeHelper = QuickLook.Common.Helpers.OSThemeHelper;
using ToolTipIcon = Wpf.Ui.Violeta.Win32.ToolTipIcon;

namespace QuickLook;

internal partial class TrayIconManager : IDisposable
{
    private enum TrayIconStyle
    {
        Auto = 0,
        Black = 1,
        White = 2,
        Color = 3,
        Classic = 4,
    }

    private static TrayIconManager _instance;

    private readonly TrayIconHost _icon;
    private readonly TrayMenu _trayIconMenu = [];
    private TrayIconStyle _trayIconStyle;

    private readonly TrayMenuItem _itemAutorun = null!;
    private readonly TrayMenuItem _itemCloseOnLostFocus = null!;
    private readonly TrayMenuItem _itemThemeAuto = null!;
    private readonly TrayMenuItem _itemThemeLight = null!;
    private readonly TrayMenuItem _itemThemeDark = null!;

    private TrayIconManager()
    {
        var defaultStyle = App.IsWin10 ? TrayIconStyle.Classic : TrayIconStyle.Color;
        var savedStyle = SettingHelper.Get("TrayIconStyle", (int)defaultStyle);
        _trayIconStyle = Enum.IsDefined(typeof(TrayIconStyle), savedStyle) ? (TrayIconStyle)savedStyle : defaultStyle;

        foreach (TrayIconStyle style in Enum.GetValues(typeof(TrayIconStyle)))
        {
            _trayIconMenu.Add(new TrayMenuItem
            {
                Header = TranslationHelper.Get($"Icon_TrayIcon{style}"),
                Tag = style,
                Command = new RelayCommand(() =>
                {
                    SettingHelper.Set("TrayIconStyle", (int)style);
                    _trayIconStyle = style;
                    UpdateTrayIcon();
                }),
            });
        }

        _icon = new TrayIconHost
        {
            ToolTipText = string.Format(TranslationHelper.Get("Icon_ToolTip"),
                Application.ProductVersion),
            ThemeMode = TrayThemeMode.System,
            Menu =
            [
                new TrayMenuItem()
                {
                    Header = $"v{Application.ProductVersion}{(App.IsUWP ? " (UWP)" : string.Empty)}",
                    IsEnabled = false,
                },
                new TraySeparator(),
                new TrayMenuItem()
                {
                   Header = TranslationHelper.Get("Icon_CheckUpdate"),
                   Command = new RelayCommand(() => Updater.CheckForUpdates()),
                },
                new TrayMenuItem()
                {
                    Header = TranslationHelper.Get("Icon_GetPlugin"),
                    Command = new RelayCommand(() => Process.Start("https://github.com/QL-Win/QuickLook/wiki/Available-Plugins")),
                },
                new TrayMenuItem()
                {
                    Header = TranslationHelper.Get("Icon_OpenDataFolder"),
                    Command = new RelayCommand(() =>
                    {
                        var folder = SettingHelper.LocalDataPath;
                        if (App.IsUWP && !App.IsPortable)
                        {
                            try
                            {
                                // Explorer cannot see the Store app's merged AppData view.
                                var cache = Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path;
                                var redirected = Path.Combine(cache, @"Roaming\pooi.moe\QuickLook");
                                if (File.Exists(Path.Combine(redirected, "QuickLook.config")))
                                    folder = redirected;
                            }
                            catch (Exception e)
                            {
                                Debug.WriteLine(e);
                            }
                        }

                        Process.Start(new ProcessStartInfo(folder)
                        {
                            UseShellExecute = true,
                            Verb = "open",
                        });
                    }),
                },
                _itemAutorun = new TrayMenuItem()
                {
                    Header = TranslationHelper.Get("Icon_RunAtStartup"),
                    Command = new RelayCommand(() =>
                    {
                        if (AutoStartupHelper.IsAutorun())
                            AutoStartupHelper.RemoveAutorunShortcut();
                        else
                            AutoStartupHelper.CreateAutorunShortcut();
                    }),
                    IsEnabled = !App.IsUWP,
                },
                new TrayMenuItem()
                {
                    Header = TranslationHelper.Get("Icon_More", failsafe: "More"),
                    Menu =
                    [
                        new TrayMenuItem()
                        {
                            Header = TranslationHelper.Get("Icon_Theme", failsafe: "Theme"),
                            Menu =
                            [
                                _itemThemeAuto = new TrayMenuItem()
                                {
                                    Header = TranslationHelper.Get("Icon_ThemeAuto", failsafe: "Auto"),
                                    Command = new RelayCommand(() => ApplyTheme(AppThemeMode.Auto)),
                                },
                                _itemThemeLight = new TrayMenuItem()
                                {
                                    Header = TranslationHelper.Get("Icon_ThemeLight", failsafe: "Light"),
                                    Command = new RelayCommand(() => ApplyTheme(AppThemeMode.Light)),
                                },
                                _itemThemeDark = new TrayMenuItem()
                                {
                                    Header = TranslationHelper.Get("Icon_ThemeDark", failsafe: "Dark"),
                                    Command = new RelayCommand(() => ApplyTheme(AppThemeMode.Dark)),
                                },
                            ],
                        },
                        new TrayMenuItem()
                        {
                            Header = TranslationHelper.Get("Icon_TrayIcon"),
                            Menu = _trayIconMenu,
                        },
                        _itemCloseOnLostFocus = new TrayMenuItem()
                        {
                            Header = TranslationHelper.Get("Icon_CloseOnLostFocus"),
                            Command = new RelayCommand(() =>
                            {
                                var current = SettingHelper.Get("CloseOnLostFocus", false);
                                SettingHelper.Set("CloseOnLostFocus", !current);
                            }),
                        },
                    ],
                },
                new TraySeparator(),
                new TrayMenuItem()
                {
                    Header = TranslationHelper.Get("Icon_Restart"),
                    Command = new RelayCommand(() => Restart(forced: true)),
                },
                new TrayMenuItem()
                {
                    Header = TranslationHelper.Get("Icon_Quit"),
                    Command = new RelayCommand(System.Windows.Application.Current.Shutdown),
                }
            ],
            IsVisible = SettingHelper.Get("ShowTrayIcon", true)
        };

        UpdateTrayIcon();
        _icon.UserPreferenceChanged += (_, _) =>
        {
            if (_trayIconStyle is TrayIconStyle.Auto or TrayIconStyle.Classic)
                UpdateTrayIcon();
        };

        _icon.RightDown += (_, _) =>
        {
            _itemAutorun.IsChecked = AutoStartupHelper.IsAutorun();
            _itemCloseOnLostFocus.IsChecked = SettingHelper.Get("CloseOnLostFocus", false);
            var theme = AppThemeHelper.GetSavedThemeMode();
            _itemThemeAuto.IsChecked = theme == AppThemeMode.Auto;
            _itemThemeLight.IsChecked = theme == AppThemeMode.Light;
            _itemThemeDark.IsChecked = theme == AppThemeMode.Dark;
        };
    }

    private static void ApplyTheme(AppThemeMode theme)
    {
        SettingHelper.Set(SettingHelper.KeyAppTheme, (int)theme, "QuickLook");
        App.SetTheme(theme);
        ViewWindowManager.GetInstance().ApplyAppTheme();
    }

    public void Dispose()
    {
        _icon.Dispose();
    }

    public void Restart(string fileName = null, string dir = null, string args = null, int? exitCode = null, bool forced = false)
    {
        _ = args; // Currently there is no cli supported by QL

        try
        {
            using Process process = new()
            {
                StartInfo = new ProcessStartInfo()
                {
                    FileName = fileName ?? Path.Combine(dir ?? AppDomain.CurrentDomain.BaseDirectory, AppDomain.CurrentDomain.FriendlyName),
                    WorkingDirectory = dir ?? Environment.CurrentDirectory,
                    UseShellExecute = true,
                },
            };
            process.Start();
        }
        catch (Win32Exception)
        {
            return;
        }
        if (forced)
        {
            Process.GetCurrentProcess().Kill();
        }
        Environment.Exit(exitCode ?? 'r' + 'e' + 's' + 't' + 'a' + 'r' + 't');
    }

    private void UpdateTrayIcon()
    {
        foreach (var item in _trayIconMenu)
            item.IsChecked = (TrayIconStyle)item.Tag == _trayIconStyle;

        // The foreground window may be on a monitor with a different DPI from the taskbar.
        var taskbar = NativeMethods.User32.FindWindow("Shell_TrayWnd", null);
        var scale = DisplayDeviceHelper.GetScaleFactorFromWindow(taskbar).Vertical;
        using var icon = _trayIconStyle switch
        {
            TrayIconStyle.Auto => OSThemeHelper.SystemUsesDarkTheme() ? Resources.app_dark : Resources.app_light,
            TrayIconStyle.Black => Resources.app_light,
            TrayIconStyle.White => Resources.app_dark,
            TrayIconStyle.Classic when OSThemeHelper.SystemUsesDarkTheme() =>
                scale > 1 ? Resources.app_white : Resources.app_white_16,
            TrayIconStyle.Classic => scale > 1 ? Resources.app_black : Resources.app_black_16,
            _ => scale > 1 ? Resources.app : Resources.app_16,
        };

        // The monochrome ICOs have a native frame for each standard taskbar size.
        var size = (int)Math.Round(16 * scale);
        using var frame = _trayIconStyle is TrayIconStyle.Auto or TrayIconStyle.Black or TrayIconStyle.White
            ? new System.Drawing.Icon(icon, size, size)
            : null;
        _icon.Icon = (frame ?? icon).Handle;
    }

    public static void ShowNotification(string title, string content, bool isError = false, int timeout = 5000,
        Action clickEvent = null,
        Action closeEvent = null)
    {
        var icon = GetInstance()._icon;
        icon.ShowBalloonTip(timeout, title, content, isError ? ToolTipIcon.Error : ToolTipIcon.Info);
        icon.BalloonTipClicked += OnIconOnBalloonTipClicked;
        icon.BalloonTipClosed += OnIconOnBalloonTipClosed;

        void OnIconOnBalloonTipClicked(object sender, EventArgs e)
        {
            clickEvent?.Invoke();
            icon.BalloonTipClicked -= OnIconOnBalloonTipClicked;
        }

        void OnIconOnBalloonTipClosed(object sender, EventArgs e)
        {
            closeEvent?.Invoke();
            icon.BalloonTipClosed -= OnIconOnBalloonTipClosed;
        }
    }

    public static TrayIconManager GetInstance()
    {
        return _instance ??= new TrayIconManager();
    }

    public static void Start()
    {
        using TrayIconWindow window = new();
        window.Show(); // Speeds up the initialization of the tray ContextMenu
        _ = GetInstance();
    }
}
