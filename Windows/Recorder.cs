using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;

namespace AreaRecorder;

/// Records one rectangle of one monitor to MP4 (H.264 + AAC).
/// Windows.Graphics.Capture gives whole-monitor frames → we crop them on the GPU →
/// a MediaStreamSource feeds the cropped frames and the mixed audio to MediaTranscoder.
sealed class Recorder
{
    const int Fps = 60;

    sealed class VideoSample(ID3D11Texture2D texture, IDirect3DSurface surface, TimeSpan time) : IDisposable
    {
        public IDirect3DSurface Surface { get; } = surface;
        public TimeSpan Time { get; } = time;
        public void Dispose() { Surface.Dispose(); texture.Dispose(); }
    }

    sealed record AudioChunk(byte[] Data, TimeSpan Time, TimeSpan Duration);

    readonly Screen screen;
    readonly AudioMode mode;
    readonly Rectangle crop; // monitor-local physical pixels, even size
    int Width => crop.Width;
    int Height => crop.Height;

    ID3D11Device? device;
    ID3D11DeviceContext? context;
    IDirect3DDevice? winrtDevice;
    GraphicsCaptureItem? item;
    Direct3D11CaptureFramePool? pool;
    GraphicsCaptureSession? session;
    MediaStreamSource? source;
    IRandomAccessStream? output;
    AudioCapture? audioCapture;
    System.Threading.Timer? heartbeat;
    Task? transcode;
    string? tempPath;

    readonly object gpuLock = new();
    ID3D11Texture2D? lastFrame;          // most recent cropped picture
    bool haveFrame;
    TimeSpan lastPushed = TimeSpan.FromTicks(-1);
    long lastPushTimestamp;
    long start;                          // Stopwatch timestamp of time zero

    readonly BlockingCollection<VideoSample> video = new(new ConcurrentQueue<VideoSample>(), 8);
    readonly BlockingCollection<AudioChunk> audio = new();

    public Recorder(Screen screen, Rectangle selection, AudioMode mode)
    {
        this.screen = screen;
        this.mode = mode;
        var b = screen.Bounds;
        var local = new Rectangle(selection.X - b.X, selection.Y - b.Y, selection.Width, selection.Height);
        local.Intersect(new Rectangle(Point.Empty, b.Size));
        int w = Math.Max(16, local.Width & ~1), h = Math.Max(16, local.Height & ~1);
        int x = Math.Clamp(local.X, 0, Math.Max(0, b.Width - w));
        int y = Math.Clamp(local.Y, 0, Math.Max(0, b.Height - h));
        crop = new Rectangle(x, y, w, h);
    }

