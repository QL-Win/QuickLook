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

using QuickLook.Common.NativeMethods;
using System.Collections.Generic;

namespace QuickLook.Interop;

/// <summary>
/// Processes connected with <c>"keyboard": "host"</c>. QuickLook neither handles hotkeys
/// nor reads the selection while one of their windows is in the foreground.
/// </summary>
internal static class InteropHostRegistry
{
    // Process ID -> number of connections from that process
    private static readonly Dictionary<uint, int> Hosts = [];

    public static void Add(uint processId)
    {
        lock (Hosts)
        {
            Hosts.TryGetValue(processId, out var count);
            Hosts[processId] = count + 1;
        }
    }

    public static void Remove(uint processId)
    {
        lock (Hosts)
        {
            if (!Hosts.TryGetValue(processId, out var count))
                return;

            if (count <= 1)
                Hosts.Remove(processId);
            else
                Hosts[processId] = count - 1;
        }
    }

    /// <remarks>
    /// Called from the low-level keyboard hook, so it must stay cheap.
    /// </remarks>
    public static bool IsForegroundWindowHost()
    {
        lock (Hosts)
        {
            if (Hosts.Count == 0)
                return false;
        }

        var hwnd = User32.GetForegroundWindow();
        if (hwnd == 0)
            return false;

        User32.GetWindowThreadProcessId(hwnd, out uint processId);

        lock (Hosts)
            return Hosts.ContainsKey(processId);
    }
}
