using System.Runtime.InteropServices;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Windows Do Not Disturb / Focus. The shell publishes the active quiet-hours
/// profile in the WNF state WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED
/// (0 = off, anything else = notifications silenced). Undocumented but stable
/// since Windows 10 1803; polled every 1.5 s. <see cref="Changed"/> arrives on
/// a thread-pool thread.
/// </summary>
public sealed class FocusMonitor
{
    private const ulong WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED = 0x0D83063EA3BF1C75;
    private static FocusMonitor? _shared;
    public static FocusMonitor Shared => _shared ??= new FocusMonitor();

    public event Action<bool>? Changed;
    public bool IsOn { get; private set; }

    private readonly Timer _poll;

    [DllImport("ntdll.dll")]
    private static extern int NtQueryWnfStateData(ref ulong stateName, IntPtr typeId, IntPtr explicitScope,
        out uint changeStamp, out int buffer, ref uint bufferSize);

    private FocusMonitor()
    {
        IsOn = Read();
        _poll = new Timer(_ =>
        {
            var on = Read();
            if (on == IsOn) return;
            IsOn = on;
            Changed?.Invoke(on);
        }, null, 1500, 1500);
    }

    private static bool Read()
    {
        try
        {
            var name = WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED;
            uint size = sizeof(int);
            return NtQueryWnfStateData(ref name, IntPtr.Zero, IntPtr.Zero, out _, out var profile, ref size) == 0
                   && size >= sizeof(int) && profile != 0;
        }
        catch { return false; }
    }
}
