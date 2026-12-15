using System.Runtime.InteropServices;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Caffeinate: keeps the PC and display awake while on. The execution state is
/// per thread, so always call from the UI thread; it clears itself when the
/// app exits.
/// </summary>
public static class KeepAwake
{
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    public static bool IsOn { get; private set; }

    public static bool Set(bool on)
    {
        var ok = SetThreadExecutionState(on
            ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED
            : ES_CONTINUOUS) != 0;
        if (ok) IsOn = on;
        return ok;
    }
}
