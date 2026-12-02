// Path-UP Audio Metadata 1.1.1 | Frantisek Zustin, Path-UP s.r.o.
// GPL-3.0-or-later, as part of QuickLook. Windows / .NET Framework 4.6.2.
// Build with Build-AudioMetadata.ps1; open an audio preview with Space.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace QuickLook.Plugin.VideoViewer.AudioTrack;

// ######## PlaybackPeakMeter ########
// Reads Windows audio sessions belonging to this process on a dedicated MTA thread.
// No capture, second decoder, file access or system-wide audio metering.
internal sealed class PlaybackPeakMeter : IDisposable
{
    internal sealed class Reading
    {
        internal readonly float Left, Right;
        internal readonly bool Stereo;
        internal Reading(float left, float right, bool stereo)
        { Left = left; Right = right; Stereo = stereo; }
    }

    private volatile Reading _latest;
    private volatile bool _stopped;
    private readonly uint _pid;
    internal Reading Latest => _latest;

    // ######## Constructor ########
    // Starts a background worker; returns immediately to the preview UI.
    internal PlaybackPeakMeter()
    {
        using (var process = Process.GetCurrentProcess()) _pid = (uint)process.Id;
        var worker = new Thread(Run) { IsBackground = true, Name = "QuickLook peak meter" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    // ######## Dispose ########
    // Signals worker to release its COM interfaces without blocking preview closure.
    public void Dispose() { _stopped = true; _latest = null; }

    // ######## Run ########
    // Discovers active process sessions and samples the cached meter until stopped.
    private void Run()
    {
        object session = null;
        try
        {
            while (!_stopped)
            {
                try
                {
                    if (session == null) session = FindSession();
                    if (session == null) { _latest = null; Thread.Sleep(250); continue; }
                    var control = (ISessionControl2)session;
                    if (control.GetState(out int state) < 0 || state != 1)
                    { Release(session); session = null; _latest = null; Thread.Sleep(100); continue; }
                    var meter = (IMeter)session;
                    Reading value = null;
                    if (meter.GetMeteringChannelCount(out uint count) >= 0 && count == 2)
                    {
                        var peaks = new float[2];
                        if (meter.GetChannelsPeakValues(2, peaks) >= 0)
                            value = new Reading(peaks[0], peaks[1], true);
                    }
                    if (value == null && meter.GetPeakValue(out float peak) >= 0)
                        value = new Reading(peak, 0, false);
                    if (value == null) { Release(session); session = null; }
                    if (!_stopped) _latest = value;
                    Thread.Sleep(40);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex); Release(session); session = null; _latest = null;
                    Thread.Sleep(500);
                }
            }
        }
        finally { Release(session); _latest = null; }
    }

    // ######## FindSession ########
    // Returns a matching active session RCW, or null; releases all other COM objects.
    private object FindSession()
    {
        object enumerator = null, devices = null;
        try
        {
            enumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
            Marshal.ThrowExceptionForHR(((IDeviceEnumerator)enumerator).EnumAudioEndpoints(0, 1, out var collection));
            devices = collection;
            Marshal.ThrowExceptionForHR(collection.GetCount(out uint count));
            for (uint i = 0; i < count && !_stopped; i++)
            {
                object device = null, manager = null, sessions = null;
                try
                {
                    Marshal.ThrowExceptionForHR(collection.Item(i, out var endpoint)); device = endpoint;
                    var iid = typeof(ISessionManager2).GUID;
                    Marshal.ThrowExceptionForHR(endpoint.Activate(ref iid, 23, IntPtr.Zero, out manager));
                    Marshal.ThrowExceptionForHR(((ISessionManager2)manager).GetSessionEnumerator(out var list)); sessions = list;
                    Marshal.ThrowExceptionForHR(list.GetCount(out int n));
                    for (int j = 0; j < n; j++)
                    {
                        object candidate = null;
                        try
                        {
                            Marshal.ThrowExceptionForHR(list.GetSession(j, out candidate));
                            var c = candidate as ISessionControl2;
                            if (c != null && c.GetProcessId(out uint pid) == 0 && pid == _pid &&
                                c.GetState(out int state) >= 0 && state == 1 && candidate is IMeter)
                            { var result = candidate; candidate = null; return result; }
                        }
                        finally { Release(candidate); }
                    }
                }
                catch (Exception ex) { Debug.WriteLine(ex); }
                finally { Release(sessions); Release(manager); Release(device); }
            }
            return null;
        }
        finally { Release(devices); Release(enumerator); }
    }

    // ######## Release ########
    // Releases one owned COM reference on the worker thread.
    private static void Release(object value)
    { if (value != null && Marshal.IsComObject(value)) { try { Marshal.ReleaseComObject(value); } catch (Exception ex) { Debug.WriteLine(ex); } } }

    // Windows Core Audio ABI: unused slots are retained in native vtable order.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    { [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IDeviceCollection collection); }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceCollection
    { [PreserveSig] int GetCount(out uint count); [PreserveSig] int Item(uint index, out IDevice device); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    { [PreserveSig] int Activate(ref Guid iid, uint clsctx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object result); }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(ref Guid id, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(ref Guid id, uint flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out ISessionEnumerator enumerator);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionEnumerator
    { [PreserveSig] int GetCount(out int count); [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object control); }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, ref Guid context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid grouping);
        [PreserveSig] int SetGroupingParam(ref Guid grouping, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
    }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMeter
    {
        [PreserveSig] int GetPeakValue(out float peak);
        [PreserveSig] int GetMeteringChannelCount(out uint count);
        [PreserveSig] int GetChannelsPeakValues(uint count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex=0)] float[] peaks);
    }
}
