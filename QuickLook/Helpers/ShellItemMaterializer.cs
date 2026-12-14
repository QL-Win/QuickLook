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
using QuickLook.NativeMethods;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace QuickLook.Helpers;

/// <summary>
///     Copies a non-filesystem shell item (an MTP phone file, a file inside a zip folder, ...)
///     into a temporary file so the existing path-based preview plugins can read it.
/// </summary>
internal static class ShellItemMaterializer
{
    private const string TempRootFolderName = "QuickLook.ShellItems";
    private const uint SfgaoStream = 0x00400000;
    private const uint SfgaoFolder = 0x20000000;
    private const uint CopyFlags =
        0x0004 | // FOF_SILENT
        0x0010 | // FOF_NOCONFIRMATION
        0x0200 | // FOF_NOCONFIRMMKDIR
        0x0400 | // FOF_NOERRORUI
        0x00100000; // FOFX_EARLYFAILURE

    private static readonly string TempRoot = Path.Combine(Path.GetTempPath(), TempRootFolderName);
    private static readonly object Gate = new object();
    private static int _staleCleanupDone;

    private static readonly Guid IidShellItem = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private static readonly Guid BhidStream = new Guid("1CEBB3AB-7C10-499A-A417-92CA16C4CB83");
    private static readonly Guid IidStream = new Guid("0000000C-0000-0000-C000-000000000046");

    internal static string TryMaterialize(VirtualItemInfo info, CancellationToken cancellationToken)
    {
        if (!info.CanMaterialize)
            return null;

        lock (Gate)
        {
            if (cancellationToken.IsCancellationRequested)
                return null;

            CleanupStaleOnce();

            var directory = CreateWorkDirectory();
            var destination = Path.Combine(directory, MakeSafeFileName(info.EffectiveName));
            IShellItem item = null;
            var pidl = IntPtr.Zero;

            try
            {
                pidl = Marshal.AllocCoTaskMem(info.Pidl.Length);
                Marshal.Copy(info.Pidl, 0, pidl, info.Pidl.Length);

                var iid = IidShellItem;
                var hr = SHCreateItemFromIDList(pidl, ref iid, out item);
                if (hr < 0 || item == null)
                {
                    LogFailure(info, $"SHCreateItemFromIDList 0x{hr:X8}");
                    DiscardDirectory(directory);
                    return null;
                }

                hr = item.GetAttributes(SfgaoFolder | SfgaoStream, out var attributes);
                var outcome = CopyViaStream(item, destination, info.DateModified, cancellationToken);
                if (outcome == CopyOutcome.Success)
                    return destination;

                TryDeleteFile(destination);
                // A real folder must not be handed to the copy engine. Stream-only items with an
                // extension are still files; attributes on some phones report those as folders.
                if (info.IsFolder || outcome != CopyOutcome.Failed || cancellationToken.IsCancellationRequested)
                {
                    if (outcome != CopyOutcome.Cancelled)
                        LogFailure(info, $"stream {outcome}, attributes 0x{attributes:X8}");
                    DiscardDirectory(directory);
                    return null;
                }

                if (!CopyViaOperation(item, directory, Path.GetFileName(destination))
                    || cancellationToken.IsCancellationRequested)
                {
                    if (!cancellationToken.IsCancellationRequested)
                        LogFailure(info, $"shell copy failed, attributes 0x{attributes:X8}");
                    DiscardDirectory(directory);
                    return null;
                }

                var produced = File.Exists(destination) ? destination : FindSingleFile(directory);
                if (produced == null)
                {
                    LogFailure(info, "shell copy produced no file");
                    DiscardDirectory(directory);
                    return null;
                }

                var length = new FileInfo(produced).Length;
                if (length > VirtualItemInfo.MaxMaterializedBytes || length == 0)
                {
                    LogFailure(info, $"copied {length} bytes");
                    DiscardDirectory(directory);
                    return null;
                }

                TryApplyTimestamp(produced, info.DateModified);
                return produced;
            }
            catch (Exception ex)
            {
                LogFailure(info, ex.Message);
                DiscardDirectory(directory);
                return null;
            }
            finally
            {
                if (item != null)
                    ReleaseCom(item);
                if (pidl != IntPtr.Zero)
                    Marshal.FreeCoTaskMem(pidl);
            }
        }
    }

