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
using QuickLook.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;
using Keyboard = System.Windows.Input.Keyboard;
using PasswordBox = System.Windows.Controls.PasswordBox;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace QuickLook;

internal class KeystrokeDispatcher : IDisposable
{
    private static KeystrokeDispatcher _instance;

    private static HashSet<Keys> _validKeys;

    private GlobalKeyboardHook _hook;
    private nint _winEventHook;
    private User32.WinEventProc _winEventProc; // keep reference to prevent GC
    private bool _isPreviewRequest;
    private bool _spaceIsDown;
    private long _spaceHoldTick;
    private long _lastInvalidKeyPressTick;

    private const long HOLD_TO_PREVIEW_DURATION = TimeSpan.TicksPerMillisecond * 750;
    private const long VALID_KEY_PRESS_DELAY = TimeSpan.TicksPerSecond * 1;

    // Must stay below the default LowLevelHooksTimeout (300ms), or Windows may drop the hook.
    private const int SELECTION_CHECK_TIMEOUT = 150;

    protected KeystrokeDispatcher()
    {
        InstallKeyHook(KeyDownEventHandler, KeyUpEventHandler);
        InstallForegroundWindowHook();

        _validKeys =
        [
            Keys.Up, Keys.Down, Keys.Left, Keys.Right,
            Keys.Enter, Keys.Space, Keys.Escape,
            Keys.F5, Keys.F11,
        ];
    }

