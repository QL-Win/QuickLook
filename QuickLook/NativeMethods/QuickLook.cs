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

using QuickLook.Interop;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;

namespace QuickLook.NativeMethods;

internal readonly struct VirtualItemInfo
{
    public const char Separator = '\x1F';
    public const string Prefix = "::QL_VIRTUAL\x1F";
    public const long MaxMaterializedBytes = 512L * 1024 * 1024;
    private const long MaxFileTimeUtc = 2650467743999999999L; // DateTime.MaxValue.ToFileTimeUtc()

    public string DisplayName { get; }
    public long? FileSize { get; }
    public DateTime? DateModified { get; }
    public int IconIndex { get; }
    public string ParsingName { get; }
    public bool IsFolder { get; }
    public byte[] Pidl { get; }

    public string EffectiveName => string.IsNullOrEmpty(DisplayName) ? ParsingName : DisplayName;

    public bool CanMaterialize =>
        Pidl != null && Pidl.Length >= 2 &&
        !(FileSize is long size && size > MaxMaterializedBytes) &&
        (!IsFolder || HasFileExtension(EffectiveName));

    private static bool HasFileExtension(string name)
    {
        try
        {
            var extension = Path.GetExtension(name);
            return !string.IsNullOrEmpty(extension) && extension.Length > 1;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static bool IsVirtual(string path) => TryParse(path, out _);

    public static bool TryParse(string path, out VirtualItemInfo info)
    {
        info = default;
        if (string.IsNullOrEmpty(path) || !path.StartsWith(Prefix, StringComparison.Ordinal))
            return false;

        // Current: size, filetime, icon, flags, pidl-hex, display, parsing.
        // Legacy (5 fields) has no flags or PIDL and can only show metadata.
        var parts = path.Substring(Prefix.Length).Split(new[] { Separator }, 7);
        if (parts.Length < 5)
            return false;

        var fileSize = long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) && size >= 0 ? (long?)size : null;
        _ = long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var fileTime);
        var iconIndex = int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx) ? idx : -1;

        var isFolder = false;
        byte[] pidl = null;
        string displayName;
        string parsingName;
        if (parts.Length >= 7)
        {
            isFolder = int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags) && (flags & 1) != 0;
            pidl = DecodePidl(parts[4]);
            displayName = parts[5];
            parsingName = parts[6];
        }
        else
        {
            displayName = parts[3];
            parsingName = parts[4];
        }

        DateTime? dt = null;
        if (fileTime > 0 && fileTime <= MaxFileTimeUtc)
        {
            try
            {
                dt = DateTime.FromFileTimeUtc(fileTime).ToLocalTime();
            }
            catch (ArgumentOutOfRangeException)
            {
                dt = null;
            }
        }

        info = new VirtualItemInfo(displayName, fileSize, dt, iconIndex, parsingName, isFolder, pidl);
        return true;
    }

    private static byte[] DecodePidl(string hex)
    {
        if (string.IsNullOrEmpty(hex) || (hex.Length & 1) != 0)
            return null;

        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            var high = HexValue(hex[i * 2]);
            var low = HexValue(hex[i * 2 + 1]);
            if (high < 0 || low < 0)
                return null;

            bytes[i] = (byte)((high << 4) | low);
        }

        return bytes;
    }

    private static int HexValue(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        return -1;
    }

    public static bool IsSameItem(string left, string right)
    {
        if (TryParse(left, out var a) && TryParse(right, out var b))
            return string.Equals(a.ParsingName, b.ParsingName, StringComparison.Ordinal);

        return string.Equals(left, right, StringComparison.Ordinal);
    }

    private VirtualItemInfo(string displayName, long? fileSize, DateTime? dateModified, int iconIndex, string parsingName, bool isFolder, byte[] pidl)
    {
        DisplayName = displayName;
        FileSize = fileSize;
        DateModified = dateModified;
        IconIndex = iconIndex;
        ParsingName = parsingName;
        IsFolder = isFolder;
        Pidl = pidl;
    }
}

internal static class QuickLook
{
    private const int MaxPath = 32767;
    private static Thread _selectionProbe;

