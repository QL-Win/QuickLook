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

using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace QuickLook.NativeMethods;

/// <summary>
/// Registers the process identity the Windows shell uses for taskbar grouping
/// and the system media flyout. Call <see cref="SetProcessAppUserModelId"/> or
/// <see cref="Register"/> before any window is created.
/// When requested, a Start menu shortcut is created under
/// %APPDATA%\Microsoft\Windows\Start Menu\Programs so the flyout can resolve the display name.
/// </summary>
internal static class AppUserModel
{
    private static readonly PropertyKey AppUserModelIdKey = new()
    {
        FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
        PropertyId = 5
    };

    /// <summary>
    /// Assigns <paramref name="appUserModelId"/> to this process and optionally publishes
    /// <paramref name="displayName"/> through a per-user Start menu shortcut.
    /// The media flyout shows the shortcut name when one is present.
    /// </summary>
    /// <param name="appUserModelId">
    /// Process identity, such as <c>QuickLook</c>.
    /// Shorter than 128 characters and without spaces.
    /// </param>
    /// <param name="displayName">
    /// Name shown for this app, such as <c>QuickLook</c>.
    /// </param>
    /// <param name="createShortcutIfMissing">
    /// When <c>true</c>, creates the Start menu shortcut if it does not already exist.
    /// When <c>false</c>, leaves a missing shortcut alone (for example after the user deleted it).
    /// An existing shortcut is never rewritten.
    /// </param>
    public static void Register(string appUserModelId, string displayName, bool createShortcutIfMissing = true)
    {
        ValidateAppUserModelId(appUserModelId);
        ValidateDisplayName(displayName);

        SetProcessAppUserModelId(appUserModelId);

        if (createShortcutIfMissing)
            EnsureShortcut(appUserModelId, displayName);
    }