    internal static void DeleteTree(string path)
    {
        var directory = OwnedDirectory(path);
        if (directory == null)
            return;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            for (var attempt = 0; attempt < 40; attempt++)
            {
                try
                {
                    if (!Directory.Exists(directory))
                        return;

                    Directory.Delete(directory, true);
                    return;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }

                Thread.Sleep(250);
            }
        });
    }

    private static void LogFailure(VirtualItemInfo info, string reason)
    {
        ProcessHelper.WriteLog($"Could not preview \"{info.EffectiveName}\": {reason}");
    }

    private static CopyOutcome CopyViaStream(IShellItem item, string destination,
        DateTime? modified, CancellationToken cancellationToken)
    {
        IntPtr streamPointer;
        var hr = item.BindToHandler(IntPtr.Zero, BhidStream, IidStream, out streamPointer);
        if (hr < 0 || streamPointer == IntPtr.Zero)
        {
            Debug.WriteLine($"BindToHandler(BHID_Stream) failed: 0x{hr:X8}");
            if (streamPointer != IntPtr.Zero)
                Marshal.Release(streamPointer);
            return CopyOutcome.Failed;
        }

        IReadStream stream = null;
        try
        {
            stream = (IReadStream)Marshal.GetObjectForIUnknown(streamPointer);
            Marshal.Release(streamPointer);
            streamPointer = IntPtr.Zero;

            var position = Marshal.AllocHGlobal(8);
            try
            {
                stream.Seek(0, 0, position);
            }
            finally
            {
                Marshal.FreeHGlobal(position);
            }

            var buffer = new byte[256 * 1024];
            var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            var readCount = Marshal.AllocHGlobal(4);
            long total = 0;
            try
            {
                using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    while (true)
                    {
                        if (cancellationToken.IsCancellationRequested)
                            return CopyOutcome.Cancelled;

                        Marshal.WriteInt32(readCount, 0);
                        hr = stream.Read(pinned.AddrOfPinnedObject(), buffer.Length, readCount);
                        if (hr < 0)
                        {
                            Debug.WriteLine($"IStream.Read failed: 0x{hr:X8}");
                            return CopyOutcome.Failed;
                        }

                        var read = Marshal.ReadInt32(readCount);
                        if (read <= 0)
                            break;
                        if (read > buffer.Length)
                            return CopyOutcome.Failed;

                        output.Write(buffer, 0, read);
                        total += read;
                        if (total > VirtualItemInfo.MaxMaterializedBytes)
                            return CopyOutcome.TooLarge;
                    }
                }
            }
            finally
            {
                pinned.Free();
                Marshal.FreeHGlobal(readCount);
            }

            // Phone metadata often reports 0 or a rounded size. A completed read is the file.
            if (total <= 0)
                return CopyOutcome.Failed;

            TryApplyTimestamp(destination, modified);
            return CopyOutcome.Success;
        }
        finally
        {
            if (streamPointer != IntPtr.Zero)
                Marshal.Release(streamPointer);
            if (stream != null)
                ReleaseCom(stream);
        }
    }

    private static bool CopyViaOperation(IShellItem item, string directory, string fileName)
    {
        IShellItem destination = null;
        IFileOperation operation = null;
        try
        {
            var iid = IidShellItem;
            var hr = SHCreateItemFromParsingName(directory, IntPtr.Zero, ref iid, out destination);
            if (hr < 0 || destination == null)
            {
                Debug.WriteLine($"SHCreateItemFromParsingName failed: 0x{hr:X8}");
                return false;
            }

            operation = (IFileOperation)new FileOperationComObject();
            hr = operation.SetOperationFlags(CopyFlags);
            if (hr < 0)
                return false;

            hr = operation.CopyItem(item, destination, fileName, IntPtr.Zero);
            if (hr < 0)
            {
                Debug.WriteLine($"IFileOperation.CopyItem failed: 0x{hr:X8}");
                return false;
            }

            hr = operation.PerformOperations();
            if (hr < 0)
            {
                Debug.WriteLine($"IFileOperation.PerformOperations failed: 0x{hr:X8}");
                return false;
            }

            hr = operation.GetAnyOperationsAborted(out var aborted);
            return hr >= 0 && !aborted;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return false;
        }
        finally
        {
            if (operation != null)
                ReleaseCom(operation);
            if (destination != null)
                ReleaseCom(destination);
        }
    }

    private static string CreateWorkDirectory()
    {
        Directory.CreateDirectory(TempRoot);
        var directory = Path.Combine(TempRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void CleanupStaleOnce()
    {
        if (Interlocked.Exchange(ref _staleCleanupDone, 1) != 0)
            return;

        try
        {
            if (!Directory.Exists(TempRoot))
                return;

            var cutoff = DateTime.UtcNow.AddDays(-2);
            foreach (var directory in Directory.GetDirectories(TempRoot))
            {
                try
                {
                    if (Path.GetFileName(directory).Length != 32)
                        continue;
                    if (Directory.GetCreationTimeUtc(directory) > cutoff)
                        continue;

                    Directory.Delete(directory, true);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private static string FindSingleFile(string directory)
    {
        var files = Directory.GetFiles(directory);
        return files.Length == 1 ? files[0] : null;
    }

    private static void TryApplyTimestamp(string path, DateTime? modified)
    {
        if (modified == null)
            return;

        try
        {
            File.SetLastWriteTime(path, modified.Value);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private static void DiscardDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
        catch (Exception)
        {
            DeleteTree(directory);
        }
    }

    private static string OwnedDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return null;
        }

        var root = Path.GetFullPath(TempRoot).TrimEnd(Path.DirectorySeparatorChar);
        var prefix = root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var directory = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(directory))
            return null;

        directory = Path.GetFullPath(directory);
        if (!directory.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        if (string.Equals(directory.TrimEnd(Path.DirectorySeparatorChar), root, StringComparison.OrdinalIgnoreCase))
            return null;

        return directory;
    }

    private static string MakeSafeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            name = "file";

        var invalid = Path.GetInvalidFileNameChars();
        var chars = new char[name.Length];
        for (var i = 0; i < name.Length; i++)
            chars[i] = Array.IndexOf(invalid, name[i]) >= 0 ? '_' : name[i];

        var safe = new string(chars).Trim().TrimEnd('.', ' ');
        if (safe.Length == 0)
            safe = "file";

        var baseName = Path.GetFileNameWithoutExtension(safe);
        if (IsReservedDeviceName(baseName))
            safe = "_" + safe;

        if (safe.Length > 180)
        {
            var extension = Path.GetExtension(safe);
            if (extension.Length > 20)
                extension = string.Empty;
            safe = safe.Substring(0, 180 - extension.Length) + extension;
        }

        return safe;
    }

    private static bool IsReservedDeviceName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;

        switch (name.ToUpperInvariant())
        {
            case "CON":
            case "PRN":
            case "AUX":
            case "NUL":
            case "COM1":
            case "COM2":
            case "COM3":
            case "COM4":
            case "COM5":
            case "COM6":
            case "COM7":
            case "COM8":
            case "COM9":
            case "LPT1":
            case "LPT2":
            case "LPT3":
            case "LPT4":
            case "LPT5":
            case "LPT6":
            case "LPT7":
            case "LPT8":
            case "LPT9":
                return true;
            default:
                return false;
        }
    }

    private static void ReleaseCom(object comObject)
    {
        try
        {
            Marshal.FinalReleaseComObject(comObject);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private enum CopyOutcome
    {
        Success,
        Failed,
        TooLarge,
        Cancelled,
    }

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHCreateItemFromIDList(
        IntPtr pidl,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path,
        IntPtr bindingContext,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(
            IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid bhid,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            out IntPtr ppv);

        void GetParent(out IShellItem parent);

        void GetDisplayName(uint sigdnName, out IntPtr name);

        [PreserveSig]
        int GetAttributes(uint mask, out uint attributes);

        void Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport]
    [Guid("0000000c-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IReadStream
    {
        [PreserveSig]
        int Read(IntPtr buffer, int count, IntPtr bytesRead);

        [PreserveSig]
        int Write(IntPtr buffer, int count, IntPtr bytesWritten);

        [PreserveSig]
        int Seek(long offset, int origin, IntPtr newPosition);
    }

    [ComImport]
    [Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
    private class FileOperationComObject
    {
    }

    [ComImport]
    [Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IntPtr sink, out uint cookie);

        void Unadvise(uint cookie);

        [PreserveSig]
        int SetOperationFlags(uint operationFlags);

        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);

        void SetProgressDialog(IntPtr dialog);

        void SetProperties(IntPtr propertyArray);

        void SetOwnerWindow(IntPtr owner);

        void ApplyPropertiesToItem(IShellItem item);

        void ApplyPropertiesToItems(IntPtr items);

        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);

        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);

        void MoveItem(IShellItem item, IShellItem destinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);

        void MoveItems(IntPtr items, IShellItem destinationFolder);

        [PreserveSig]
        int CopyItem(
            IShellItem item,
            IShellItem destinationFolder,
            [MarshalAs(UnmanagedType.LPWStr)] string copyName,
            IntPtr sink);

        void CopyItems(IntPtr items, IShellItem destinationFolder);

        void DeleteItem(IShellItem item, IntPtr sink);

        void DeleteItems(IntPtr items);

        void NewItem(
            IShellItem destinationFolder,
            uint fileAttributes,
            [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string templateName,
            IntPtr sink);

        [PreserveSig]
        int PerformOperations();

        [PreserveSig]
        int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
