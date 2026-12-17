using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Atoll.Platform.Windows.Interop;

/// <summary>An audio output device.</summary>
public sealed record AudioOutput(string Id, string Name, bool IsDefault);

/// <summary>
/// Lists the sound outputs (speakers, headphones, a monitor's speakers) and
/// makes one the default. Listing uses the documented Core Audio API; Windows
/// has no documented way to change the default, so that uses the
/// <c>IPolicyConfig</c> interface the Sound settings page itself uses, which
/// has been stable since Windows 7 but could change in an update.
/// </summary>
public static class AudioSwitcher
{
    /// <summary>Why the last <see cref="Outputs"/> or <see cref="SetDefault"/> failed, for the log.</summary>
    public static string? LastError { get; private set; }

    public static IReadOnlyList<AudioOutput> Outputs()
    {
        var list = new List<AudioOutput>();
        try
        {
            var en = (IMMDeviceEnumerator)Create(EnumeratorClsid);
            string? defaultId = null;
            if (en.GetDefaultAudioEndpoint(0, 1, out var def) == 0) { def.GetId(out defaultId); Marshal.ReleaseComObject(def); }
            var hr = en.EnumAudioEndpoints(0, 1, out var col); // eRender, DEVICE_STATE_ACTIVE
            if (hr != 0) { LastError = $"EnumAudioEndpoints 0x{hr:X8}"; return list; }
            col.GetCount(out var n);
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) != 0) continue;
                dev.GetId(out var id);
                var name = FriendlyName(dev) ?? "Audio device";
                list.Add(new AudioOutput(id, name, id == defaultId));
                Marshal.ReleaseComObject(dev);
            }
            Marshal.ReleaseComObject(col);
            Marshal.ReleaseComObject(en);
            LastError = null;
        }
        catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    /// <summary>Makes the device the default for everything: apps, music and calls.</summary>
    public static bool SetDefault(string id)
    {
        try
        {
            var policy = (IPolicyConfig)Create(PolicyConfigClsid);
            var ok = true;
            for (var role = 0; role < 3; role++) ok &= policy.SetDefaultEndpoint(id, role) == 0;
            Marshal.ReleaseComObject(policy);
            return ok;
        }
        catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; return false; }
    }

    /// <summary>What kind of device a name suggests, for its icon.</summary>
    public static AudioKind KindOf(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("headphone") || n.Contains("headset") || n.Contains("airpods") || n.Contains("buds")
            || n.Contains("earphone") || n.Contains("wh-") || n.Contains("wf-") || n.Contains("hands-free"))
            return AudioKind.Headphones;
        if (n.Contains("hdmi") || n.Contains("displayport") || n.Contains("display audio") || n.Contains("monitor")
            || n.Contains("nvidia high definition") || n.Contains("amd high definition") || n.Contains("intel(r) display")
            || n.Contains(" tv") || n.StartsWith("tv"))
            return AudioKind.Display;
        return AudioKind.Speakers;
    }

    private static string? FriendlyName(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(0, out var store) != 0) return null;
        try
        {
            var key = new PropertyKey { FormatId = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), PropertyId = 14 };
            if (store.GetValue(ref key, out var v) != 0) return null;
            try { return v.vt == 31 ? Marshal.PtrToStringUni(v.p) : null; }
            finally { PropVariantClear(ref v); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    // ------------------------------------------------------------------
    // Core Audio interop
    // ------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid FormatId; public int PropertyId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant { public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2; }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant v);

    // Created by CLSID rather than [ComImport] classes: VolumeMonitor and
    // AudioMeter declare their own MMDeviceEnumerator, and two managed classes
    // for one CLSID make the runtime fail the cast.
    private static readonly Guid EnumeratorClsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid PolicyConfigClsid = new("870af99c-171d-4f9e-af0d-e63df40c2bc9");

    private static object Create(Guid clsid) => Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, throwOnError: true)!)!;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string id, IntPtr format);
        [PreserveSig] int GetDeviceFormat(string id, bool def, IntPtr format);
        [PreserveSig] int ResetDeviceFormat(string id);
        [PreserveSig] int SetDeviceFormat(string id, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod(string id, bool def, IntPtr defPeriod, IntPtr minPeriod);
        [PreserveSig] int SetProcessingPeriod(string id, IntPtr period);
        [PreserveSig] int GetShareMode(string id, IntPtr mode);
        [PreserveSig] int SetShareMode(string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue(string id, bool fxStore, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue(string id, bool fxStore, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility(string id, bool visible);
    }
}

public enum AudioKind { Speakers, Headphones, Display }
