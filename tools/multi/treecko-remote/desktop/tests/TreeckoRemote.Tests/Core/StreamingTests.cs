using Microsoft.Extensions.Time.Testing;
using TreeckoRemote.Core.Streaming;
using TreeckoRemote.Windows.Video;

namespace TreeckoRemote.Tests.Core;

public sealed class StreamingTests
{
    [Theory]
    [InlineData(1920, 1080, "720p", 1280, 720)]
    [InlineData(2560, 1440, "720p", 1280, 720)]
    [InlineData(2560, 1440, "1080p", 1920, 1080)]
    [InlineData(1920, 1080, "480p", 848, 480)]
    [InlineData(1280, 1024, "720p", 896, 720)]
    [InlineData(1080, 1920, "720p", 720, 1280)]
    [InlineData(1366, 768, "1080p", 1360, 768)]
    public void Fit_keeps_aspect_ratio_even_sizes_and_never_upscales(int sw, int sh, string tierName, int ew, int eh)
    {
        var tier = StreamTiers.All.Single(t => t.Name == tierName);
        var (w, h) = StreamTiers.Fit(sw, sh, tier);
        Assert.Equal((ew, eh), (w, h));
        Assert.Equal(0, w % 16);
        Assert.Equal(0, h % 2);
    }

    [Fact]
    public void Adaptive_quality_backs_off_fast_on_loss_and_recovers_slowly()
    {
        var time = new FakeTimeProvider();
        var abr = new AdaptiveBitrateController(QualityMode.Auto, time);
        Assert.Equal(StreamTiers.Medium, abr.Tier);
        int start = abr.Kbps;

        time.Advance(TimeSpan.FromSeconds(2));
        Assert.True(abr.Update(new NetworkSample(80, 0.12, 1000, 20)));
        Assert.True(abr.Kbps < start);

        // Keep losing packets: eventually drops to the 480p tier.
        for (int i = 0; i < 10; i++) { time.Advance(TimeSpan.FromSeconds(2)); abr.Update(new NetworkSample(900, 0.2, 300, 8)); }
        Assert.Equal(StreamTiers.Low, abr.Tier);
        int low = abr.Kbps;

        // Good network: no change before the stability period.
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.False(abr.Update(new NetworkSample(40, 0, 600, 12)));
        // Then it climbs back step by step.
        for (int i = 0; i < 60; i++) { time.Advance(TimeSpan.FromSeconds(3)); abr.Update(new NetworkSample(40, 0, 600, 12)); }
        Assert.True(abr.Kbps > low);
        Assert.NotEqual(StreamTiers.Low, abr.Tier);
    }

    [Fact]
    public void Fixed_quality_modes_stay_in_their_tier()
    {
        var time = new FakeTimeProvider();
        var abr = new AdaptiveBitrateController(QualityMode.High, time);
        for (int i = 0; i < 20; i++) { time.Advance(TimeSpan.FromSeconds(2)); abr.Update(new NetworkSample(1500, 0.3, 100, 5)); }
        Assert.Equal(StreamTiers.High, abr.Tier);
        Assert.Equal(StreamTiers.High.MinKbps, abr.Kbps);
    }

    [Fact]
    public void Available_bandwidth_caps_the_bitrate()
    {
        var time = new FakeTimeProvider();
        var abr = new AdaptiveBitrateController(QualityMode.Balanced, time);
        time.Advance(TimeSpan.FromSeconds(2));
        abr.Update(new NetworkSample(50, 0, 700, 24, AvailableKbps: 900));
        Assert.True(abr.Kbps <= 900);
    }

    [Fact]
    public void Low_bandwidth_estimate_is_ignored_while_the_stream_is_app_limited()
    {
        // Static screen: we only send ~150 kbps, so a 300 kbps estimate says nothing about the link.
        var time = new FakeTimeProvider();
        var abr = new AdaptiveBitrateController(QualityMode.Auto, time);
        for (int i = 0; i < 10; i++) { time.Advance(TimeSpan.FromSeconds(2)); abr.Update(new NetworkSample(5, 0, 150, 1, AvailableKbps: 300)); }
        Assert.Equal(StreamTiers.Medium, abr.Tier);
        Assert.True(abr.Kbps >= StreamTiers.Medium.StartKbps);
    }

    [Fact]
    public void Parameter_sets_are_inserted_before_an_idr_that_lacks_them()
    {
        byte[] sps = [0, 0, 0, 1, 0x67, 0x42, 0xE0, 0x1F];
        byte[] pps = [0, 0, 0, 1, 0x68, 0xCE, 0x3C, 0x80];
        byte[] idr = [0, 0, 0, 1, 0x65, 0x88, 0x84];
        byte[] p = [0, 0, 1, 0x41, 0x9A];
        var cache = new ParameterSetCache();
        var first = cache.Process([.. sps, .. pps, .. idr], out bool k1);
        Assert.True(k1);
        Assert.Equal(sps.Length + pps.Length + idr.Length, first.Length);
        var delta = cache.Process(p, out bool k2);
        Assert.False(k2);
        Assert.Equal(p, delta);
        var bare = cache.Process(idr, out bool k3);
        Assert.True(k3);
        var types = H264Bitstream.SplitNals(bare).Select(n => H264Bitstream.NalType(bare[n.Offset])).ToList();
        Assert.Equal([H264Bitstream.NalSps, H264Bitstream.NalPps, H264Bitstream.NalIdr], types);
    }

    [Fact]
    public void Frame_converter_produces_correct_yuv_for_solid_colours()
    {
        var conv = new FrameConverter();
        int w = 64, h = 36;
        var white = Enumerable.Repeat((byte)255, w * h * 4).ToArray();
        var yuv = new byte[FrameConverter.BufferSize(32, 18)];
        conv.Convert(white, w, h, yuv, 32, 18, YuvLayout.Nv12);
        Assert.All(yuv.Take(32 * 18), y => Assert.InRange(y, 234, 236));      // Y≈235
        Assert.All(yuv.Skip(32 * 18), c => Assert.InRange(c, 127, 129));      // U,V≈128

        var red = new byte[w * h * 4];
        for (int i = 0; i < red.Length; i += 4) { red[i + 2] = 255; red[i + 3] = 255; }
        conv.Convert(red, w, h, yuv, 32, 18, YuvLayout.I420);
        Assert.InRange(yuv[0], 80, 83);                                         // Y≈82
        Assert.InRange(yuv[32 * 18], 88, 92);                                   // U≈90
        Assert.InRange(yuv[32 * 18 + 16 * 9], 238, 242);                        // V≈240
    }
}
