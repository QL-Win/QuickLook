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
    private readonly HashSet<Keys> _heldVideoKeys = [];
    private readonly HashSet<Keys> _consumedVideoKeys = [];

    private const long HOLD_TO_PREVIEW_DURATION = TimeSpan.TicksPerMillisecond * 750;
    private const long VALID_KEY_PRESS_DELAY = TimeSpan.TicksPerSecond * 1;

    protected KeystrokeDispatcher()
    {
        InstallKeyHook(KeyDownEventHandler, KeyUpEventHandler);
        InstallForegroundWindowHook();

        _validKeys =
        [
            Keys.Up, Keys.Down, Keys.Left, Keys.Right,
            Keys.Enter, Keys.Space, Keys.Escape,
            Keys.F5, Keys.F11,
            Keys.J, Keys.K, Keys.L,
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
        e.Handled = CallViewWindowManagerInvokeRoutine(e, true);
    }

    private void KeyUpEventHandler(object sender, KeyEventArgs e)
    {
        e.Handled = CallViewWindowManagerInvokeRoutine(e, false);
    }

    private bool CallViewWindowManagerInvokeRoutine(KeyEventArgs e, bool isKeyDown)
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
            return false;
        }

        // skip invalid keys, but record the timestamp
        if (!_validKeys.Contains(e.KeyCode))
        {
            Debug.WriteLine($"Invalid keypress: key={e.KeyCode},down={isKeyDown}, time={_lastInvalidKeyPressTick}");
            _lastInvalidKeyPressTick = DateTime.Now.Ticks;
            return false;
        }

        // skip valid keys when modifiers are used
        if (isKeyDown && e.Modifiers != Keys.None)
            return false;

        // skip if key is valid but too close after pressing an invalid key.
        // Video transport keys must never leak to Explorer's type-ahead just
        // because the user typed or pressed something else a moment earlier.
        var isVideoKey = e.KeyCode is Keys.J or Keys.K or Keys.L;
        if (!isVideoKey && DateTime.Now.Ticks - _lastInvalidKeyPressTick < VALID_KEY_PRESS_DELAY)
            return false;
        _lastInvalidKeyPressTick = 0L;

        // skip if user is holding Space (don't skip other valid keys)
        if (isKeyDown && e.KeyCode == Keys.Space)
        {
            if (_spaceIsDown)
                return false;

            _spaceHoldTick = DateTime.Now.Ticks;
        }

        // check if the valid key is a preview request
        if (isKeyDown)
        {
            _isPreviewRequest = NativeMethods.QuickLook.GetFocusedWindowType() !=
                                NativeMethods.QuickLook.FocusedWindowType.Invalid;
            _isPreviewRequest |= WindowHelper.IsForegroundWindowBelongToSelf();
        } // else (when isKeyDown is false), _isPreviewRequest retain its current state

        // call InvokeRoutine only when user pressed a key in a valid window, or
        // released a key which was pressed in a valid window, with an exception of Space which
        // must be hold for 750ms before releasing.
        var handled = false;
        if (_isPreviewRequest)
        {
            if (isKeyDown || e.KeyCode != Keys.Space ||
                DateTime.Now.Ticks - _spaceHoldTick >= HOLD_TO_PREVIEW_DURATION)
            {
                handled = InvokeRoutine(e.KeyCode, isKeyDown);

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

        return handled;
    }

    private bool InvokeRoutine(Keys key, bool isKeyDown)
    {
        Debug.WriteLine($"InvokeRoutine: key={key},down={isKeyDown}");

        if (key is Keys.J or Keys.K or Keys.L)
        {
            if (!isKeyDown)
            {
                _heldVideoKeys.Remove(key);
                return _consumedVideoKeys.Remove(key);
            }

            var isRepeat = !_heldVideoKeys.Add(key);

            // J/K/L belong to the video player only while its QuickLook window
            // is foreground. In Explorer they keep their normal type-ahead role.
            if (!WindowHelper.IsForegroundWindowBelongToSelf())
                return false;

            if (!ViewWindowManager.GetInstance().IsVideoShortcutActive)
                return false;

            _consumedVideoKeys.Add(key);
            if (isRepeat && key == Keys.K)
                return true;

            PipeServerManager.SendMessage(PipeMessages.VideoShortcut, key.ToString());
            return true;
        }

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

        return false;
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
