using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.Encoders;

namespace TreeckoRemote.Windows.Video;

public sealed record EncodedFrame(byte[] Data, bool IsKeyFrame, long Timestamp100ns);

public enum VideoCodec { H264, VP8 }

public interface IVideoEncoder : IDisposable
{
    VideoCodec Codec { get; }
    /// <summary>Human-readable implementation, e.g. "Intel® Quick Sync Video H.264 Encoder MFT (hardware)".</summary>
    string Implementation { get; }
    bool IsHardware { get; }
    int Width { get; }
    int Height { get; }
    YuvLayout InputLayout { get; }
    /// <summary>Encodes one frame. May return zero frames (encoder still buffering) or more than one.</summary>
    IReadOnlyList<EncodedFrame> Encode(byte[] yuv, long timestamp100ns, bool forceKeyFrame);
    /// <summary>Changes target bitrate if the encoder supports it on the fly. Returns false when a restart is needed.</summary>
    bool TrySetBitrate(int kbps);
}

public sealed record EncoderSettings(int Width, int Height, int Fps, int Kbps);

public sealed class EncoderException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>VP8 via libvpx (bundled with SIPSorceryMedia.Encoders). Software only; the universal fallback.</summary>
public sealed class Vp8Encoder : IVideoEncoder
{
    private readonly VpxVideoEncoder _vpx = new();

    public Vp8Encoder(EncoderSettings s)
    {
        Width = s.Width;
        Height = s.Height;
        _vpx.TargetKbps = (uint)s.Kbps;
    }

    public VideoCodec Codec => VideoCodec.VP8;
    public string Implementation => "libvpx VP8 (software)";
    public bool IsHardware => false;
    public int Width { get; }
    public int Height { get; }
    public YuvLayout InputLayout => YuvLayout.I420;

    public IReadOnlyList<EncodedFrame> Encode(byte[] yuv, long timestamp100ns, bool forceKeyFrame)
    {
        if (forceKeyFrame) _vpx.ForceKeyFrame();
        var data = _vpx.EncodeVideo(Width, Height, yuv, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8);
        if (data is null || data.Length == 0) return [];
        // VP8 frame tag: bit 0 of the first byte is 0 for a key frame.
        return [new EncodedFrame(data, (data[0] & 1) == 0, timestamp100ns)];
    }

    public bool TrySetBitrate(int kbps)
    {
        _vpx.TargetKbps = (uint)kbps;
        return true;
    }

    public void Dispose() => _vpx.Dispose();
}

public static class EncoderFactory
{
    /// <summary>
    /// Creates an encoder for the negotiated codec. H.264 tries hardware Media Foundation
    /// encoders first, then the Microsoft software encoder. VP8 is always software.
    /// </summary>
    public static IVideoEncoder Create(VideoCodec codec, EncoderSettings s, bool preferHardware, Action<string>? log = null)
    {
        if (codec == VideoCodec.VP8) return new Vp8Encoder(s);
        Exception? last = null;
        if (preferHardware)
        {
            try { return new MediaFoundationH264Encoder(s, hardware: true); }
            catch (Exception ex) { last = ex; log?.Invoke("Hardware H.264 encoder unavailable: " + ex.Message); }
        }
        try { return new MediaFoundationH264Encoder(s, hardware: false); }
        catch (Exception ex) { throw new EncoderException("No H.264 encoder could be created: " + ex.Message, last ?? ex); }
    }

    /// <summary>Probe at startup: which codecs can this PC encode? Used to order the WebRTC offer.</summary>
    public static (bool H264, string? H264Implementation, bool Vp8) Probe(Action<string>? log = null)
    {
        bool vp8 = false, h264 = false;
        string? impl = null;
        var s = new EncoderSettings(640, 360, 15, 500);
        var frame = new byte[FrameConverter.BufferSize(s.Width, s.Height)];
        try
        {
            using var e = Create(VideoCodec.H264, s, preferHardware: true, log);
            for (int i = 0; i < 4 && !h264; i++) h264 = e.Encode(frame, i * 666_666, i == 0).Count > 0;
            impl = e.Implementation;
            if (!h264) log?.Invoke("H.264 encoder produced no output in the probe.");
        }
        catch (Exception ex) { log?.Invoke("H.264 probe failed: " + ex.Message); }
        try
        {
            using var v = new Vp8Encoder(s);
            vp8 = v.Encode(frame, 0, true).Count > 0;
        }
        catch (Exception ex) { log?.Invoke("VP8 probe failed: " + ex.Message); }
        return (h264, impl, vp8);
    }
}
