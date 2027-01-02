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

using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace QuickLook;

internal class FocusMonitor
{
    private static FocusMonitor _instance;

    public bool IsRunning { get; private set; }

    public void Start()
    {
        if (IsRunning)
            return;

        IsRunning = true;

        new Task(() =>
        {
            var last = string.Empty;
            uint? lastEverythingInput = null;
            var everythingQueried = false;

            while (IsRunning)
            {
                Thread.Sleep(500);

                var windowType = NativeMethods.QuickLook.GetFocusedWindowType();
                if (windowType == NativeMethods.QuickLook.FocusedWindowType.Invalid)
                    continue;

                // Everything 1.4 only gives out the selected file by copying its path to the
                // clipboard, so every query rewrites the clipboard (#593, #1179). The selection
                // can't change without keyboard or mouse input, so don't ask again until there
                // has been some.
                if (windowType == NativeMethods.QuickLook.FocusedWindowType.Everything)
                {
                    var input = GetLastInputTick();
                    if (everythingQueried && input != null && input == lastEverythingInput)
                        continue;

                    lastEverythingInput = input;
                    everythingQueried = true;
                }
                else
                {
                    everythingQueried = false;
                }

                var path = NativeMethods.QuickLook.GetCurrentSelection();
                if (IsRunning && !NativeMethods.VirtualItemInfo.IsSameItem(last, path))
                {
                    last = path;
                    PipeServerManager.SendMessage(PipeMessages.Switch, path);
                }
            }
        }).Start();
    }

    public void Stop()
    {
        IsRunning = false;
    }

    internal static FocusMonitor GetInstance()
    {
        return _instance ??= new FocusMonitor();
    }

    private static uint? GetLastInputTick()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? info.dwTime : (uint?)null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
}
