using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Atoll.Platform.Windows.Interop;

/// <summary>
/// Records a whole screen to an MP4 (video only) with Windows' own capture
/// and hardware encoder: Windows.Graphics.Capture frames are fed straight to
/// a MediaTranscoder through a MediaStreamSource. Saves to Videos\Atoll Recordings.
/// </summary>
public sealed class ScreenRecorder
{
    public static ScreenRecorder Shared { get; } = new();

    public bool IsRecording { get; private set; }
    public DateTime StartedAt { get; private set; }

    /// <summary>Recording began (UI thread not guaranteed).</summary>
    public event Action? Started;
    /// <summary>Recording finished: the file path, or null with an error message.</summary>
    public event Action<string?, string?>? Stopped;

    private IDirect3DDevice? _device;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private BlockingCollection<Direct3D11CaptureFrame>? _frames;
    private volatile bool _stopping;
    private TimeSpan? _firstTime;

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Atoll Recordings");

    /// <summary>Starts recording the monitor <paramref name="hmonitor"/>.</summary>
    public async Task<string?> StartAsync(IntPtr hmonitor)
    {
        if (IsRecording) return "Already recording";
        if (!GraphicsCaptureSession.IsSupported()) return "Screen capture isn't supported on this PC";

        string path;
        try
        {
            Directory.CreateDirectory(Folder);
            path = Path.Combine(Folder, $"Recording {DateTime.Now:yyyy-MM-dd HHmmss}.mp4");

            _device = CreateDevice();
            var item = CreateItemForMonitor(hmonitor);
            // Even sizes: H.264 needs them.
            var w = item.Size.Width & ~1;
            var h = item.Size.Height & ~1;

            _frames = new BlockingCollection<Direct3D11CaptureFrame>(boundedCapacity: 2);
            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, item.Size);
            _pool.FrameArrived += (p, _) =>
            {
                var f = p.TryGetNextFrame();
                if (f is null) return;
                // Keep only the newest: drop the frame if the encoder is behind.
                if (_stopping || _frames is null || !_frames.TryAdd(f)) f.Dispose();
            };
            _session = _pool.CreateCaptureSession(item);
            _session.IsCursorCaptureEnabled = true;
            HideBorder(_session);

            var props = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)w, (uint)h);
            var mss = new MediaStreamSource(new VideoStreamDescriptor(props)) { BufferTime = TimeSpan.Zero, IsLive = true };
            mss.Starting += (_, a) => a.Request.SetActualStartPosition(TimeSpan.Zero);
            mss.SampleRequested += OnSampleRequested;

            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            profile.Audio = null;
            profile.Video.Width = (uint)w;
            profile.Video.Height = (uint)h;
            profile.Video.Bitrate = (uint)Math.Clamp(w * h * 4L, 4_000_000, 18_000_000);
            profile.Video.FrameRate.Numerator = 30;
            profile.Video.FrameRate.Denominator = 1;

            var file = await (await StorageFolder.GetFolderFromPathAsync(Folder))
                .CreateFileAsync(Path.GetFileName(path), CreationCollisionOption.GenerateUniqueName);
            path = file.Path;
            var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
            var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(mss, stream, profile);
            if (!prepared.CanTranscode)
            {
                stream.Dispose();
                Cleanup();
                return $"Can't record: {prepared.FailureReason}";
            }

            _stopping = false;
            _firstTime = null;
            _session.StartCapture();
            IsRecording = true;
            StartedAt = DateTime.UtcNow;
            Started?.Invoke();

            _ = Task.Run(async () =>
            {
                string? error = null;
                try { await prepared.TranscodeAsync(); }
                catch (Exception ex) { error = ex.Message; }
                finally
                {
                    stream.Dispose();
                    Cleanup();
                    IsRecording = false;
                }
                Stopped?.Invoke(error is null ? path : null, error);
            });
            return null;
        }
        catch (Exception ex)
        {
            Cleanup();
            IsRecording = false;
            return ex.Message;
        }
    }

    /// <summary>Starts recording the screen under the pointer, or stops a
    /// recording in progress. A failure to start comes back through <see cref="Stopped"/>.</summary>
    public async void Toggle()
    {
        if (IsRecording) { Stop(); return; }
        GetCursorPos(out var p);
        var error = await StartAsync(MonitorFromPoint(p, 2));
        if (error is not null) Stopped?.Invoke(null, error);
    }

    /// <summary>Stops and saves; <see cref="Stopped"/> fires once the file is written.</summary>
    public void Stop()
    {
        if (!IsRecording || _stopping) return;
        _stopping = true;
        _frames?.CompleteAdding();
    }

    private void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        var frames = _frames;
        if (frames is null) { args.Request.Sample = null; return; }
        var deferral = args.Request.GetDeferral();
        try
        {
            // Waits for the next frame; the screen only sends one when something changes.
            if (!frames.TryTake(out var frame, Timeout.Infinite) || frame is null)
            {
                args.Request.Sample = null; // end of stream
                return;
            }
            _firstTime ??= frame.SystemRelativeTime;
            var sample = MediaStreamSample.CreateFromDirect3D11Surface(frame.Surface, frame.SystemRelativeTime - _firstTime.Value);
            sample.Processed += (_, _) => frame.Dispose();
            args.Request.Sample = sample;
        }
        catch (InvalidOperationException)
        {
            args.Request.Sample = null; // completed while waiting
        }
        finally { deferral.Complete(); }
    }

    private void Cleanup()
    {
        try { _session?.Dispose(); } catch { }
        try { _pool?.Dispose(); } catch { }
        if (_frames is not null)
        {
            while (_frames.TryTake(out var f)) f.Dispose();
            _frames.Dispose();
        }
        _session = null;
        _pool = null;
        _frames = null;
        (_device as IDisposable)?.Dispose();
        _device = null;
    }

    // ------------------------------------------------------------------
    // Interop: a Direct3D device and a capture item for a monitor
    // ------------------------------------------------------------------

    private static IDirect3DDevice CreateDevice()
    {
        var hr = D3D11CreateDevice(IntPtr.Zero, 1 /* HARDWARE */, IntPtr.Zero, 0x20 /* BGRA_SUPPORT */,
            IntPtr.Zero, 0, 7 /* SDK_VERSION */, out var d3d, out _, out var context);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        Marshal.Release(context);
        try
        {
            var dxgiIid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, ref dxgiIid, out var dxgi));
            try
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var inspectable));
                try { return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(inspectable); }
                finally { Marshal.Release(inspectable); }
            }
            finally { Marshal.Release(dxgi); }
        }
        finally { Marshal.Release(d3d); }
    }

    private static GraphicsCaptureItem CreateItemForMonitor(IntPtr hmonitor)
    {
        var factory = WinRT.ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var interopIid = typeof(IGraphicsCaptureItemInterop).GUID;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(factory.ThisPtr, ref interopIid, out var interopPtr));
        try
        {
            var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(interopPtr);
            var itemIid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"); // IGraphicsCaptureItem
            var itemPtr = interop.CreateForMonitor(hmonitor, ref itemIid);
            try { return GraphicsCaptureItem.FromAbi(itemPtr); }
            finally { Marshal.Release(itemPtr); }
        }
        finally { Marshal.Release(interopPtr); }
    }

    /// <summary>Turns off the yellow capture border (IGraphicsCaptureSession3,
    /// Windows 11). The project's SDK doesn't project it, so it's called by hand.</summary>
    private static void HideBorder(GraphicsCaptureSession session)
    {
        IntPtr abi = IntPtr.Zero, s3 = IntPtr.Zero;
        try
        {
            abi = WinRT.MarshalInspectable<object>.FromManaged(session);
            var iid = new Guid("f2cdd966-22ae-5ea1-9596-3a289344c3be");
            if (Marshal.QueryInterface(abi, ref iid, out s3) < 0) return; // Windows 10: border stays
            var put = Marshal.GetDelegateForFunctionPointer<PutBool>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(s3), 7 * IntPtr.Size));
            put(s3, 0);
        }
        catch { /* border stays */ }
        finally
        {
            if (s3 != IntPtr.Zero) Marshal.Release(s3);
            if (abi != IntPtr.Zero) Marshal.Release(abi);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PutBool(IntPtr self, byte value);

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow(IntPtr window, ref Guid iid);
        IntPtr CreateForMonitor(IntPtr monitor, ref Guid iid);
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint flags);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
}
