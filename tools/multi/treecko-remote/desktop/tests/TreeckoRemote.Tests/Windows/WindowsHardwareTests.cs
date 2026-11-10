using TreeckoRemote.Core.Display;
using TreeckoRemote.Core.Streaming;
using TreeckoRemote.Windows.Capture;
using TreeckoRemote.Windows.Display;
using TreeckoRemote.Windows.Native;
using TreeckoRemote.Windows.Video;

namespace TreeckoRemote.Tests.Windows;

/// <summary>
/// These run against the real Windows desktop and GPU of the machine running the tests.
/// They skip (not fail) when there is no interactive desktop, e.g. a service account or CI agent.
/// </summary>
[Trait("Category", "WindowsDesktop")]
public sealed class WindowsHardwareTests
{
    private static bool HasDesktop => DesktopState.IsInteractiveDesktopAvailable();

    [Fact]
    public void Enumerates_monitors_with_physical_bounds()
    {
        Assert.SkipUnless(HasDesktop, "No interactive desktop.");
        var service = new MonitorService();
        var monitors = service.GetMonitors();
        Assert.NotEmpty(monitors);
        Assert.Single(monitors, m => m.IsPrimary);
        Assert.All(monitors, m =>
        {
            Assert.StartsWith(@"\\.\DISPLAY", m.Id);
            Assert.True(m.Width > 0 && m.Height > 0);
            Assert.InRange(m.Scale, 0.5, 5);
        });
        var vs = service.GetVirtualScreen();
        Assert.All(monitors, m => Assert.True(m.Left >= vs.Left && m.Right <= vs.Left + vs.Width));
        Assert.Equal(2, DpiAwareness.CurrentAwareness());
    }

    [Fact]
    public void Desktop_duplication_or_gdi_captures_a_real_frame()
    {
        Assert.SkipUnless(HasDesktop, "No interactive desktop.");
        var monitor = new MonitorService().GetMonitors().First(m => m.IsPrimary);
        using var cap = ScreenCapturerFactory.Create(monitor);
        CaptureStatus status = CaptureStatus.NoChange;
        // As the streamer does: an idle PC's display may be asleep, and then duplication has no frames.
        DisplayPower.KeepOn();
        try { for (int i = 0; i < 30 && status != CaptureStatus.NewFrame; i++) status = cap.Capture(100); }
        finally { DisplayPower.Release(); }
        Assert.Equal(CaptureStatus.NewFrame, status);
        Assert.Equal(monitor.Width, cap.Frame.Width);
        Assert.Equal(monitor.Height, cap.Frame.Height);
        // A real desktop is not one flat colour.
        var bgra = cap.Frame.Bgra;
        var distinct = new HashSet<uint>();
        for (int i = 0; i < bgra.Length && distinct.Count < 50; i += 4 * 997) distinct.Add(BitConverter.ToUInt32(bgra, i) & 0xFFFFFF);
        Assert.True(distinct.Count > 5, $"Captured image looks blank ({cap.Method}).");
        TestContext.Current.TestOutputHelper?.WriteLine($"Capture method: {cap.Method}");
    }

    [Fact]
    public void Gdi_fallback_captures_a_frame()
    {
        Assert.SkipUnless(HasDesktop, "No interactive desktop.");
        var monitor = new MonitorService().GetMonitors().First(m => m.IsPrimary);
        using var cap = new GdiCapturer(monitor);
        Assert.Equal(CaptureStatus.NewFrame, cap.Capture(0));
    }