    public void Dispose()
    {
        _hook?.Dispose();
        _hook = null;

        if (_winEventHook != IntPtr.Zero)
        {
            User32.UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
    }

    private void KeyDownEventHandler(object sender, KeyEventArgs e)
    {
        CallViewWindowManagerInvokeRoutine(e, true);
    }

    private void KeyUpEventHandler(object sender, KeyEventArgs e)
    {
        CallViewWindowManagerInvokeRoutine(e, false);
    }

    private void CallViewWindowManagerInvokeRoutine(KeyEventArgs e, bool isKeyDown)
    {
        // Let editable controls handle their own input, including search-panel shortcuts
        // and password fields. A low-level hook runs before WPF routed key events, so
        // e.Handled in a viewer cannot prevent global preview actions here. Do not
        // consume the input itself.
        if (WindowHelper.IsForegroundWindowBelongToSelf() &&
            Keyboard.FocusedElement is TextBoxBase { IsReadOnly: false } or PasswordBox)
        {
            _isPreviewRequest = false;
            _spaceIsDown = false;
            _spaceHoldTick = 0L;
            _lastInvalidKeyPressTick = 0L;
            return;
        }

        // skip invalid keys, but record the timestamp
        if (!_validKeys.Contains(e.KeyCode))
        {
            Debug.WriteLine($"Invalid keypress: key={e.KeyCode},down={isKeyDown}, time={_lastInvalidKeyPressTick}");
            _lastInvalidKeyPressTick = DateTime.Now.Ticks;
            return;
        }

        // skip valid keys when modifiers are used
        if (isKeyDown && e.Modifiers != Keys.None)
            return;

        // skip if key is valid but too close after pressing an invalid key
        if (DateTime.Now.Ticks - _lastInvalidKeyPressTick < VALID_KEY_PRESS_DELAY)
            return;
        _lastInvalidKeyPressTick = 0L;

        // skip if user is holding Space (don't skip other valid keys)
        if (isKeyDown && e.KeyCode == Keys.Space)
        {
            if (_spaceIsDown)
                return;

            _spaceHoldTick = DateTime.Now.Ticks;
        }

        // check if the valid key is a preview request
        if (isKeyDown)
        {
            _isPreviewRequest = NativeMethods.QuickLook.GetFocusedWindowType() !=
                                NativeMethods.QuickLook.FocusedWindowType.Invalid;
            _isPreviewRequest |= WindowHelper.IsForegroundWindowBelongToSelf();

            // Explorer has not seen this Space yet, so nothing is selected unless the user selected it.
            // Ignore the whole press, including its auto-repeats and release, because Explorer
            // selects the focused item as soon as it receives the key.
            if (e.KeyCode == Keys.Space && _isPreviewRequest && IsSpaceWithoutSelection())
            {
                _isPreviewRequest = false;
                _spaceIsDown = true;
                return;
            }
        } // else (when isKeyDown is false), _isPreviewRequest retain its current state

        // call InvokeRoutine only when user pressed a key in a valid window, or
        // released a key which was pressed in a valid window, with an exception of Space which
        // must be hold for 750ms before releasing.
        if (_isPreviewRequest)
        {
            if (isKeyDown || e.KeyCode != Keys.Space ||
                DateTime.Now.Ticks - _spaceHoldTick >= HOLD_TO_PREVIEW_DURATION)
            {
                InvokeRoutine(e.KeyCode, isKeyDown);

                if (isKeyDown && e.KeyCode == Keys.Space)
                    _spaceIsDown = true;
            }
        }

        // when the key has been released, reset variables
        if (!isKeyDown)
        {
            _isPreviewRequest = false;
            _spaceIsDown = e.KeyCode != Keys.Space && _spaceIsDown;
        }
    }

    private static bool IsSpaceWithoutSelection()
    {
        if (!SettingHelper.Get("RequireSelection", false, "QuickLook"))
            return false;

        // Space must still close a visible preview
        if (ViewWindowManager.GetInstance().IsPreviewVisible)
            return false;

        return NativeMethods.QuickLook.GetFocusedWindowType() is
                   NativeMethods.QuickLook.FocusedWindowType.Desktop or
                   NativeMethods.QuickLook.FocusedWindowType.Explorer &&
               NativeMethods.QuickLook.IsSelectionEmpty(SELECTION_CHECK_TIMEOUT);
    }

    private void InvokeRoutine(Keys key, bool isKeyDown)
    {
        Debug.WriteLine($"InvokeRoutine: key={key},down={isKeyDown}");

        if (isKeyDown)
        {
            switch (key)
            {
                case Keys.Enter:
                    PipeServerManager.SendMessage(PipeMessages.RunAndClose);
                    break;

                case Keys.Space:
                    PipeServerManager.SendMessage(PipeMessages.Toggle);
                    break;

                case Keys.F5:
                    PipeServerManager.SendMessage(PipeMessages.Reload);
                    break;

                case Keys.F11:
                    PipeServerManager.SendMessage(PipeMessages.Fullscreen);
                    break;
            }
        }
        else
        {
            switch (key)
            {
                case Keys.Up:
                case Keys.Down:
                case Keys.Left:
                case Keys.Right:
                    PipeServerManager.SendMessage(PipeMessages.Switch);
                    break;

                case Keys.Escape:
                    PipeServerManager.SendMessage(PipeMessages.Close);
                    break;

                case Keys.Space:
                    if (SettingHelper.Get("AutoCloseHolding", true, "QuickLook"))
                        PipeServerManager.SendMessage(PipeMessages.Toggle);
                    break;
            }
        }
    }

    private void InstallKeyHook(KeyEventHandler downHandler, KeyEventHandler upHandler)
    {
        _hook = GlobalKeyboardHook.GetInstance();

        _hook.KeyDown += downHandler;
        _hook.KeyUp += upHandler;
    }

    private void InstallForegroundWindowHook()
    {
        // When the foreground window changes (e.g. via Alt+Tab), reset the invalid-key
        // delay so the first Space press in the newly focused Explorer window works.
        // https://github.com/QL-Win/QuickLook/issues/1939
        _winEventProc = OnForegroundWindowChanged;
        _winEventHook = User32.SetWinEventHook(
            User32.EVENT_SYSTEM_FOREGROUND, User32.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _winEventProc,
            0, 0, User32.WINEVENT_OUTOFCONTEXT);
    }

    private void OnForegroundWindowChanged(nint hWinEventHook, uint eventType, nint hwnd,
        int idObject, int idChild, uint idEventThread, uint dwmsEventTime)
    {
        // A different window is now in the foreground. Any invalid key presses that happened
        // before this switch (e.g. Alt+Tab keystrokes) belong to the previous context,
        // so they must not suppress valid keys in the new window.
        _lastInvalidKeyPressTick = 0L;

#if false // The problem of requiring two spaces has been solved -- comment the test code first.
        Debug.WriteLine($"Foreground window changed to {hwnd:X}, invalid-key delay cleared.");
#endif
    }

    internal static KeystrokeDispatcher GetInstance()
    {
        return _instance ??= new KeystrokeDispatcher();
    }
}