    [DllImport("QuickLook.Native32.dll", EntryPoint = "Init",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern void Init_32();

    [DllImport("QuickLook.Native32.dll", EntryPoint = "GetFocusedWindowType",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern FocusedWindowType GetFocusedWindowTypeNative_32();

    [DllImport("QuickLook.Native32.dll", EntryPoint = "GetCurrentSelection",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern void GetCurrentSelectionNative_32([MarshalAs(UnmanagedType.LPWStr)] StringBuilder sb);

    [DllImport("QuickLook.Native64.dll", EntryPoint = "Init",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern void Init_64();

    [DllImport("QuickLook.Native64.dll", EntryPoint = "GetFocusedWindowType",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern FocusedWindowType GetFocusedWindowTypeNative_64();

    [DllImport("QuickLook.Native64.dll", EntryPoint = "GetCurrentSelection",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern void GetCurrentSelectionNative_64([MarshalAs(UnmanagedType.LPWStr)] StringBuilder sb);

    [DllImport("QuickLook.NativeArm64.dll", EntryPoint = "Init",
    CallingConvention = CallingConvention.Cdecl)]
    private static extern void Init_arm64();

    [DllImport("QuickLook.NativeArm64.dll", EntryPoint = "GetFocusedWindowType",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern FocusedWindowType GetFocusedWindowTypeNative_arm64();

    [DllImport("QuickLook.NativeArm64.dll", EntryPoint = "GetCurrentSelection",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern void GetCurrentSelectionNative_arm64([MarshalAs(UnmanagedType.LPWStr)] StringBuilder sb);

    [DllImport("QuickLook.Native32.dll", EntryPoint = "GetSelectionCount", CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetSelectionCount_32(FocusedWindowType type, nint hwnd);

    [DllImport("QuickLook.Native64.dll", EntryPoint = "GetSelectionCount", CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetSelectionCount_64(FocusedWindowType type, nint hwnd);

    [DllImport("QuickLook.NativeArm64.dll", EntryPoint = "GetSelectionCount", CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetSelectionCount_arm64(FocusedWindowType type, nint hwnd);

    internal static void Init()
    {
        try
        {
            if (App.IsArm64)
                Init_arm64();
            else if (App.Is64Bit)
                Init_64();
            else
                Init_32();
        } catch (Exception e)
        {
            Debug.WriteLine(e);
        }
    }

    internal static FocusedWindowType GetFocusedWindowType()
    {
        if (InteropHostRegistry.IsForegroundWindowHost())
            return FocusedWindowType.Invalid;

        try
        {
            if (App.IsArm64)
                return GetFocusedWindowTypeNative_arm64();
            else
                return App.Is64Bit ? GetFocusedWindowTypeNative_64() : GetFocusedWindowTypeNative_32();
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
            return FocusedWindowType.Invalid;
        }
    }

    // Only called on the hook thread. A slow Shell must not queue more probes or
    // use a late result for a different key press.
    internal static bool IsSelectionEmpty(FocusedWindowType type, nint hwnd)
    {
        const int timeoutMs = 50;
        if (_selectionProbe?.IsAlive == true)
            return false;

        var count = -1;
        var probe = new Thread(() =>
        {
            try
            {
                count = App.IsArm64 ? GetSelectionCount_arm64(type, hwnd) :
                    App.Is64Bit ? GetSelectionCount_64(type, hwnd) : GetSelectionCount_32(type, hwnd);
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
            }
        }) { IsBackground = true };
        probe.SetApartmentState(ApartmentState.STA);
        _selectionProbe = probe;
        probe.Start();
        return probe.Join(timeoutMs) && count == 0;
    }

    internal static string GetCurrentSelection()
    {
        if (InteropHostRegistry.IsForegroundWindowHost())
            return string.Empty;

        StringBuilder sb = new(MaxPath);
        // communicate with COM in a separate STA thread
        var thread = new Thread(() =>
        {
            try
            {
                if (App.IsArm64)
                    GetCurrentSelectionNative_arm64(sb);
                else if (App.Is64Bit)
                    GetCurrentSelectionNative_64(sb);
                else
                    GetCurrentSelectionNative_32(sb);
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        var raw = sb.ToString();
        if (VirtualItemInfo.IsVirtual(raw))
            return raw;

        if (raw.Length >= 2 && raw.StartsWith("\"") && raw.EndsWith("\""))
            raw = raw.Substring(1, raw.Length - 2);

        return ResolveShortcut(raw);
    }

    private static string ResolveShortcut(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;

        if (Path.GetExtension(path).ToLower() != ".lnk") return path;

        var link = new ShellLink();
        ((IPersistFile)link).Load(path, 0);
        var sb = new StringBuilder(MaxPath);
        ((IShellLinkW)link).GetPath(sb, sb.Capacity, out _, 0);

        return sb.Length == 0 ? path : sb.ToString();
    }

    internal enum FocusedWindowType
    {
        Invalid,
        Desktop,
        Explorer,
        Dialog,
        Everything,
        DOpus,
        MultiCommander,
        IDM,
        FilePilot,
        DeskBox,
        QDir,
        MDM,
    }
}
