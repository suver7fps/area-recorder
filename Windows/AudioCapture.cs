using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AreaRecorder;

/// Captures system sound (WASAPI loopback) and/or the default microphone and delivers
/// ONE mixed 48 kHz stereo 16-bit PCM stream, timed by the clock from the recording start.
sealed class AudioCapture : IDisposable
{
    const int Rate = 48_000;
    const int CushionFrames = Rate / 20; // 50 ms kept in the buffers to absorb capture jitter

    readonly List<WasapiCapture> inputs = new();
    readonly MixingSampleProvider mixer;
    readonly bool micEnabled;
    WasapiOut? silence;
    Thread? pump;
    volatile bool running;

    public AudioCapture(bool system, bool mic)
    {
        micEnabled = mic;
        mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2)) { ReadFully = true };
        if (system)
        {
            // Loopback delivers nothing while nothing plays; playing silence keeps it continuous.
            silence = new WasapiOut(AudioClientShareMode.Shared, 50);
            silence.Init(new SilenceProvider(WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2)));
            Add(new WasapiLoopbackCapture());
        }
        if (mic)
            Add(new WasapiCapture());
    }

    void Add(WasapiCapture capture)
    {
        var buffer = new BufferedWaveProvider(capture.WaveFormat)
        {
            BufferDuration = TimeSpan.FromSeconds(3),
            DiscardOnBufferOverflow = true,
            ReadFully = true,
        };
        capture.DataAvailable += (_, e) => buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
        inputs.Add(capture);
        mixer.AddMixerInput(ToStereo48k(buffer.ToSampleProvider()));
    }

    static ISampleProvider ToStereo48k(ISampleProvider s)
    {
        if (s.WaveFormat.Channels == 1) s = new MonoToStereoSampleProvider(s);
        else if (s.WaveFormat.Channels > 2) s = new DownmixToStereo(s);
        if (s.WaveFormat.SampleRate != Rate) s = new WdlResamplingSampleProvider(s, Rate);
        return s;
    }

    /// <param name="startTimestamp">Stopwatch timestamp of the recording start (time zero).</param>
    /// <param name="sink">PCM bytes, their position on the timeline, their duration.</param>
    public void Start(long startTimestamp, Action<byte[], TimeSpan, TimeSpan> sink)
    {
        try
        {
            silence?.Play();
            foreach (var input in inputs) input.StartRecording();
        }
        catch (COMException e) when (micEnabled && (uint)e.HResult == 0x80070005)
        {
            throw new InvalidOperationException(
                "Нет доступа к микрофону. Разрешите его в Параметрах → Конфиденциальность и защита → Микрофон " +
                "(«Разрешить классическим приложениям доступ к микрофону»).", e);
        }
        running = true;
        pump = new Thread(() => Pump(startTimestamp, sink)) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        pump.Start();
    }

    void Pump(long start, Action<byte[], TimeSpan, TimeSpan> sink)
    {
        long written = 0;
        var floats = new float[Rate * 2];
        while (running)
        {
            Thread.Sleep(10);
            long elapsed = (Stopwatch.GetTimestamp() - start) * Rate / Stopwatch.Frequency - CushionFrames;
            long need = Math.Min(elapsed - written, Rate);
            if (need < Rate / 100) continue;

            int count = (int)need * 2;
            mixer.Read(floats, 0, count);
            var bytes = new byte[count * 2];
            var pcm = MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
            for (int i = 0; i < count; i++)
                pcm[i] = (short)Math.Clamp(floats[i] * 32767f, short.MinValue, short.MaxValue);

            sink(bytes, Ticks(written), Ticks(need));
            written += need;
        }
    }

    static TimeSpan Ticks(long frames) => TimeSpan.FromTicks(frames * TimeSpan.TicksPerSecond / Rate);

    public void Dispose()
    {
        running = false;
        pump?.Join(1000);
        foreach (var input in inputs)
        {
            try { input.StopRecording(); } catch { }
            input.Dispose();
        }
        inputs.Clear();
        try { silence?.Stop(); } catch { }
        silence?.Dispose();
        silence = null;
    }

    /// 5.1 / 7.1 → stereo: L = FL + 0.707·C, R = FR + 0.707·C (standard WAVE channel order).
    sealed class DownmixToStereo : ISampleProvider
    {
        readonly ISampleProvider source;
        readonly int channels;
        float[] buffer = Array.Empty<float>();

        public DownmixToStereo(ISampleProvider source)
        {
            this.source = source;
            channels = source.WaveFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] dest, int offset, int count)
        {
            int frames = count / 2;
            if (buffer.Length < frames * channels) buffer = new float[frames * channels];
            int read = source.Read(buffer, 0, frames * channels) / channels;
            for (int f = 0; f < read; f++)
            {
                int i = f * channels;
                float c = channels > 2 ? buffer[i + 2] * 0.707f : 0f;
                dest[offset + f * 2] = Math.Clamp(buffer[i] + c, -1f, 1f);
                dest[offset + f * 2 + 1] = Math.Clamp(buffer[i + 1] + c, -1f, 1f);
            }
            return read * 2;
        }
    }
}