    [Fact]
    public void Capturer_resources_are_released_and_can_be_recreated()
    {
        Assert.SkipUnless(HasDesktop, "No interactive desktop.");
        var monitor = new MonitorService().GetMonitors().First(m => m.IsPrimary);
        // Desktop Duplication allows one duplication per output per process at a time;
        // recreating repeatedly only works if Dispose really releases it.
        for (int i = 0; i < 5; i++)
        {
            using var cap = ScreenCapturerFactory.Create(monitor);
            cap.Capture(50);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void H264_encoder_produces_an_idr_with_parameter_sets(bool hardware)
    {
        var s = new EncoderSettings(1280, 720, 30, 1500);
        MediaFoundationH264Encoder enc;
        try { enc = new MediaFoundationH264Encoder(s, hardware); }
        catch (EncoderException ex) when (hardware)
        {
            Assert.Skip("No hardware H.264 encoder: " + ex.Message);
            return;
        }
        using (enc)
        {
            TestContext.Current.TestOutputHelper?.WriteLine(enc.Implementation);
            var frame = new byte[FrameConverter.BufferSize(s.Width, s.Height)];
            new Random(1).NextBytes(frame);
            var outputs = new List<EncodedFrame>();
            for (int i = 0; i < 10; i++) outputs.AddRange(enc.Encode(frame, i * 333_333L, forceKeyFrame: i == 0));
            Assert.NotEmpty(outputs);
            var first = outputs[0];
            Assert.True(first.IsKeyFrame, "First output should be an IDR frame.");
            var types = H264Bitstream.SplitNals(first.Data).Select(n => H264Bitstream.NalType(first.Data[n.Offset])).ToList();
            Assert.Contains(H264Bitstream.NalSps, types);
            Assert.Contains(H264Bitstream.NalPps, types);
            Assert.Contains(H264Bitstream.NalIdr, types);
        }
    }

    [Fact]
    public void H264_forced_keyframe_carries_parameter_sets()
    {
        var s = new EncoderSettings(640, 360, 30, 800);
        using var enc = new MediaFoundationH264Encoder(s, hardware: false);
        var frame = new byte[FrameConverter.BufferSize(s.Width, s.Height)];
        var all = new List<EncodedFrame>();
        for (int i = 0; i < 30; i++) all.AddRange(enc.Encode(frame, i * 333_333L, forceKeyFrame: i == 0 || i == 20));
        var keys = all.Where(f => f.IsKeyFrame).ToList();
        Assert.True(keys.Count >= 2, $"Expected at least two IDR frames, got {keys.Count}.");
        foreach (var k in keys)
        {
            var types = H264Bitstream.SplitNals(k.Data).Select(n => H264Bitstream.NalType(k.Data[n.Offset])).ToList();
            Assert.Contains(H264Bitstream.NalSps, types);
        }
    }

    [Fact]
    public void Vp8_software_encoder_produces_a_keyframe()
    {
        var s = new EncoderSettings(640, 360, 15, 600);
        using var enc = new Vp8Encoder(s);
        var frame = new byte[FrameConverter.BufferSize(s.Width, s.Height)];
        var output = enc.Encode(frame, 0, forceKeyFrame: true);
        Assert.Single(output);
        Assert.True(output[0].IsKeyFrame);
    }

    [Fact]
    public void Capture_convert_encode_pipeline_runs_at_720p()
    {
        Assert.SkipUnless(HasDesktop, "No interactive desktop.");
        var monitor = new MonitorService().GetMonitors().First(m => m.IsPrimary);
        var (w, h) = StreamTiers.Fit(monitor.Width, monitor.Height, StreamTiers.Medium);
        using var cap = ScreenCapturerFactory.Create(monitor);
        using var enc = EncoderFactory.Create(VideoCodec.H264, new EncoderSettings(w, h, 24, 1500), preferHardware: true);
        var conv = new FrameConverter();
        var yuv = new byte[FrameConverter.BufferSize(w, h)];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int encoded = 0, frames = 0;
        for (int i = 0; i < 30; i++)
        {
            cap.Capture(i == 0 ? 500 : 0);
            conv.Convert(cap.Frame.Bgra, cap.Frame.Width, cap.Frame.Height, yuv, w, h, enc.InputLayout);
            encoded += enc.Encode(yuv, i * 416_666L, i == 0).Count;
            frames++;
        }
        sw.Stop();
        double msPerFrame = sw.Elapsed.TotalMilliseconds / frames;
        TestContext.Current.TestOutputHelper?.WriteLine($"{cap.Method}, {enc.Implementation}, {w}x{h}: {msPerFrame:0.0} ms/frame");
        Assert.True(encoded > 0);
        Assert.True(msPerFrame < 200, $"Pipeline too slow: {msPerFrame:0} ms/frame");
    }
}
