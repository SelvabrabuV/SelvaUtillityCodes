using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using TreeckoRemote.Agent.Streaming;
using TreeckoRemote.Windows.Video;

namespace TreeckoRemote.Tests.Agent;

/// <summary>
/// Real WebRTC between the agent's peer and an independent SIPSorcery peer acting as the
/// browser, over loopback UDP: offer/answer, ICE, DTLS-SRTP, SCTP data channel, and RTP video
/// with real encoder output. This is the same negotiation a phone performs, minus the network.
/// </summary>
[Trait("Category", "Network")]
public sealed class WebRtcLoopbackTests
{
    [Theory]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.VP8)]
    public async Task Agent_and_client_negotiate_and_exchange_video_and_input(VideoCodec codec)
    {
        using var agent = new WebRtcPeer([], offerH264: codec == VideoCodec.H264, offerVp8: true, preferH264: codec == VideoCodec.H264, "all", NullLogger.Instance);
        using var client = new RTCPeerConnection(null);
        client.addTrack(new MediaStreamTrack(
            codec == VideoCodec.H264
                ? [new VideoFormat(VideoCodecsEnum.H264, 102, 90000, "packetization-mode=1;profile-level-id=42e01f"), new VideoFormat(VideoCodecsEnum.VP8, 96)]
                : [new VideoFormat(VideoCodecsEnum.VP8, 96)],
            MediaStreamStatusEnum.RecvOnly));

        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var channel = new TaskCompletionSource<RTCDataChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var negotiated = new TaskCompletionSource<VideoCodec>(TaskCreationOptions.RunContinuationsAsynchronously);
        int framesReceived = 0;
        int keyFramesRequested = 0;

        agent.StateChanged += s => { if (s == "connected") connected.TrySetResult(); };
        agent.InputMessage += m => input.TrySetResult(m);
        agent.CodecNegotiated += c => negotiated.TrySetResult(c);
        agent.KeyFrameRequested += () => Interlocked.Increment(ref keyFramesRequested);
        agent.LocalCandidate += c => client.addIceCandidate(c);
        client.onicecandidate += c => { if (c is not null) agent.AddRemoteCandidate("candidate:" + c.ToString(), c.sdpMid, c.sdpMLineIndex); };
        client.ondatachannel += dc =>
        {
            if (dc.IsOpened) channel.TrySetResult(dc);
            else dc.onopen += () => channel.TrySetResult(dc);
        };
        client.OnVideoFrameReceived += (_, _, frame, _) => { if (frame.Length > 0) Interlocked.Increment(ref framesReceived); };

        var offer = await agent.CreateOfferAsync();
        Assert.Equal(SetDescriptionResultEnum.OK, client.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer }));
        var answer = client.createAnswer(null);
        await client.setLocalDescription(answer);
        Assert.True(agent.SetAnswer(answer.sdp));

        Assert.Equal(codec, await negotiated.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(20));

        // Input: client → agent over the data channel.
        var dcClient = await channel.Task.WaitAsync(TimeSpan.FromSeconds(20));
        dcClient.send("{\"t\":\"mm\",\"x\":0.25,\"y\":0.75}");
        Assert.Equal("{\"t\":\"mm\",\"x\":0.25,\"y\":0.75}", await input.Task.WaitAsync(TimeSpan.FromSeconds(10)));

        // Video: real encoder output → RTP → reassembled frames at the client.
        var settings = new EncoderSettings(320, 180, 30, 400);
        using var encoder = EncoderFactory.Create(codec, settings, preferHardware: false);
        var yuv = new byte[FrameConverter.BufferSize(320, 180)];
        var rnd = new Random(7);
        for (int i = 0; i < 45; i++)
        {
            rnd.NextBytes(yuv.AsSpan(0, 320 * 40));
            foreach (var f in encoder.Encode(yuv, i * 333_333L, forceKeyFrame: i == 0)) agent.SendVideo(f);
            await Task.Delay(33);
        }
        for (int i = 0; i < 50 && Volatile.Read(ref framesReceived) < 10; i++) await Task.Delay(100);
        Assert.True(framesReceived >= 10, $"Client reassembled only {framesReceived} frames.");
    }
}
