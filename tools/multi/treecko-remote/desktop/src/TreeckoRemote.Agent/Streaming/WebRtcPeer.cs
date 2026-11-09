using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using TreeckoRemote.Windows.Video;

namespace TreeckoRemote.Agent.Streaming;

public sealed record IceServerConfig(string Url, string? Username, string? Credential);

/// <summary>
/// One WebRTC peer connection to the phone (SIPSorcery). The agent is the offerer:
/// a send-only video track (H.264 and/or VP8) plus an ordered, reliable "input" data channel.
/// Signaling (offer/answer/candidates) travels over the authenticated WebSocket, so the DTLS
/// fingerprints are bound to the paired device's session.
/// </summary>
public sealed class WebRtcPeer : IDisposable
{
    private readonly RTCPeerConnection _pc;
    private readonly ILogger _log;
    private RTCDataChannel? _input;
    private VideoCodec? _negotiated;
    private uint _lastRtpTimestamp;
    private long _lastFrameTicks;

    public WebRtcPeer(IReadOnlyList<IceServerConfig> iceServers, bool offerH264, bool offerVp8, bool preferH264, string interfaces, ILogger log)
    {
        _log = log;
        var config = new RTCConfiguration
        {
            iceServers = iceServers.Select(s => new RTCIceServer { urls = s.Url, username = s.Username, credential = s.Credential }).ToList(),
            X_UseRtpFeedbackProfile = true,
        };
        if (interfaces == "tailscale" && TailscaleAddress() is { } ts) config.X_BindAddress = ts;
        _pc = new RTCPeerConnection(config);

        var formats = new List<VideoFormat>();
        var h264 = new VideoFormat(VideoCodecsEnum.H264, 102, 90000, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f");
        var vp8 = new VideoFormat(VideoCodecsEnum.VP8, 96);
        if (offerH264 && preferH264) formats.Add(h264);
        if (offerVp8) formats.Add(vp8);
        if (offerH264 && !preferH264) formats.Add(h264);
        if (formats.Count == 0) throw new InvalidOperationException("No video codec is available on this PC.");
        _pc.addTrack(new MediaStreamTrack(formats, MediaStreamStatusEnum.SendOnly));

        _pc.OnVideoFormatsNegotiated += negotiated =>
        {
            var first = negotiated.FirstOrDefault();
            _negotiated = first.Codec == VideoCodecsEnum.VP8 ? VideoCodec.VP8 : VideoCodec.H264;
            _log.LogInformation("WebRTC video codec negotiated: {Codec}", _negotiated);
            CodecNegotiated?.Invoke(_negotiated.Value);
        };
        _pc.onicecandidate += c =>
        {
            if (c is null) return;
            if (RTCIceCandidateInit.TryParse(c.toJSON(), out var init)) LocalCandidate?.Invoke(init);
        };
        _pc.onconnectionstatechange += s =>
        {
            _log.LogInformation("WebRTC connection state: {State}", s);
            StateChanged?.Invoke(s.ToString());
        };
        _pc.oniceconnectionstatechange += s => IceStateChanged?.Invoke(s.ToString());
        _pc.OnReceiveReport += (_, media, report) =>
        {
            if (media != SDPMediaTypesEnum.video) return;
            if (report.Feedback is not null) KeyFrameRequested?.Invoke(); // PLI / FIR from the browser
            if (report.ReceiverReport?.ReceptionReports is { Count: > 0 } rr)
            {
                var r = rr[0];
                ReceiverReport?.Invoke(r.FractionLost / 256.0, r.Jitter / 90.0);
            }
        };
    }

    public event Action<RTCIceCandidateInit>? LocalCandidate;
    public event Action<string>? StateChanged;
    public event Action<string>? IceStateChanged;
    public event Action<string>? InputMessage;
    public event Action? KeyFrameRequested;
    public event Action<VideoCodec>? CodecNegotiated;
    /// <summary>Loss fraction (0..1) and jitter (ms) from RTCP receiver reports.</summary>
    public event Action<double, double>? ReceiverReport;
    public event Action? InputChannelOpen;

    public VideoCodec? NegotiatedCodec => _negotiated;
    public bool IsConnected => _pc.connectionState == RTCPeerConnectionState.connected;
    public string ConnectionState => _pc.connectionState.ToString();

    public async Task<string> CreateOfferAsync()
    {
        _input = await _pc.createDataChannel("input", new RTCDataChannelInit { ordered = true });
        _input.onopen += () => InputChannelOpen?.Invoke();
        _input.onmessage += (_, _, data) =>
        {
            if (data is null || data.Length > 8192) return;
            InputMessage?.Invoke(Encoding.UTF8.GetString(data));
        };
        var offer = _pc.createOffer(null);
        await _pc.setLocalDescription(offer);
        return offer.sdp;
    }

    public bool SetAnswer(string sdp)
    {
        var result = _pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = sdp });
        if (result != SetDescriptionResultEnum.OK) _log.LogWarning("Remote description rejected: {Result}", result);
        return result == SetDescriptionResultEnum.OK;
    }

    public void AddRemoteCandidate(string candidate, string? sdpMid, ushort? sdpMLineIndex)
    {
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Length > 1024) return;
        try
        {
            _pc.addIceCandidate(new RTCIceCandidateInit { candidate = candidate, sdpMid = sdpMid ?? "0", sdpMLineIndex = sdpMLineIndex ?? 0 });
        }
        catch (Exception ex)
        {
            // mDNS (.local) candidates from browsers often cannot be resolved; peer-reflexive
            // candidates discovered during connectivity checks still let ICE succeed.
            _log.LogDebug("Ignoring remote candidate: {Message}", ex.Message);
        }
    }

    /// <summary>Sends one encoded access unit. Safe to call before connect (frames are dropped).</summary>
    public void SendVideo(EncodedFrame frame)
    {
        if (!IsConnected) return;
        // RTP timestamps are 90 kHz; derive the duration from the real time between frames.
        long ticks = frame.Timestamp100ns;
        uint duration = _lastFrameTicks == 0 ? 3000 : (uint)Math.Clamp((ticks - _lastFrameTicks) * 9 / 1000, 1, 90000);
        _lastFrameTicks = ticks;
        _lastRtpTimestamp += duration;
        _pc.SendVideo(duration, frame.Data);
    }

    public void SendControl(string json)
    {
        if (_input is { readyState: RTCDataChannelState.open }) _input.send(json);
    }

    /// <summary>The first IPv4 address in the Tailscale CGNAT range (100.64.0.0/10), if any.</summary>
    public static IPAddress? TailscaleAddress()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            foreach (var ua in nic.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var b = ua.Address.GetAddressBytes();
                if (b[0] == 100 && (b[1] & 0xC0) == 64) return ua.Address;
            }
        }
        return null;
    }

    public void Dispose()
    {
        try { _input?.close(); } catch { }
        try { _pc.Close("session ended"); } catch { }
        _pc.Dispose();
    }
}
