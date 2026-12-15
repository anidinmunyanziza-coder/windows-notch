using System.Net.NetworkInformation;
using Windows.Networking.Connectivity;

namespace Atoll.Platform.Windows.Interop;

/// <summary>Internet reachability, connection name (Wi-Fi SSID or adapter
/// profile) and whether a VPN adapter is up.</summary>
public sealed record NetworkSnapshot(bool Online, string? Name, bool Wlan, bool Vpn);

/// <summary>
/// Watches network changes and raises <see cref="Changed"/> (old, new) once
/// things settle — connectivity flaps for a few seconds while Windows probes,
/// so changes are debounced. Events arrive on a thread-pool thread.
/// </summary>
public sealed class NetworkMonitor
{
    private static readonly string[] VpnHints = { "vpn", "wireguard", "wintun", "tap-windows", "openvpn", "tailscale", "zerotier" };
    private static NetworkMonitor? _shared;
    public static NetworkMonitor Shared => _shared ??= new NetworkMonitor();

    public event Action<NetworkSnapshot, NetworkSnapshot>? Changed;

    private readonly Timer _debounce;
    private NetworkSnapshot _last;
    public NetworkSnapshot Current => _last;

    private NetworkMonitor()
    {
        _last = Read();
        _debounce = new Timer(_ => Settle());
        NetworkInformation.NetworkStatusChanged += _ => _debounce.Change(2500, Timeout.Infinite);
        NetworkChange.NetworkAddressChanged += (_, _) => _debounce.Change(2500, Timeout.Infinite);
    }

    private void Settle()
    {
        var now = Read();
        NetworkSnapshot old;
        lock (VpnHints)
        {
            if (now == _last) return;
            old = _last;
            _last = now;
        }
        Changed?.Invoke(old, now);
    }

    private static NetworkSnapshot Read()
    {
        bool online = false, wlan = false, vpn = false;
        string? name = null;
        try
        {
            var p = NetworkInformation.GetInternetConnectionProfile();
            if (p is not null)
            {
                online = p.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
                name = p.ProfileName;
                wlan = p.IsWlanConnectionProfile;
            }
        }
        catch { /* WinRT unavailable: treat as offline */ }
        try
        {
            vpn = NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                n.OperationalStatus == OperationalStatus.Up
                && (n.NetworkInterfaceType == NetworkInterfaceType.Ppp
                    || VpnHints.Any(h => n.Description.Contains(h, StringComparison.OrdinalIgnoreCase)
                                      || n.Name.Contains(h, StringComparison.OrdinalIgnoreCase))));
        }
        catch { }
        return new NetworkSnapshot(online, online ? name : null, online && wlan, vpn);
    }
}