    public async Task StartAsync()
    {
        try
        {
            // Windows 11: lets us turn off the yellow "being captured" border.
            try { await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless); } catch { }

            D3D11.D3D11CreateDevice(null, DriverType.Hardware,
                DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
                null!, out device, out context).CheckError();
            using (var mt = device!.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
            using (var dxgi = device.QueryInterface<IDXGIDevice>()) winrtDevice = CaptureInterop.CreateDevice(dxgi.NativePointer);

            item = CaptureInterop.CreateItemForMonitor(Native.MonitorFor(screen));
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
            session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = true;
            try { session.IsBorderRequired = false; } catch { }
            lastFrame = CreateTexture();

            if (mode != AudioMode.None)
                audioCapture = new AudioCapture(mode.UsesSystem(), mode.UsesMic());

            start = Stopwatch.GetTimestamp();
            audioCapture?.Start(start, (data, time, duration) =>
            {
                try { audio.Add(new AudioChunk(data, time, duration)); } catch (InvalidOperationException) { }
            });
            pool.FrameArrived += OnFrameArrived;
            session.StartCapture();
            heartbeat = new System.Threading.Timer(_ => Heartbeat(), null, 250, 250);

            tempPath = Path.Combine(Path.GetTempPath(), $"arearecorder-{Guid.NewGuid():N}.mp4");
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(tempPath)!);
            var file = await folder.CreateFileAsync(Path.GetFileName(tempPath), CreationCollisionOption.ReplaceExisting);
            output = await file.OpenAsync(FileAccessMode.ReadWrite);

            source = CreateSource();
            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
            var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, output, CreateProfile());
            if (!prepared.CanTranscode)
                throw new InvalidOperationException($"Кодировщик видео недоступен ({prepared.FailureReason}).");
            transcode = prepared.TranscodeAsync().AsTask();
        }
        catch
        {
            Cleanup();
            if (tempPath != null) try { File.Delete(tempPath); } catch { }
            throw;
        }
    }

    /// Stops, finalizes the file and moves it to the Desktop. Returns the final path.
    public async Task<string> StopAsync()
    {
        heartbeat?.Dispose();
        heartbeat = null;
        if (pool != null) pool.FrameArrived -= OnFrameArrived;
        session?.Dispose();
        session = null;
        audioCapture?.Dispose();
        audioCapture = null;

        // One last frame at the stop moment, so the video is as long as the audio.
        Push(Elapsed(), final: true);
        video.CompleteAdding();
        audio.CompleteAdding();

        try
        {
            if (transcode != null) await transcode;
        }
        finally
        {
            Cleanup();
        }

        var dest = DestinationPath();
        File.Move(tempPath!, dest);
        return dest;
    }

    public static string DestinationPath()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var name = $"Запись экрана {DateTime.Now:yyyy-MM-dd} в {DateTime.Now:HH.mm.ss}";
        var path = Path.Combine(desktop, name + ".mp4");
        for (int n = 2; File.Exists(path); n++)
            path = Path.Combine(desktop, $"{name} ({n}).mp4");
        return path;
    }

    // MARK: Video

    TimeSpan Elapsed() => Stopwatch.GetElapsedTime(start);

    ID3D11Texture2D CreateTexture() => device!.CreateTexture2D(new Texture2DDescription
    {
        Width = (uint)Width,
        Height = (uint)Height,
        MipLevels = 1,
        ArraySize = 1,
        Format = Format.B8G8R8A8_UNorm,
        SampleDescription = new SampleDescription(1, 0),
        Usage = ResourceUsage.Default,
        BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
    });

    void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        using var frame = sender.TryGetNextFrame();
        if (frame == null) return;
        var time = frame.SystemRelativeTime - TimeSpan.FromTicks(start * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
        if (time < TimeSpan.Zero) time = TimeSpan.Zero;

        using var full = new ID3D11Texture2D(CaptureInterop.GetTexture(frame.Surface));
        lock (gpuLock)
        {
            if (context == null || lastFrame == null) return;
            var d = full.Description;
            int right = Math.Min(crop.Right, (int)d.Width), bottom = Math.Min(crop.Bottom, (int)d.Height);
            if (right <= crop.Left || bottom <= crop.Top) return;
            context.CopySubresourceRegion(lastFrame, 0, 0, 0, 0, full, 0,
                new Box(crop.Left, crop.Top, 0, right, bottom, 1));
            haveFrame = true;
            // Screens refresh faster than 60 Hz: keep the picture, but send at most Fps frames.
            if (time - lastPushed < TimeSpan.FromSeconds(1.0 / Fps) - TimeSpan.FromMilliseconds(1)) return;
        }
        Push(time, final: false);
    }

    /// Windows sends frames only when the screen changes; repeat the last one on a still screen.
    void Heartbeat()
    {
        if (Stopwatch.GetElapsedTime(Interlocked.Read(ref lastPushTimestamp)) > TimeSpan.FromMilliseconds(500))
            Push(Elapsed(), final: false);
    }

    void Push(TimeSpan time, bool final)
    {
        VideoSample sample;
        lock (gpuLock)
        {
            if (!haveFrame || context == null || lastFrame == null || video.IsAddingCompleted) return;
            if (time <= lastPushed) time = lastPushed + TimeSpan.FromMilliseconds(1);
            var texture = CreateTexture();
            context.CopyResource(texture, lastFrame);
            using var dxgiSurface = texture.QueryInterface<IDXGISurface>();
            sample = new VideoSample(texture, CaptureInterop.CreateSurface(dxgiSurface.NativePointer), time);
            lastPushed = time;
            Interlocked.Exchange(ref lastPushTimestamp, Stopwatch.GetTimestamp());
        }
        bool added;
        try { added = final ? video.TryAdd(sample, 2000) : video.TryAdd(sample); }
        catch (InvalidOperationException) { added = false; }
        if (!added) sample.Dispose(); // encoder is behind: drop the frame
    }

    // MARK: Encoder

    MediaStreamSource CreateSource()
    {
        var videoProps = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)Width, (uint)Height);
        var videoDesc = new VideoStreamDescriptor(videoProps);
        var mss = mode == AudioMode.None
            ? new MediaStreamSource(videoDesc)
            : new MediaStreamSource(videoDesc, new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(48_000, 2, 16)));
        mss.BufferTime = TimeSpan.Zero;
        mss.CanSeek = false;
        mss.Starting += (_, e) => e.Request.SetActualStartPosition(TimeSpan.Zero);
        mss.SampleRequested += OnSampleRequested;
        return mss;
    }

    MediaEncodingProfile CreateProfile()
    {
        var v = VideoEncodingProperties.CreateH264();
        v.Width = (uint)Width;
        v.Height = (uint)Height;
        v.Bitrate = (uint)Math.Clamp((long)Width * Height * 6, 2_000_000, 40_000_000);
        v.FrameRate.Numerator = Fps;
        v.FrameRate.Denominator = 1;
        v.PixelAspectRatio.Numerator = 1;
        v.PixelAspectRatio.Denominator = 1;
        return new MediaEncodingProfile
        {
            Container = new ContainerEncodingProperties { Subtype = MediaEncodingSubtypes.Mpeg4 },
            Video = v,
            Audio = mode == AudioMode.None ? null : AudioEncodingProperties.CreateAac(48_000, 2, 192_000),
        };
    }

    void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        var request = args.Request;
        var deferral = request.GetDeferral();
        bool isVideo = request.StreamDescriptor is VideoStreamDescriptor;
        Task.Run(() =>
        {
            try
            {
                if (isVideo)
                {
                    if (video.TryTake(out var v, Timeout.Infinite))
                    {
                        var sample = MediaStreamSample.CreateFromDirect3D11Surface(v.Surface, v.Time);
                        sample.Processed += (_, _) => v.Dispose();
                        request.Sample = sample;
                    }
                    else request.Sample = null; // end of stream
                }
                else
                {
                    if (audio.TryTake(out var a, Timeout.Infinite))
                    {
                        var sample = MediaStreamSample.CreateFromBuffer(a.Data.AsBuffer(), a.Time);
                        sample.Duration = a.Duration;
                        request.Sample = sample;
                    }
                    else request.Sample = null;
                }
            }
            catch
            {
                request.Sample = null;
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    void Cleanup()
    {
        heartbeat?.Dispose();
        heartbeat = null;
        session?.Dispose();
        session = null;
        audioCapture?.Dispose();
        audioCapture = null;
        if (!video.IsAddingCompleted) video.CompleteAdding();
        if (!audio.IsAddingCompleted) audio.CompleteAdding();
        while (video.TryTake(out var v)) v.Dispose();
        output?.Dispose();
        output = null;
        lock (gpuLock)
        {
            pool?.Dispose();
            pool = null;
            lastFrame?.Dispose();
            lastFrame = null;
            winrtDevice?.Dispose();
            winrtDevice = null;
            context?.Dispose();
            context = null;
            device?.Dispose();
            device = null;
        }
    }
}
