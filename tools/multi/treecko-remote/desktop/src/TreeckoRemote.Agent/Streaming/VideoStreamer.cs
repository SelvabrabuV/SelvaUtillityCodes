using System.Diagnostics;
using Microsoft.Extensions.Logging;
using TreeckoRemote.Core.Display;
using TreeckoRemote.Core.Streaming;
using TreeckoRemote.Windows.Capture;
using TreeckoRemote.Windows.Native;
using TreeckoRemote.Windows.Video;

namespace TreeckoRemote.Agent.Streaming;

public sealed record StreamInfo(string MonitorId, int Width, int Height, int Fps, int Kbps, string Codec, string Encoder, string CaptureMethod, string Tier, string Quality);

public sealed class StreamerStats
{
    public double CaptureFps { get; set; }
    public double EncodedFps { get; set; }
    public double AvgEncodeMs { get; set; }
    public double SentKbps { get; set; }
    public long FramesDropped { get; set; }
    public long KeyFrames { get; set; }
    public string State { get; set; } = "starting";
}

/// <summary>
/// One capture → convert → encode loop on a dedicated thread.
///
/// Latency rules:
///  - Only the newest desktop image is ever encoded. Desktop Duplication itself coalesces
///    frames we did not pick up, so nothing queues behind the encoder.
///  - The sink is called synchronously; a sink that cannot keep up must drop and ask for a
///    key frame instead of buffering.
///  - When the screen is static, the last frame is re-sent about once a second so the
///    client's stats and decoder stay alive, at almost no bitrate.
/// Input never passes through this thread.
/// </summary>
public sealed class VideoStreamer : IDisposable
{
    private readonly IMonitorProvider _monitors;
    private readonly AdaptiveBitrateController _abr;
    private readonly VideoCodec _codec;
    private readonly bool _preferHardware;
    private readonly Action<EncodedFrame, StreamInfo> _sink;
    private readonly ILogger _log;
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;
    private readonly object _gate = new();

    private string _monitorId;
    private volatile bool _keyFrameRequested = true;
    private volatile bool _reconfigure = true;
    private bool _hardwareFailed;
    private StreamInfo? _info;

    public VideoStreamer(IMonitorProvider monitors, string monitorId, VideoCodec codec, QualityMode quality, bool preferHardware,
        Action<EncodedFrame, StreamInfo> sink, ILogger log)
    {
        _monitors = monitors;
        _monitorId = monitorId;
        _codec = codec;
        _preferHardware = preferHardware;
        _sink = sink;
        _log = log;
        _abr = new AdaptiveBitrateController(quality);
        _thread = new Thread(Run) { IsBackground = true, Name = "video streamer", Priority = ThreadPriority.AboveNormal };
    }

    public StreamerStats Stats { get; } = new();
    public StreamInfo? Info { get { lock (_gate) return _info; } }
    public QualityMode Quality => _abr.Mode;

    /// <summary>Raised on the streamer thread when resolution, codec, monitor, or bitrate tier changes.</summary>
    public event Action<StreamInfo>? InfoChanged;

    /// <summary>Raised when capture is impossible (lock screen, UAC prompt) or recovers.</summary>
    public event Action<bool, string>? AvailabilityChanged;

    public void Start() => _thread.Start();

    public void RequestKeyFrame() => _keyFrameRequested = true;

    public void SelectMonitor(string monitorId)
    {
        lock (_gate) _monitorId = monitorId;
        _reconfigure = true;
    }

    public void SetQuality(QualityMode mode)
    {
        lock (_gate) _abr.SetMode(mode);
        _reconfigure = true;
    }

    public void ReportNetwork(NetworkSample sample)
    {
        bool changed;
        StreamTier before;
        lock (_gate)
        {
            before = _abr.Tier;
            changed = _abr.Update(sample);
        }
        if (changed) _reconfigure = true;
        if (changed) _log.LogInformation("Adaptive quality: {Tier} {Kbps} kbps (rtt {Rtt:0} ms, loss {Loss:P1})", _abr.Tier.Name, _abr.Kbps, sample.RttMs, sample.LossFraction);
    }

