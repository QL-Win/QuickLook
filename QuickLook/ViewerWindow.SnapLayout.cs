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

using QuickLook.NativeMethods;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace QuickLook;

public partial class ViewerWindow
{
    private bool _isMaximizeButtonHovered;
    private bool _isMaximizeButtonPressed;

    /// <summary>
    /// Windows 11 only shows Snap Layouts over areas hit-tested as HTMAXBUTTON, where WPF receives no mouse input,
    /// so the hover, press and click of <see cref="buttonWindowStatus"/> are driven by non-client messages instead.
    /// </summary>
    private void EnableSnapLayout()
    {
        if (!App.IsWin11)
            return;

        // HwndSource calls the latest hook first, and WindowChrome adds its own in base.OnSourceInitialized
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(SnapLayoutHook);
    }

    private nint SnapLayoutHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        switch (msg)
        {
            case User32.WM_NCHITTEST:
                if (IsOverMaximizeButton(lParam))
                {
                    handled = true;
                    return User32.HTMAXBUTTON;
                }

                if (_isMaximizeButtonHovered)
                    SetMaximizeButtonState(hovered: false, pressed: false);
                break;

            case User32.WM_NCMOUSEMOVE when wParam == User32.HTMAXBUTTON && !_isMaximizeButtonHovered:
                {
                    SetMaximizeButtonState(hovered: true, pressed: false);
                    ShowWindowCaptionContainer(this, null);

                    // WM_NCMOUSELEAVE is only sent on request
                    var trackMouseEvent = new User32.TRACKMOUSEEVENT
                    {
                        cbSize = Marshal.SizeOf(typeof(User32.TRACKMOUSEEVENT)),
                        dwFlags = User32.TME_LEAVE | User32.TME_NONCLIENT,
                        hwndTrack = hwnd,
                    };
                    User32.TrackMouseEvent(ref trackMouseEvent);
                }
                break;

            case User32.WM_NCMOUSELEAVE:
                SetMaximizeButtonState(hovered: false, pressed: false);
                break;

            case User32.WM_SETCURSOR when (short)lParam == User32.HTMAXBUTTON:
                // WPF only sets the cursor over HTCLIENT, keep the hand cursor of the other caption buttons
                User32.SetCursor(User32.LoadCursor(0, User32.IDC_HAND));
                handled = true;
                return 1;

            case User32.WM_NCLBUTTONDOWN or User32.WM_NCLBUTTONDBLCLK when wParam == User32.HTMAXBUTTON:
                // Otherwise DefWindowProc tracks the click and draws the native maximize button over ours
                SetMaximizeButtonState(hovered: true, pressed: true);
                handled = true;
                break;

            case User32.WM_NCLBUTTONUP when wParam == User32.HTMAXBUTTON:
                if (_isMaximizeButtonPressed)
                {
                    SetMaximizeButtonState(hovered: true, pressed: false);
                    buttonWindowStatus.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }
                handled = true;
                break;
        }

        return 0;
    }

    private bool IsOverMaximizeButton(nint lParam)
    {
        if (_isFullscreen || !buttonWindowStatus.IsVisible)
            return false;

        var point = buttonWindowStatus.PointFromScreen(new Point((short)lParam, (short)(lParam >> 16)));
        return new Rect(buttonWindowStatus.RenderSize).Contains(point);
    }

    private void SetMaximizeButtonState(bool hovered, bool pressed)
    {
        _isMaximizeButtonHovered = hovered;
        _isMaximizeButtonPressed = pressed;
        buttonWindowStatus.Tag = pressed ? "Pressed" : hovered ? "Hover" : null;
    }
}
