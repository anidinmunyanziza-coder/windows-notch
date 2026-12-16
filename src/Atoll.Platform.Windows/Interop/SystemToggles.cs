using System;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Radios;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// The switches behind Control Center: Wi-Fi and Bluetooth radios, dark mode,
/// microphone mute and display brightness. Every call fails soft (null /
/// false) where the PC doesn't have the thing.
/// </summary>
public static class SystemToggles
{
    // ------------------------------------------------------------------
    // Radios
    // ------------------------------------------------------------------

    /// <summary>On / off for the first radio of a kind; null if there is none.</summary>
    public static async Task<bool?> GetRadioAsync(RadioKind kind)
    {
        try
        {
            var radio = (await Radio.GetRadiosAsync()).FirstOrDefault(r => r.Kind == kind);
            return radio is null ? null : radio.State == RadioState.On;
        }
        catch { return null; }
    }

    /// <summary>Turns a radio on or off; false if Windows refused.</summary>
    public static async Task<bool> SetRadioAsync(RadioKind kind, bool on)
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) return false;
            var radio = (await Radio.GetRadiosAsync()).FirstOrDefault(r => r.Kind == kind);
            if (radio is null) return false;
            return await radio.SetStateAsync(on ? RadioState.On : RadioState.Off) == RadioAccessStatus.Allowed;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------
    // Dark mode
    // ------------------------------------------------------------------

    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool DarkMode
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(Personalize);
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Personalize);
            k.SetValue("AppsUseLightTheme", value ? 0 : 1, RegistryValueKind.DWord);
            k.SetValue("SystemUsesLightTheme", value ? 0 : 1, RegistryValueKind.DWord);
            // Tell open apps and the taskbar to restyle.
            SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 500, out _);
        }
    }

    // ------------------------------------------------------------------
    // Brightness (built-in screens; external monitors usually don't answer)
    // ------------------------------------------------------------------

    /// <summary>0–100, or null when the screen can't be dimmed from Windows.</summary>
    public static int? Brightness
    {
        get
        {
            try
            {
                using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
                foreach (var o in s.Get()) return Convert.ToInt32(o["CurrentBrightness"]);
            }
            catch { }
            return null;
        }
    }

    public static void SetBrightness(int percent)
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (ManagementObject o in s.Get())
                o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)Math.Clamp(percent, 0, 100) });
        }
        catch { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);
}
