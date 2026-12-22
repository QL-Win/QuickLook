// SPDX-License-Identifier: 0BSD

using System;
using System.Runtime.InteropServices;

namespace QuickLook.Sdk.Internal;

internal static class NativeMethods
{
    private const int ErrorSemTimeout = 121;
    private const uint TokenQuery = 0x0008;
    private const int TokenUserClass = 1;
    private const uint RrfRtRegSz = 0x0002;
    private static readonly IntPtr HkeyCurrentUser = new(unchecked((int)0x80000001));

    public static bool IsWindows { get; } = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    /// <summary>Checks for a pipe without connecting to it.</summary>
    public static bool PipeExists(string fullName)
    {
        return WaitNamedPipeW(fullName, 1) || Marshal.GetLastWin32Error() == ErrorSemTimeout;
    }

    public static string? GetUserSid()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out var token))
            return null;

        var buffer = IntPtr.Zero;
        try
        {
            GetTokenInformation(token, TokenUserClass, IntPtr.Zero, 0, out var length);
            buffer = Marshal.AllocHGlobal((int)length);
            if (!GetTokenInformation(token, TokenUserClass, buffer, length, out length))
                return null;

            // TOKEN_USER starts with SID_AND_ATTRIBUTES, whose first field is the SID pointer
            if (!ConvertSidToStringSidW(Marshal.ReadIntPtr(buffer), out var sid))
                return null;

            try
            {
                return Marshal.PtrToStringUni(sid);
            }
            finally
            {
                LocalFree(sid);
            }
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
            CloseHandle(token);
        }
    }

    public static string? GetRegisteredExePath()
    {
        var buffer = new char[32768];
        var size = (uint)(buffer.Length * sizeof(char));
        if (RegGetValueW(HkeyCurrentUser, @"Software\QuickLook", "ExePath", RrfRtRegSz, IntPtr.Zero, buffer, ref size) != 0)
            return null;

        var length = Array.IndexOf(buffer, '\0');
        return new string(buffer, 0, length < 0 ? buffer.Length : length);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitNamedPipeW(string name, uint timeout);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, uint length, out uint returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSidToStringSidW(IntPtr sid, out IntPtr stringSid);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegGetValueW(IntPtr key, string subKey, string value, uint flags, IntPtr type,
        [Out] char[] data, ref uint size);
}
