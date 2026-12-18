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
using QuickLook.Common.NativeMethods;
using QuickLook.Common.Plugin;
using QuickLook.Helpers;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using Wpf.Ui.Violeta.Controls;
using static QuickLook.Common.NativeMethods.Dwmapi;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Size = System.Windows.Size;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace QuickLook;

public partial class ViewerWindow : Window
{
    private Size _customWindowSize = Size.Empty;
    private bool _ignoreNextWindowSizeChange;
    private string _path = string.Empty;
    private FileSystemWatcher _autoReloadWatcher;
    private readonly bool _autoReload;
    private HwndSource _windowHwndSource;
    private HwndSourceHook _windowHook;

    internal ViewerWindow()
    {
        // this object should be initialized before loading UI components, because many of which are binding to it.
        ContextObject = new ContextObject() { Source = this };

        ContextObject.PropertyChanged += ContextObject_PropertyChanged;

        InitializeComponent();

        _autoReload = SettingHelper.Get("AutoReload", false);

        Icon = (App.IsWin10 ? Properties.Resources.app_white_png : Properties.Resources.app_png).ToBitmapSource();

        FontFamily = new FontFamily(TranslationHelper.Get("UI_FontFamily", failsafe: "Segoe UI"));

        SizeChanged += SaveWindowSizeOnSizeChanged;

        StateChanged += (_, _) => _ignoreNextWindowSizeChange = true;

        windowFrameContainer.PreviewMouseMove += ShowWindowCaptionContainer;

        // Window dragging is done by hand here (WM_NCLBUTTONDOWN + HT CAPTION) instead of relying on
        // WindowChrome's hit test, because we answer WM_NCHITTEST with HTCLIENT to prevent a net462
        // WindowChrome overflow when dragging across different-DPI monitors.
        titleArea.MouseLeftButtonDown += TitleArea_MouseLeftButtonDown;

        Topmost = SettingHelper.Get("Topmost", false);
        buttonTop.Tag = Topmost ? "Top" : "Auto";

        ShowInTaskbar = SettingHelper.Get("ShowInTaskbar", false);

        Deactivated += (_, _) =>
        {
            if (!SettingHelper.Get("CloseOnLostFocus", false))
                return;
            if (Pinned)
                return;
            // Defer close to ContextIdle so pending Render/Input operations
            // (e.g. MoveWindow, BringToFront) complete before the window is closed.
            Dispatcher.BeginInvoke(() =>
            {
                if (IsVisible && !Pinned && !IsForegroundOwnedBySelf())
                    Close();
            }, DispatcherPriority.ContextIdle);
        };

        buttonTop.Click += (_, _) =>
        {
            Topmost = !Topmost;
            SettingHelper.Set("Topmost", Topmost);
            buttonTop.Tag = Topmost ? "Top" : "Auto";
        };

        buttonPin.Click += (_, _) =>
        {
            if (SettingHelper.Get("CloseOnLostFocus", false))
            {
                Pinned = !Pinned;
                ViewWindowManager.GetInstance().ForgetCurrentWindow();
                return;
            }

            if (Pinned)
            {
                Toast.Information(TranslationHelper.Get("InfoPanel_CantPreventClosing"));
                return;
            }

            ViewWindowManager.GetInstance().ForgetCurrentWindow();
        };

        buttonCloseWindow.Click += (_, _) =>
        {
            Close();
        };

        buttonOpen.Click += (_, _) =>
        {
            if (Pinned)
                RunAndClose();
            else
                ViewWindowManager.GetInstance().RunAndClosePreview();
        };

        buttonReload.Click += (_, _) =>
        {
            ViewWindowManager.GetInstance().ReloadPreview();
        };

        buttonWindowStatus.Click += (_, _) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        buttonMinimizeWindow.Click += (_, _) => WindowState = WindowState.Minimized;

        buttonShare.Click += (_, _) => ShareHelper.Share(_path, this);
        buttonOpenWith.Click += (_, _) => ShareHelper.Share(_path, this, true);

        buttonReload.Visibility = SettingHelper.Get("ShowReload", false) ? Visibility.Visible : Visibility.Collapsed;
        buttonMinimizeWindow.Visibility =
            ShowInTaskbar && !SettingHelper.Get("CloseOnLostFocus", false)
                ? Visibility.Visible
                : Visibility.Collapsed;

        moreItemReload.Click += (_, _) =>
        {
            ViewWindowManager.GetInstance().ReloadPreview();
        };

        moreItemCopyAsPath.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText($"\"{(_path.Length >= 260 ? @"\\?\" + _path : _path)}\"");
                Toast.Success(TranslationHelper.Get("InfoPanelMoreItem_CopySucc"));
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
            }
        };

        moreItemOpenSettings.Click += (_, _) =>
        {
            Toast.Warning("Coming soon...");
        };

        // Set UI translations
        buttonMinimizeWindow.ToolTip = TranslationHelper.Get("MW_Minimize");
        System.Windows.Automation.AutomationProperties.SetName(buttonMinimizeWindow,
            TranslationHelper.Get("MW_Minimize"));
        buttonTop.ToolTip = TranslationHelper.Get("MW_StayTop");
        buttonPin.ToolTip = TranslationHelper.Get("MW_PreventClosing");
        buttonOpenWith.ToolTip = TranslationHelper.Get("MW_OpenWithMenu");
        buttonShare.ToolTip = TranslationHelper.Get("MW_Share");
        buttonReload.ToolTip = TranslationHelper.Get("MW_Reload", failsafe: "Reload");
        buttonMore.ToolTip = TranslationHelper.Get("MW_More", failsafe: "More");
        moreItemReload.Header = TranslationHelper.Get("MW_Reload");
        moreItemCopyAsPath.Header = TranslationHelper.Get("InfoPanelMoreItem_CopyAsPath");
    }

    public new void Close()
    {
        // Workaround to prevent DPI jump animation when closing window in .NET Framework 4.6.2
        // Safe to remove this line if QuickLook no longer targets .NET Framework 4.6.2
        Hide();

        base.Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowHelper.RemoveWindowControls(this);

        EnableSnapLayout();

        ApplyWindowBackgroundEffects();

        // Handle WM_NCHITTEST ourselves and WM_DPICHANGED during cross-DPI dragging. The hook is
        // attached after WindowChrome's own hook (base.OnSourceInitialized) so it runs first in the
        // LIFO hook chain; re-attach it here via AttachWndProcHook which also guards against a stale
        // HwndSource after a display configuration change.
        AttachWndProcHook();
    }

    private void AttachWndProcHook()
    {
        var source = PresentationSource.FromVisual(this) as HwndSource
                     ?? HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);

        if (source == null || source.IsDisposed)
            return;

        // Remove any previously attached hook (e.g. after the HwndSource was recreated) so the hook
        // stays at the tail of the delegate chain and is therefore called first.
        if (_windowHwndSource != null && _windowHook != null)
            _windowHwndSource.RemoveHook(_windowHook);

        _windowHwndSource = source;
        _windowHook = WndProc;
        source.AddHook(_windowHook);
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_NCHITTEST = 0x0084;
        const int WM_DPICHANGED = 0x02E0;
        const int WM_DISPLAYCHANGE = 0x007E;

        if (msg == WM_NCHITTEST)
        {
            // Mouse position (screen, physical pixels) is packed into lParam as two signed 16-bit
            // halves. Decode them with plain int math and sign extension. Note: do NOT use
            // lParam.ToInt32() here - on 64-bit, a negative screen coordinate (monitor above/left
            // of the primary) makes Windows sign-extend lParam's high 32 bits, and nint.ToInt32
            // (conv.u8 then conv.ovf.i4) then overflows. ToInt64 + unchecked low-32-bit cast is safe.
            int v = unchecked((int)lParam.ToInt64());
            int lo = v & 0xFFFF;
            int hi = (v >> 16) & 0xFFFF;
            int mx = (lo & 0x8000) != 0 ? lo - 0x10000 : lo;
            int my = (hi & 0x8000) != 0 ? hi - 0x10000 : hi;

            QuickLook.Common.NativeMethods.User32.GetWindowRect(hwnd, out var r);

            const int border = 8;
            bool left = mx < r.Left + border;
            bool right = mx >= r.Right - border;
            bool top = my < r.Top + border;
            bool bottom = my >= r.Bottom - border;

            handled = true;
            if (top && left) return 13;
            if (top && right) return 14;
            if (bottom && left) return 16;
            if (bottom && right) return 17;
            if (left) return 10;
            if (right) return 11;
            if (top) return 12;
            if (bottom) return 15;
            return 1;
        }

        if (msg == WM_DPICHANGED && lParam != IntPtr.Zero)
        {
            var suggested = Marshal.PtrToStructure<QuickLook.Common.NativeMethods.User32.RECT>(lParam);
            var width = Math.Max(suggested.Right - suggested.Left, 1);
            var height = Math.Max(suggested.Bottom - suggested.Top, 1);

            QuickLook.Common.NativeMethods.User32.MoveWindow(hwnd, suggested.Left, suggested.Top, width, height, true);

            handled = true;
            return IntPtr.Zero;
        }

        // A display configuration change can recreate the HwndSource and drop (or reorder) hooks.
        // Re-attach ours on the next dispatcher pass so WM_NCHITTEST keeps being short-circuited.
        if (msg == WM_DISPLAYCHANGE)
        {
            Dispatcher.BeginInvoke(new Action(AttachWndProcHook), DispatcherPriority.Loaded);
        }

        return IntPtr.Zero;
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);

        ApplyWindowBackgroundEffects();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);

        if (_isFullscreen)
        {
            Dispatcher.BeginInvoke(new Action(() => this.BringToFront(Topmost)), DispatcherPriority.Render);
        }
    }

    private void ApplyWindowBackgroundEffects()
    {
        var useTransparency = SettingHelper.Get("UseTransparency", true)
            && SystemParameters.IsGlassEnabled
            && !App.IsGPUInBlacklist;
        var backdrop = GetBackdropOption();

        if (useTransparency)
        {
            ApplyBackdrop(backdrop);
        }
        else
        {
            WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
            WindowHelper.DisableDwmBlur(this); // Fix white flash in dark mode
            Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
        }

        var customColor = SettingHelper.Get("WindowBackgroundColor", string.Empty, "QuickLook");
        if (!string.IsNullOrEmpty(customColor))
        {
            try
            {
                Background = (Brush)new BrushConverter().ConvertFromString(customColor);
            }
            catch (Exception ex) when (ex is FormatException || ex is NotSupportedException)
            {
                // Ignore invalid color
            }
        }
    }

    private void ApplyBackdrop(SystembackdropType backdrop)
    {
        switch (backdrop)
        {
            case SystembackdropType.None:
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                    WindowHelper.DisableDwmBlur(this); // Fix white flash in dark mode
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }
                break;

            case SystembackdropType.Auto:
            case SystembackdropType.Mica:
            default:
                if (App.IsWin11)
                {
                    if (Environment.OSVersion.Version >= new Version(10, 0, 22523))
                    {
                        WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                        WindowHelper.EnableBackdropMicaBlur(this, CurrentTheme == Themes.Dark);
                        Background = Brushes.Transparent;
                    }
                    else
                    {
                        WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                        WindowHelper.EnableMicaBlur(this, CurrentTheme == Themes.Dark);
                        Background = Brushes.Transparent;
                    }
                }
                else if (App.IsWin10)
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                    WindowHelper.EnableBlur(this);
                    Background = (Brush)FindResource("MainWindowBackground");
                }
                else
                {
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }

                break;

            case SystembackdropType.Acrylic:
                if (App.IsWin11 && Environment.OSVersion.Version >= new Version(10, 0, 22523))
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                    WindowHelper.EnableBackdropAcrylicBlur(this, CurrentTheme == Themes.Dark);
                    Background = Brushes.Transparent;
                }
                else if (App.IsWin10)
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(0d);
                    WindowHelper.EnableAcrylicBlur(this, GetAcrylicTintColor(), CurrentTheme == Themes.Dark);
                    Background = Brushes.Transparent;
                }
                else
                {
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }

                break;

            case SystembackdropType.Acrylic10:
                if (App.IsWin10 || App.IsWin11)
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(0d);
                    WindowHelper.DisableDwmBlur(this); // Restore rounded corners on Windows 11
                    WindowHelper.EnableAcrylicBlur(this, GetAcrylic10TintColor(), CurrentTheme == Themes.Dark, GetAcrylic10TintOpacity());
                    Background = GetAcrylic10TintLuminosityOpacityBackground(CurrentTheme == Themes.Dark);
                }
                else
                {
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }

                break;

            case SystembackdropType.Acrylic11:
                if (App.IsWin11 && Environment.OSVersion.Version >= new Version(10, 0, 22523))
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                    WindowHelper.EnableBackdropAcrylicBlur(this, CurrentTheme == Themes.Dark);
                    Background = Brushes.Transparent;
                }
                else if (App.IsWin11)
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(0d);
                    WindowHelper.DisableDwmBlur(this); // Restore rounded corners on Windows 11
                    WindowHelper.EnableAcrylicBlur(this, GetAcrylicTintColor(), CurrentTheme == Themes.Dark);
                    Background = Brushes.Transparent;
                }
                else if (App.IsWin10)
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(0d);
                    WindowHelper.EnableAcrylicBlur(this, GetAcrylicTintColor(), CurrentTheme == Themes.Dark);
                    Background = Brushes.Transparent;
                }
                else
                {
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }

                break;

            case SystembackdropType.Tabbed:
                if (App.IsWin11 && Environment.OSVersion.Version >= new Version(10, 0, 22523))
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                    WindowHelper.EnableBackdropTabbedBlur(this, CurrentTheme == Themes.Dark);
                    Background = Brushes.Transparent;
                }
                else if (App.IsWin10)
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                    WindowHelper.EnableBlur(this);
                    Background = (Brush)FindResource("MainWindowBackground");
                }
                else
                {
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }

                break;
        }
    }

    private Color GetAcrylicTintColor()
    {
        var customColor = SettingHelper.Get("WindowBackgroundColor", string.Empty, "QuickLook");

        if (!string.IsNullOrEmpty(customColor))
        {
            try
            {
                return ((SolidColorBrush)new BrushConverter().ConvertFromString(customColor)).Color;
            }
            catch (Exception ex) when (ex is FormatException || ex is NotSupportedException)
            {
                // Ignore invalid color
            }
        }

        return ((SolidColorBrush)FindResource("MainWindowBackground")).Color;
    }

    private Color GetAcrylic10TintColor()
    {
        var customColor = SettingHelper.Get("WindowBackgroundColor", string.Empty, "QuickLook");

        if (!string.IsNullOrEmpty(customColor))
        {
            try
            {
                return ((SolidColorBrush)new BrushConverter().ConvertFromString(customColor)).Color;
            }
            catch (Exception ex) when (ex is FormatException || ex is NotSupportedException)
            {
                // Ignore invalid color
            }
        }

        return CurrentTheme == Themes.Dark
            ? Color.FromRgb(0x17, 0x17, 0x17)
            : Color.FromRgb(0xF2, 0xF2, 0xF2);
    }

    private static double GetAcrylic10TintOpacity()
    {
        var acrylicTintOpacity = 0.7d;
        return acrylicTintOpacity;
    }

    private static Brush GetAcrylic10TintLuminosityOpacityBackground(bool isDarkTheme)
    {
        var acrylicTintLuminosityOpacity = 0.44d;
        var t = acrylicTintLuminosityOpacity * (isDarkTheme ? 0.6d : 1.25d);
        var v = isDarkTheme ? (byte)0x22 : (byte)0xE1;
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(t * 255d * 0.6d), v, v, v));
        brush.Freeze();
        return brush;
    }

    private static SystembackdropType GetBackdropOption()
    {
        var option = SettingHelper.Get("WindowBackdrop", nameof(SystembackdropType.Auto), "QuickLook")?.Trim();

        if (string.IsNullOrEmpty(option))
            return SystembackdropType.Auto;

        if (string.Equals(option, nameof(SystembackdropType.Acrylic), StringComparison.OrdinalIgnoreCase))
            return SystembackdropType.Acrylic;

        if (string.Equals(option, nameof(SystembackdropType.Tabbed), StringComparison.OrdinalIgnoreCase))
            return SystembackdropType.Tabbed;

        return Enum.TryParse(option, true, out SystembackdropType parsed)
            ? parsed
            : SystembackdropType.Auto;
    }

    /// <summary>
    /// Whether the foreground window is this window or a dialog owned by it (e.g. MessageBox, SaveFileDialog).
    /// </summary>
    private bool IsForegroundOwnedBySelf()
    {
        var self = new WindowInteropHelper(this).Handle;
        if (self == IntPtr.Zero)
            return false;

        for (var hwnd = User32.GetForegroundWindow(); hwnd != IntPtr.Zero; hwnd = User32.GetWindow(hwnd, User32.GW_OWNER))
        {
            if (hwnd == self)
                return true;
        }

        return false;
    }

    private void SaveWindowSizeOnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // first shown?
        if (e.PreviousSize == new Size(0, 0))
            return;
        // resize when switching preview?
        if (_ignoreNextWindowSizeChange)
        {
            _ignoreNextWindowSizeChange = false;
            return;
        }

        // by user?
        _customWindowSize = new Size(Width, Height);
    }

    private void ShowWindowCaptionContainer(object sender, MouseEventArgs e)
    {
        var show = (Storyboard)windowCaptionContainer.FindResource("ShowCaptionContainerStoryboard");

        if (windowCaptionContainer.Opacity == 0 || windowCaptionContainer.Opacity == 1)
            show.Begin();
    }

    private void TitleArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
            return;

        // Do not allow dragging when window is borderless (e.g. fullscreen)
        if (WindowStyle == WindowStyle.None)
            return;

        // Start the native move loop directly. Window.DragMove() depends on a hit-test result, but
        // we answer WM_NCHITTEST with HTCLIENT (to avoid a WindowChrome overflow), so drag by hand.
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero);
    }

    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern nint SendMessage(nint hWnd, int msg, nint wParam, nint lParam);

    private void AutoHideCaptionContainer(object sender, EventArgs e)
    {
        if (!ContextObject.TitlebarAutoHide)
            return;

        if (!ContextObject.TitlebarOverlap)
            return;

        if (windowCaptionContainer.IsMouseOver || _isMaximizeButtonHovered)
            return;

        var hide = (Storyboard)windowCaptionContainer.FindResource("HideCaptionContainerStoryboard");

        hide.Begin();
    }
}
