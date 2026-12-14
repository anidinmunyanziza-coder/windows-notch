using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Listens to the default microphone (winmm waveIn, 16 kHz mono) and reports
/// groups of hand claps. A clap is a sharp jump in loudness over the room's
/// noise floor that dies away within ~100 ms; speech and music rise slower and
/// last longer, so they rarely pass both checks. Claps less than 0.7 s apart
/// form one group; <see cref="Clapped"/> fires once the group ends, with its
/// size. Raised on the capture thread.
/// </summary>
public sealed class ClapDetector : IDisposable
{
    private const int Rate = 16000;
    private const int FrameSamples = Rate / 100;           // 10 ms analysis frames
    private const int BufferSamples = FrameSamples * 4;    // 40 ms driver buffers
    private const int BufferCount = 4;
    private const int DecayFrames = 10;                    // clap must fade by 100 ms
    private const int MinGapFrames = 15;                   // two claps ≥ 150 ms apart
    private const int GroupFrames = 70;                    // group closes after 0.7 s

    public event Action<int>? Clapped;

    /// <summary>0 = only loud, close claps; 1 = quiet claps (more false hits).</summary>
    public double Sensitivity { get; set; } = 0.5;

    private IntPtr _device;
    private IntPtr[] _headers = Array.Empty<IntPtr>();
    private AutoResetEvent? _ready;
    private Thread? _thread;
    private volatile bool _running;

    // Detector state (capture thread only).
    private long _frame;
    private double _floor = 0.002, _prevRms;
    private long _candidateAt = -1, _lastClapAt = -1000;
    private double _candidatePeak;
    private int _groupCount;

    public bool IsRunning => _running;

    /// <summary>Opens the default microphone. Returns false (and stays off) when there is none.</summary>
    public bool Start()
    {
        if (_running) return true;
        _ready = new AutoResetEvent(false);
        var format = new WaveFormat
        {
            wFormatTag = 1, nChannels = 1, nSamplesPerSec = Rate,
            nAvgBytesPerSec = Rate * 2, nBlockAlign = 2, wBitsPerSample = 16,
        };
        if (waveInOpen(out _device, WaveMapper, ref format,
                _ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CallbackEvent) != 0)
        {
            _ready.Dispose();
            _ready = null;
            return false;
        }

        _headers = new IntPtr[BufferCount];
        for (var i = 0; i < BufferCount; i++)
        {
            var h = Marshal.AllocHGlobal(HeaderSize);
            var header = new WaveHeader
            {
                lpData = Marshal.AllocHGlobal(BufferSamples * 2),
                dwBufferLength = BufferSamples * 2,
            };
            Marshal.StructureToPtr(header, h, false);
            waveInPrepareHeader(_device, h, HeaderSize);
            waveInAddBuffer(_device, h, HeaderSize);
            _headers[i] = h;
        }

        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Atoll clap detector" };
        _thread.Start();
        waveInStart(_device);
        return true;
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _ready?.Set();
        _thread?.Join(500);
        waveInReset(_device);
        foreach (var h in _headers)
        {
            waveInUnprepareHeader(_device, h, HeaderSize);
            Marshal.FreeHGlobal(Marshal.PtrToStructure<WaveHeader>(h).lpData);
            Marshal.FreeHGlobal(h);
        }
        waveInClose(_device);
        _headers = Array.Empty<IntPtr>();
        _ready?.Dispose();
        _ready = null;
        _device = IntPtr.Zero;
    }

    private void Loop()
    {
        var samples = new short[BufferSamples];
        while (_running)
        {
            _ready!.WaitOne(200);
            foreach (var h in _headers)
            {
                if (!_running) return;
                var header = Marshal.PtrToStructure<WaveHeader>(h);
                if ((header.dwFlags & WhdrDone) == 0) continue;
                var count = (int)header.dwBytesRecorded / 2;
                Marshal.Copy(header.lpData, samples, 0, count);
                for (var off = 0; off + FrameSamples <= count; off += FrameSamples)
                    Analyse(samples, off);
                waveInAddBuffer(_device, h, HeaderSize);
            }
        }
    }

    private void Analyse(short[] s, int off)
    {
        double sum = 0, peak = 0;
        for (var i = off; i < off + FrameSamples; i++)
        {
            var v = s[i] / 32768.0;
            sum += v * v;
            peak = Math.Max(peak, Math.Abs(v));
        }
        var rms = Math.Sqrt(sum / FrameSamples);
        _frame++;

        var sens = Math.Clamp(Sensitivity, 0, 1);
        var ratio = 22 - 14 * sens;       // loudness jump over the noise floor
        var minPeak = 0.30 - 0.24 * sens; // absolute loudness (full scale = 1)

        if (_candidateAt >= 0)
        {
            var age = _frame - _candidateAt;
            if (age <= 2) _candidatePeak = Math.Max(_candidatePeak, rms);
            else if (age >= DecayFrames)
            {
                // A clap has faded; a voice or a beat is still going.
                if (rms < _candidatePeak * 0.25)
                {
                    _lastClapAt = _candidateAt;
                    _groupCount++;
                }
                _candidateAt = -1;
            }
        }
        else if (rms > _floor * ratio && peak > minPeak && _prevRms < rms / 3
                 && _frame - _lastClapAt >= MinGapFrames)
        {
            _candidateAt = _frame;
            _candidatePeak = rms;
        }
        else
        {
            // Track the room: falls fast, rises slowly (music lifts it, which
            // makes claps over loud music harder to trigger, on purpose).
            var k = rms < _floor ? 0.05 : 0.005;
            _floor = Math.Max(0.0003, _floor + (rms - _floor) * k);
        }

        if (_groupCount > 0 && _candidateAt < 0 && _frame - _lastClapAt > GroupFrames)
        {
            var n = _groupCount;
            _groupCount = 0;
            try { Clapped?.Invoke(n); } catch { /* a handler must not kill capture */ }
        }

        _prevRms = rms;
    }

    public void Dispose() => Stop();

    // ------------------------------------------------------------------
    // winmm
    // ------------------------------------------------------------------

    private const int WaveMapper = -1;
    private const int CallbackEvent = 0x00050000;
    private const int WhdrDone = 0x00000001;
    private static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormat
    {
        public short wFormatTag, nChannels;
        public int nSamplesPerSec, nAvgBytesPerSec;
        public short nBlockAlign, wBitsPerSample, cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr lpData;
        public int dwBufferLength, dwBytesRecorded;
        public IntPtr dwUser;
        public int dwFlags, dwLoops;
        public IntPtr lpNext, reserved;
    }

    [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr hwi, int deviceId, ref WaveFormat format, IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr hwi, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr hwi);
}
