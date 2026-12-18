using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace Atoll.Platform.Windows.Interop;

/// <summary>One app's sound on the default output: every audio session the
/// app's process has there, moved together.</summary>
public sealed class AppAudio
{
    private readonly List<object> _volumes; // ISimpleAudioVolume

    internal AppAudio(int pid, string name, string? exePath, bool active, bool system, List<object> volumes)
    {
        Pid = pid;
        Name = name;
        ExePath = exePath;
        IsActive = active;
        IsSystemSounds = system;
        _volumes = volumes;
    }

    public int Pid { get; }
    public string Name { get; }
    public string? ExePath { get; }
    /// <summary>Making sound right now (or a moment ago).</summary>
    public bool IsActive { get; }
    public bool IsSystemSounds { get; }

    /// <summary>0–1, as Windows' volume mixer shows it.</summary>
    public float Volume
    {
        get
        {
            try { return _volumes.Count > 0 && ((AppVolumes.ISimpleAudioVolume)_volumes[0]).GetMasterVolume(out var v) == 0 ? v : 1; }
            catch { return 1; }
        }
        set
        {
            var ctx = Guid.Empty;
            foreach (AppVolumes.ISimpleAudioVolume s in _volumes)
                try { s.SetMasterVolume(Math.Clamp(value, 0, 1), ref ctx); } catch { /* session ended */ }
        }
    }

    public bool Muted
    {
        get
        {
            try { return _volumes.Count > 0 && ((AppVolumes.ISimpleAudioVolume)_volumes[0]).GetMute(out var m) == 0 && m; }
            catch { return false; }
        }
        set
        {
            var ctx = Guid.Empty;
            foreach (AppVolumes.ISimpleAudioVolume s in _volumes)
                try { s.SetMute(value, ref ctx); } catch { /* session ended */ }
        }
    }
}

/// <summary>
/// Per-app volume: the apps with sound sessions on the default output, like
/// Windows' volume mixer. A browser is one app: Windows doesn't split its
/// tabs. Use from the UI thread.
/// </summary>
public static class AppVolumes
{
    public static string? LastError { get; private set; }

    /// <summary>Apps playing now first, then the rest; at most <paramref name="max"/>.</summary>
    public static List<AppAudio> List(int max = 8)
    {
        LastError = null;
        var byPid = new Dictionary<int, (string Name, string? Path, bool Active, bool System, List<object> Vols)>();
        try
        {
            var en = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorClsid, throwOnError: true)!)!;
            if (en.GetDefaultAudioEndpoint(0 /*render*/, 1 /*multimedia*/, out var device) != 0) return new();
            var iid = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out var o) != 0) return new();
            var manager = (IAudioSessionManager2)o;
            if (manager.GetSessionEnumerator(out var sessions) != 0) return new();
            sessions.GetCount(out var count);
            for (var i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out var control) != 0) continue;
                var c2 = (IAudioSessionControl2)control;
                c2.GetState(out var state);
                if (state == 2) continue; // expired
                c2.GetProcessId(out var pid);
                var system = c2.IsSystemSoundsSession() == 0;
                if (system && state != 1) continue; // system sounds only while they play
                var key = system ? -1 : (int)pid;
                if (!byPid.TryGetValue(key, out var app))
                {
                    var (name, path) = system ? ("System sounds", null) : Describe((int)pid);
                    if (name is null) continue; // process already gone
                    app = (name, path, false, system, new List<object>());
                }
                app.Vols.Add(control); // the same object answers ISimpleAudioVolume
                byPid[key] = app with { Active = app.Active || state == 1 };
            }
        }
        catch (Exception ex) { LastError = ex.Message; }

        return byPid
            .Select(kv => new AppAudio(kv.Key, kv.Value.Name, kv.Value.Path, kv.Value.Active, kv.Value.System, kv.Value.Vols))
            .OrderBy(a => a.IsSystemSounds).ThenByDescending(a => a.IsActive).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(max).ToList();
    }

    private static (string? Name, string? Path) Describe(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            string? path = null, description = null;
            try
            {
                path = p.MainModule?.FileName;
                if (path is not null) description = FileVersionInfo.GetVersionInfo(path).FileDescription;
            }
            catch { /* elevated or protected process: name only */ }
            return (FriendlyName(description, p.ProcessName), path);
        }
        catch { return (null, null); }
    }

    /// <summary>The exe's description ("Spotify", "Microsoft Edge"), else its
    /// process name tidied up ("discord" → "Discord").</summary>
    public static string FriendlyName(string? description, string processName)
    {
        var d = description?.Trim();
        if (!string.IsNullOrEmpty(d) && d.Length <= 40 && !d.Contains(".exe", StringComparison.OrdinalIgnoreCase)) return d;
        var n = processName.Trim();
        if (n.Length == 0) return "App";
        return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(n.Replace('_', ' ').Replace('-', ' '));
    }

    // Created by CLSID: AudioMeter and VolumeMonitor declare their own
    // [ComImport] classes for this CLSID, and two of them break the cast.
    private static readonly Guid EnumeratorClsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr ctx);
        [PreserveSig] int GetIconPath(IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr ctx);
        [PreserveSig] int GetGroupingParam(IntPtr param);
        [PreserveSig] int SetGroupingParam(IntPtr param, IntPtr ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr client);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr client);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier(IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