    /// <summary>
    /// Assigns <paramref name="appUserModelId"/> to this process without touching any Start menu shortcuts.
    /// </summary>
    public static void SetProcessAppUserModelId(string appUserModelId)
    {
        ValidateAppUserModelId(appUserModelId);

        int hr = SetCurrentProcessExplicitAppUserModelID(appUserModelId);
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);
    }

    /// <summary>
    /// Creates a per-user Start menu shortcut for <paramref name="displayName"/> with
    /// <paramref name="appUserModelId"/> if one does not already exist.
    /// An existing shortcut is never rewritten.
    /// </summary>
    /// <returns>
    /// <c>true</c> if the shortcut already existed or was created;
    /// <c>false</c> if the per-user Start menu Programs folder could not be resolved.
    /// </returns>
    public static bool EnsureShortcut(string appUserModelId, string displayName)
    {
        ValidateAppUserModelId(appUserModelId);
        ValidateDisplayName(displayName);

        string shortcutPath = GetShortcutPath(displayName);
        if (string.IsNullOrEmpty(shortcutPath))
            return false;

        if (!File.Exists(shortcutPath))
        {
            RegisterShortcut(appUserModelId, displayName, shortcutPath);
            NotifyShell(shortcutPath, SHCNE_CREATE);
        }

        return true;
    }

    private static string GetShortcutPath(string displayName)
    {
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrWhiteSpace(programs))
            return null;

        return Path.Combine(programs, displayName + ".lnk");
    }

    private static void ValidateAppUserModelId(string appUserModelId)
    {
        if (string.IsNullOrWhiteSpace(appUserModelId) || appUserModelId.Length >= 128 || appUserModelId.IndexOf(' ') >= 0)
            throw new ArgumentException("AppUserModelID must be shorter than 128 characters and cannot contain spaces.", nameof(appUserModelId));
    }

    private static void ValidateDisplayName(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName) || displayName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Display name must be a valid file name.", nameof(displayName));
    }

    /// <summary>
    /// Deletes every shortcut under this user's Start menu Programs folder whose
    /// <c>System.AppUserModel.ID</c> property equals <paramref name="appUserModelId"/>.
    /// <see cref="Register"/> writes that property, so this removes every shortcut it created,
    /// including ones left under an older display name.
    /// </summary>
    public static void RemoveShortcuts(string appUserModelId)
    {
        ValidateAppUserModelId(appUserModelId);

        string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (string.IsNullOrWhiteSpace(programs) || !Directory.Exists(programs))
            return;

        foreach (string shortcutPath in Directory.EnumerateFiles(programs, "*.lnk", SearchOption.AllDirectories))
        {
            if (!ShortcutHasAppUserModelId(shortcutPath, appUserModelId))
                continue;

            File.Delete(shortcutPath);
            NotifyShell(shortcutPath, SHCNE_DELETE);
        }
    }

    private static void RegisterShortcut(string appUserModelId, string displayName, string shortcutPath)
    {
        using Process process = Process.GetCurrentProcess();
        string exePath = process.MainModule?.FileName;
        if (string.IsNullOrEmpty(exePath))
            throw new InvalidOperationException("The current process has no executable path.");

        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath));

        var shellLink = (IShellLinkW)new ShellLink();
        try
        {
            shellLink.SetPath(exePath);
            shellLink.SetWorkingDirectory(Path.GetDirectoryName(exePath));
            shellLink.SetDescription(displayName);
            shellLink.SetIconLocation(exePath, 0);

            var store = (IPropertyStore)shellLink;
            var key = AppUserModelIdKey;
            PropVariant value = PropVariant.FromString(appUserModelId);
            try
            {
                store.SetValue(ref key, ref value);
                store.Commit();
            }
            finally
            {
                PropVariantClear(ref value);
            }

            ((IPersistFile)shellLink).Save(shortcutPath, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shellLink);
        }
    }

    private static bool ShortcutHasAppUserModelId(string shortcutPath, string appUserModelId)
    {
        var shellLink = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)shellLink).Load(shortcutPath, StgmRead);

            var store = (IPropertyStore)shellLink;
            var key = AppUserModelIdKey;
            store.GetValue(ref key, out PropVariant value);
            try
            {
                return string.Equals(value.ReadString(), appUserModelId, StringComparison.Ordinal);
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        catch (COMException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            Marshal.FinalReleaseComObject(shellLink);
        }
    }

    private static void NotifyShell(string shortcutPath, int eventId)
    {
        IntPtr path = Marshal.StringToCoTaskMemUni(shortcutPath);
        try
        {
            SHChangeNotify(eventId, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, path, IntPtr.Zero);
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    private const int SHCNE_DELETE = 0x00000004;
    private const int SHCNE_CREATE = 0x00000002;
    private const int StgmRead = 0;
    private const uint SHCNF_PATHW = 0x0005;
    private const uint SHCNF_FLUSHNOWAIT = 0x2000;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant variant);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        private const ushort VtLpWstr = 31;

        [FieldOffset(0)]
        public ushort VariantType;

        [FieldOffset(8)]
        public IntPtr Value;

        public static PropVariant FromString(string value)
        {
            return new PropVariant
            {
                VariantType = VtLpWstr,
                Value = Marshal.StringToCoTaskMemUni(value)
            };
        }

        public readonly string ReadString()
        {
            if (VariantType != VtLpWstr || Value == IntPtr.Zero)
                return null;

            return Marshal.PtrToStringUni(Value);
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        public void GetPath(IntPtr file, int fileCapacity, IntPtr findData, int flags);

        public void GetIDList(out IntPtr idList);

        public void SetIDList(IntPtr idList);

        public void GetDescription(IntPtr name, int nameCapacity);

        public void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

        public void GetWorkingDirectory(IntPtr directory, int directoryCapacity);

        public void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);

        public void GetArguments(IntPtr arguments, int argumentsCapacity);

        public void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);

        public void GetHotkey(out short hotkey);

        public void SetHotkey(short hotkey);

        public void GetShowCmd(out int showCommand);

        public void SetShowCmd(int showCommand);

        public void GetIconLocation(IntPtr iconPath, int iconPathCapacity, out int iconIndex);

        public void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex);

        public void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string relativePath, int reserved);

        public void Resolve(IntPtr window, int flags);

        public void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        public uint GetCount();

        public PropertyKey GetAt(uint index);

        public void GetValue(ref PropertyKey key, out PropVariant value);

        public void SetValue(ref PropertyKey key, ref PropVariant value);

        public void Commit();
    }
}