    private void Run()
    {
        IScreenCapturer? capturer = null;
        IVideoEncoder? encoder = null;
        var converter = new FrameConverter();
        byte[] yuv = [];
        int width = 0, height = 0, fps = 15;
        bool available = true;
        bool haveFrame = false;
        long lastSent = 0, lastStats = Stopwatch.GetTimestamp();
        int captured = 0, encodedCount = 0;
        long bytesSent = 0;
        double encodeMsTotal = 0;
        var clock = Stopwatch.StartNew();
        var ct = _cts.Token;
        DisplayPower.KeepOn(); // wake a sleeping display and keep it on while streaming

        try
        {
            while (!ct.IsCancellationRequested)
            {
                long frameStart = Stopwatch.GetTimestamp();
                try
                {
                    if (_reconfigure || capturer is null)
                    {
                        _reconfigure = false;
                        string id;
                        StreamTier tier;
                        int kbps;
                        lock (_gate) { id = _monitorId; tier = _abr.Tier; kbps = _abr.Kbps; }
                        var monitor = MonitorLookup.Resolve(_monitors.GetMonitors(), id);
                        if (capturer is null || capturer.Monitor.Id != monitor.Id || capturer.Monitor.Width != monitor.Width || capturer.Monitor.Height != monitor.Height)
                        {
                            capturer?.Dispose();
                            capturer = ScreenCapturerFactory.Create(monitor);
                            haveFrame = false;
                            _log.LogInformation("Capturing {Monitor} {W}x{H} with {Method}", monitor.Id, monitor.Width, monitor.Height, capturer.Method);
                        }
                        var (w, h) = StreamTiers.Fit(capturer.Frame.Width, capturer.Frame.Height, tier);
                        fps = tier.Fps;
                        if (encoder is null || w != width || h != height || !encoder.TrySetBitrate(kbps))
                        {
                            encoder?.Dispose();
                            encoder = EncoderFactory.Create(_codec, new EncoderSettings(w, h, fps, kbps), _preferHardware && !_hardwareFailed,
                                msg => _log.LogWarning("{Message}", msg));
                            width = w; height = h;
                            yuv = new byte[FrameConverter.BufferSize(w, h)];
                            _keyFrameRequested = true;
                        }
                        var info = new StreamInfo(monitor.Id, width, height, fps, kbps, _codec.ToString(), encoder.Implementation, capturer.Method, tier.Name, _abr.Mode.ToString());
                        lock (_gate) _info = info;
                        InfoChanged?.Invoke(info);
                    }

                    int interval = 1000 / Math.Max(1, fps);
                    var status = capturer.Capture(interval);
                    switch (status)
                    {
                        case CaptureStatus.AccessLost:
                            _log.LogInformation("Capture access lost (mode change or desktop switch); recreating.");
                            capturer.Dispose();
                            capturer = null;
                            Thread.Sleep(100);
                            continue;
                        case CaptureStatus.Unavailable:
                            if (available) { available = false; AvailabilityChanged?.Invoke(false, "The PC is locked or showing a secure screen (UAC). Remote input is paused."); }
                            capturer.Dispose();
                            capturer = null;
                            Thread.Sleep(1000);
                            continue;
                    }
                    if (!available) { available = true; AvailabilityChanged?.Invoke(true, "Desktop available again."); _keyFrameRequested = true; }

                    bool newImage = status == CaptureStatus.NewFrame;
                    if (newImage)
                    {
                        captured++;
                        converter.Convert(capturer.Frame.Bgra, capturer.Frame.Width, capturer.Frame.Height, yuv, width, height, encoder!.InputLayout);
                        haveFrame = true;
                    }
                    long now = Stopwatch.GetTimestamp();
                    bool keepAlive = haveFrame && Stopwatch.GetElapsedTime(lastSent, now).TotalMilliseconds > 1000;
                    bool wantKey = _keyFrameRequested;
                    if (haveFrame && (newImage || keepAlive || wantKey))
                    {
                        _keyFrameRequested = false;
                        var t0 = Stopwatch.GetTimestamp();
                        IReadOnlyList<EncodedFrame> frames;
                        try
                        {
                            frames = encoder!.Encode(yuv, clock.Elapsed.Ticks, wantKey);
                        }
                        catch (Exception ex) when (encoder!.IsHardware)
                        {
                            _log.LogWarning(ex, "Hardware encoder failed; switching to software.");
                            _hardwareFailed = true;
                            _reconfigure = true;
                            encoder.Dispose();
                            encoder = null;
                            continue;
                        }
                        encodeMsTotal += Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                        var info = Info!;
                        foreach (var f in frames)
                        {
                            encodedCount++;
                            bytesSent += f.Data.Length;
                            if (f.IsKeyFrame) Stats.KeyFrames++;
                            _sink(f, info);
                        }
                        lastSent = now;
                    }

                    if (Stopwatch.GetElapsedTime(lastStats).TotalSeconds >= 2)
                    {
                        double secs = Stopwatch.GetElapsedTime(lastStats).TotalSeconds;
                        Stats.CaptureFps = captured / secs;
                        Stats.EncodedFps = encodedCount / secs;
                        Stats.AvgEncodeMs = encodedCount == 0 ? 0 : encodeMsTotal / encodedCount;
                        Stats.SentKbps = bytesSent * 8 / 1000.0 / secs;
                        Stats.State = available ? "streaming" : "desktop-unavailable";
                        captured = encodedCount = 0;
                        bytesSent = 0;
                        encodeMsTotal = 0;
                        lastStats = Stopwatch.GetTimestamp();
                    }

                    // Pace to the target frame rate. Duplication already waited for a change,
                    // so this only sleeps when frames come faster than the target.
                    int spent = (int)Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds;
                    if (spent < interval && newImage) Thread.Sleep(interval - spent);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    _log.LogWarning(ex, "Streaming loop error; recovering.");
                    capturer?.Dispose();
                    capturer = null;
                    encoder?.Dispose();
                    encoder = null;
                    _reconfigure = true;
                    Thread.Sleep(500);
                }
            }
        }
        finally
        {
            capturer?.Dispose();
            encoder?.Dispose();
            DisplayPower.Release();
            Stats.State = "stopped";
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (_thread.IsAlive) _thread.Join(2000);
        _cts.Dispose();
    }
}
