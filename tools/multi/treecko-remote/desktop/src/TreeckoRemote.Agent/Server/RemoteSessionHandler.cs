using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using TreeckoRemote.Agent.Services;
using TreeckoRemote.Agent.Streaming;
using TreeckoRemote.Core.Ai;
using TreeckoRemote.Core.Contracts;
using TreeckoRemote.Core.Display;
using TreeckoRemote.Core.Input;
using TreeckoRemote.Core.Security;
using TreeckoRemote.Core.Sessions;
using TreeckoRemote.Core.Streaming;
using TreeckoRemote.Windows.Video;

namespace TreeckoRemote.Agent.Server;

/// <summary>
/// One phone connection on /ws. The first message must be {"type":"hello","token":...}
/// with a valid session token; everything after that is scoped to the resulting session.
///
/// Responsibilities: session lifecycle and heartbeats, WebRTC signaling, the WebSocket
/// video relay, input from either channel, monitor/quality changes, stats, and pushing
/// AI execution updates. On exit it always releases held input and stops capture.
/// </summary>
public sealed class RemoteSessionHandler
{
    public const int MaxMessageBytes = 64 * 1024;
    public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(10);

    private readonly AgentHost _host;
    private readonly ILogger _log;

    public RemoteSessionHandler(AgentHost host)
    {
        _host = host;
        _log = host.LoggerFactory.CreateLogger("Session");
    }

    public async Task HandleAsync(WebSocket ws, string? tailscaleUser, CancellationToken aborted)
    {
        await using var outbox = new WsOutbox(ws);
        ControlSession? session = null;
        Connection? conn = null;
        using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        string endReason = "Connection closed.";
        try
        {
            // ---- authenticate ----
            using var helloCts = CancellationTokenSource.CreateLinkedTokenSource(aborted);
            helloCts.CancelAfter(HelloTimeout);
            var hello = await ReceiveJsonAsync(ws, helloCts.Token);
            if (hello?["type"]?.GetValue<string>() != "hello")
            {
                await CloseAsync(ws, outbox, 4400, "First message must be hello.");
                return;
            }
            var token = _host.Auth.Validate(hello["token"]?.GetValue<string>());
            if (token is null)
            {
                _host.Audit.Write("session.rejected", detail: "invalid or expired token" + (tailscaleUser is null ? "" : $" (tailnet user {tailscaleUser})"));
                await CloseAsync(ws, outbox, 4401, "Not authorized. Sign in again.");
                return;
            }
            var begin = _host.Sessions.TryBegin(token.DeviceId, token.DeviceName, token.ExpiresAt, reason =>
            {
                endReason = reason;
                outbox.SendText(Json(new { type = "session-ended", reason }));
                _ = Task.Run(async () => { await outbox.FlushAsync(TimeSpan.FromMilliseconds(500)); loopCts.Cancel(); });
                return Task.CompletedTask;
            });
            if (begin.Session is null)
            {
                await CloseAsync(ws, outbox, begin.Status == SessionBeginStatus.Busy ? 4409 : 4403, begin.Message ?? "Session refused.");
                return;
            }
            session = begin.Session;
            if (tailscaleUser is not null) _host.Audit.Write("session.tailnet-user", session.DeviceId, session.Id, tailscaleUser);
            conn = new Connection(_host, session, outbox, _log);
            conn.SendWelcome();

            // ---- message loop ----
            using var reg = session.Ending.Register(() => loopCts.Cancel());
            while (!loopCts.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                var msg = await ReceiveJsonAsync(ws, loopCts.Token);
                if (msg is null) break;
                _host.Sessions.Touch(session);
                conn.Handle(msg);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { endReason = "Connection lost."; }
        catch (JsonException) { endReason = "Protocol error."; await CloseAsync(ws, outbox, 4400, "Malformed message."); }
        catch (Exception ex)
        {
            _log.LogError(ex, "Session handler failed");
            endReason = "Agent error.";
        }
        finally
        {
            conn?.Dispose();
            if (session is not null) _host.Sessions.End(session, endReason);
            if (ws.State == WebSocketState.Open)
            {
                await outbox.FlushAsync(TimeSpan.FromMilliseconds(500));
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
            }
            else if (ws.State == WebSocketState.CloseReceived)
            {
                // The phone closed first: answer its close frame so the handshake completes.
                try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
            }
        }
    }

    private static async Task CloseAsync(WebSocket ws, WsOutbox outbox, int code, string reason)
    {
        outbox.SendText(Json(new { type = "error", code, message = reason }));
        await outbox.FlushAsync(TimeSpan.FromMilliseconds(300));
        try { await ws.CloseAsync((WebSocketCloseStatus)code, reason, CancellationToken.None); } catch { }
    }

    /// <summary>Reads one text message, enforcing a size limit. Returns null on close.</summary>
    internal static async Task<JsonObject?> ReceiveJsonAsync(WebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(buffer, ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            if (r.MessageType != WebSocketMessageType.Text) throw new JsonException("Binary messages are not accepted.");
            ms.Write(buffer, 0, r.Count);
            if (ms.Length > MaxMessageBytes) throw new JsonException("Message too large.");
            if (r.EndOfMessage) break;
        }
        return JsonNode.Parse(ms.ToArray(), documentOptions: new JsonDocumentOptions { MaxDepth = 16 }) as JsonObject
            ?? throw new JsonException("Expected a JSON object.");
    }

    internal static string Json(object o) => JsonSerializer.Serialize(o, JsonDefaults.Options);

    /// <summary>State for one authenticated connection.</summary>
    private sealed class Connection : IDisposable
    {
        private readonly AgentHost _host;
        private readonly ControlSession _session;
        private readonly WsOutbox _out;
        private readonly ILogger _log;
        private readonly InputController _input;
        private readonly object _gate = new();
        private readonly System.Threading.Timer _statsTimer;
        private readonly Action<ExecutionSnapshot> _onExecution;
        private string _monitorId;
        private VideoStreamer? _streamer;
        private WebRtcPeer? _peer;
        private string _transport = "none";
        private NetworkSample _lastClient;
        private double _rtcpLoss;
        private readonly object _msgGate = new();
        private readonly System.Threading.Timer _netTimer;
        private long _netChangedAt;
        private (string Transport, string? MonitorId, string? Quality, string[]? Codecs)? _pendingStart;
        private bool _disposed;

        /// <summary>How long to wait for the PC's network to come back after a change before giving up on a held stream start.</summary>
        private static readonly TimeSpan NetworkWait = TimeSpan.FromSeconds(45);

        public Connection(AgentHost host, ControlSession session, WsOutbox outbox, ILogger log)
        {
            _host = host;
            _session = session;
            _out = outbox;
            _log = log;
            _monitorId = MonitorLookup.Resolve(host.Monitors.GetMonitors(), null).Id;
            _input = new InputController(host.Injector, () => MonitorLookup.Resolve(_host.Monitors.GetMonitors(), _monitorId));
            _out.KeyFrameNeeded += () => _streamer?.RequestKeyFrame();
            _onExecution = snap => _out.SendText(Json(new { type = "execution", execution = snap }));
            _host.Executions.Updated += _onExecution;
            _host.SetAiMonitor?.Invoke(_monitorId);
            _host.ActiveStreamStats = StatsObject;
            _statsTimer = new System.Threading.Timer(_ => _out.SendText(Json(new { type = "server-stats", stats = StatsObject() })), null, 2000, 2000);
            _netTimer = new System.Threading.Timer(_ => CheckNetwork(), null, Timeout.Infinite, Timeout.Infinite);
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        }

        // ---- network changes (Wi-Fi band switch, reconnect, DHCP renew)

        private void OnNetworkAddressChanged(object? sender, EventArgs e)
        {
            Interlocked.Exchange(ref _netChangedAt, _host.Time.GetTimestamp());
            // Addresses settle a moment after the event; check once they have.
            try { _netTimer.Change(2500, Timeout.Infinite); } catch (ObjectDisposedException) { }
        }

        /// <summary>
        /// After a network change: wait until the PC has a usable address again, then start a stream
        /// that was held back meanwhile, or tell the phone to re-establish WebRTC on the new path.
        /// </summary>
        private void CheckNetwork()
        {
            lock (_msgGate)
            {
                if (_disposed) return;
                bool waitedTooLong = _host.Time.GetElapsedTime(Interlocked.Read(ref _netChangedAt)) > NetworkWait;
                if (!_host.NetworkReady())
                {
                    if (waitedTooLong)
                    {
                        if (_pendingStart is not null)
                        {
                            _pendingStart = null;
                            _out.SendText(Json(new { type = "stream-state", state = "failed", transport = "webrtc", reason = "The PC has no network connection." }));
                        }
                        return;
                    }
                    try { _netTimer.Change(1000, Timeout.Infinite); } catch (ObjectDisposedException) { }
                    return;
                }
                _log.LogInformation("Network changed; the PC has a usable address again.");
                if (_pendingStart is { } p)
                {
                    _pendingStart = null;
                    StartStream(p.Transport, p.MonitorId, p.Quality, p.Codecs);
                }
                else
                {
                    _out.SendText(Json(new { type = "network-changed" }));
                }
            }
        }

        public void SendWelcome()
        {
            var s = _host.Settings.Current;
            _out.SendText(Json(new
            {
                type = "welcome",
                sessionId = _session.Id,
                deviceId = _session.DeviceId,
                desktopId = s.DesktopId,
                desktopName = s.DesktopName,
                tokenExpiresAt = _session.TokenExpiresAt,
                monitors = _host.Monitors.GetMonitors(),
                monitorId = _monitorId,
                codecs = new { h264 = _host.Encoders.H264, vp8 = _host.Encoders.Vp8, h264Encoder = _host.Encoders.H264Implementation },
                relayAllowed = s.Streaming.AllowWebSocketRelay,
                defaultQuality = s.Streaming.DefaultQuality,
                ai = new { enabled = s.Ai.Enabled, provider = s.Ai.Provider },
                iceServers = IceServersForClient(),
            }));
        }

        public void Handle(JsonObject msg)
        {
            lock (_msgGate) HandleCore(msg);
        }

        private void HandleCore(JsonObject msg)
        {
            string type = msg["type"]?.GetValue<string>() ?? "";
            switch (type)
            {
                case "ping":
                    _out.SendText(Json(new { type = "pong", t = msg["t"]?.GetValue<double>(), serverTime = _host.Time.GetUtcNow().ToUnixTimeMilliseconds() }));
                    break;

                case "refresh":
                {
                    var t = _host.Auth.Validate(msg["token"]?.GetValue<string>());
                    if (t is null || t.DeviceId != _session.DeviceId)
                    {
                        _out.SendText(Json(new { type = "error", code = 4401, message = "Token refresh rejected." }));
                        break;
                    }
                    _host.Sessions.RefreshToken(_session, t.ExpiresAt);
                    _out.SendText(Json(new { type = "refreshed", tokenExpiresAt = t.ExpiresAt }));
                    break;
                }

                case "input":
                {
                    var e = msg["event"]?.Deserialize<InputEvent>(JsonDefaults.Options);
                    HandleInput(e);
                    break;
                }

                case "start-stream":
                    StartStream(
                        msg["transport"]?.GetValue<string>() ?? "webrtc",
                        msg["monitorId"]?.GetValue<string>(),
                        msg["quality"]?.GetValue<string>(),
                        msg["codecs"]?.AsArray().Select(n => n?.GetValue<string>() ?? "").ToArray());
                    break;

                case "stop-stream":
                    StopStream();
                    _out.SendText(Json(new { type = "stream-state", state = "stopped" }));
                    break;

                case "answer":
                    lock (_gate)
                    {
                        if (_peer is null || !_peer.SetAnswer(msg["sdp"]?.GetValue<string>() ?? ""))
                            _out.SendText(Json(new { type = "stream-state", state = "failed", reason = "The answer was not accepted." }));
                    }
                    break;

                case "ice":
                    lock (_gate)
                    {
                        _peer?.AddRemoteCandidate(
                            msg["candidate"]?.GetValue<string>() ?? "",
                            msg["sdpMid"]?.GetValue<string>(),
                            msg["sdpMLineIndex"] is JsonValue v && v.TryGetValue<int>(out var i) ? (ushort)i : null);
                    }
                    break;

                case "select-monitor":
                {
                    var id = msg["monitorId"]?.GetValue<string>();
                    var monitors = _host.Monitors.GetMonitors();
                    if (id is null || monitors.All(m => m.Id != id))
                    {
                        _out.SendText(Json(new { type = "error", code = 400, message = "Unknown monitor." }));
                        break;
                    }
                    _input.ReleaseAll();
                    _monitorId = id;
                    _host.SetAiMonitor?.Invoke(id);
                    _streamer?.SelectMonitor(id);
                    _host.Audit.Write("session.monitor", _session.DeviceId, _session.Id, id);
                    break;
                }

                case "set-quality":
                    _streamer?.SetQuality(StreamTiers.ParseMode(msg["quality"]?.GetValue<string>()));
                    break;

                case "request-keyframe":
                    _streamer?.RequestKeyFrame();
                    break;

                case "stats":
                {
                    double D(string k) => msg[k] is JsonValue jv && jv.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : 0;
                    _lastClient = new NetworkSample(D("rttMs"), Math.Max(D("lossFraction"), _rtcpLoss), D("receivedKbps"), D("decodedFps"),
                        D("availableKbps") > 0 ? D("availableKbps") : null);
                    _streamer?.ReportNetwork(_lastClient);
                    break;
                }

                case "list-monitors":
                    _out.SendText(Json(new { type = "monitors", monitors = _host.Monitors.GetMonitors(), monitorId = _monitorId }));
                    break;

                default:
                    _out.SendText(Json(new { type = "error", code = 400, message = $"Unknown message type '{Trunc(type)}'." }));
                    break;
            }
        }

        private void HandleInput(InputEvent? e)
        {
            var r = _input.Handle(e);
            if (r.Status is InputStatus.Invalid or InputStatus.Blocked)
                _out.SendText(Json(new { type = "input-error", status = r.Status.ToString(), message = r.Error }));
        }

        private void StartStream(string transport, string? monitorId, string? quality, string[]? clientCodecs)
        {
            StopStream();
            var settings = _host.Settings.Current;
            if (monitorId is not null && _host.Monitors.GetMonitors().Any(m => m.Id == monitorId))
            {
                _monitorId = monitorId;
                _host.SetAiMonitor?.Invoke(monitorId);
            }
            var mode = StreamTiers.ParseMode(quality ?? settings.Streaming.DefaultQuality);

            if (transport == "websocket")
            {
                if (!settings.Streaming.AllowWebSocketRelay)
                {
                    _out.SendText(Json(new { type = "stream-state", state = "failed", reason = "The WebSocket relay is turned off on the PC." }));
                    return;
                }
                bool clientH264 = clientCodecs is null || clientCodecs.Contains("h264");
                var codec = _host.Encoders.H264 && clientH264 && settings.Streaming.PreferH264 ? VideoCodec.H264
                    : _host.Encoders.Vp8 && (clientCodecs is null || clientCodecs.Contains("vp8")) ? VideoCodec.VP8
                    : _host.Encoders.H264 && clientH264 ? VideoCodec.H264 : (VideoCodec?)null;
                if (codec is null)
                {
                    _out.SendText(Json(new { type = "stream-state", state = "failed", reason = "No video codec in common with this browser." }));
                    return;
                }
                lock (_gate)
                {
                    _transport = "websocket";
                    _streamer = CreateStreamer(codec.Value, mode, (frame, _) => _out.SendVideo(Pack(frame, codec.Value), frame.IsKeyFrame));
                    _streamer.Start();
                }
                _out.SendText(Json(new { type = "stream-state", state = "connected", transport = "websocket", codec = codec.Value.ToString() }));
                _host.Audit.Write("stream.started", _session.DeviceId, _session.Id, "websocket relay " + codec.Value);
                return;
            }

            // WebRTC. During a network switch the PC briefly has no usable address; an offer made
            // then has no reachable candidates and fails. Hold the start until the network is back.
            if (!_host.NetworkReady())
            {
                _pendingStart = (transport, monitorId, quality, clientCodecs);
                if (_host.Time.GetElapsedTime(Interlocked.Read(ref _netChangedAt)) > NetworkWait)
                    Interlocked.Exchange(ref _netChangedAt, _host.Time.GetTimestamp());
                _out.SendText(Json(new { type = "stream-state", state = "waiting-network", transport = "webrtc" }));
                _log.LogInformation("Stream start held until the PC's network is back.");
                try { _netTimer.Change(1000, Timeout.Infinite); } catch (ObjectDisposedException) { }
                return;
            }
            var peer = new WebRtcPeer(IceServersForAgent(), _host.Encoders.H264, _host.Encoders.Vp8, settings.Streaming.PreferH264,
                settings.Streaming.WebRtcInterfaces, _log);
            peer.LocalCandidate += c => _out.SendText(Json(new { type = "ice", candidate = c.candidate, sdpMid = c.sdpMid, sdpMLineIndex = c.sdpMLineIndex }));
            peer.InputMessage += text =>
            {
                _host.Sessions.Touch(_session);
                InputEvent? e;
                try { e = JsonSerializer.Deserialize<InputEvent>(text, JsonDefaults.Options); }
                catch (JsonException) { return; }
                HandleInput(e);
            };
            peer.KeyFrameRequested += () => _streamer?.RequestKeyFrame();
            peer.ReceiverReport += (loss, _) => _rtcpLoss = loss;
            peer.StateChanged += state =>
            {
                _out.SendText(Json(new { type = "stream-state", state, transport = "webrtc", codec = peer.NegotiatedCodec?.ToString() }));
                if (state == "connected")
                {
                    _streamer?.RequestKeyFrame();
                    _host.Audit.Write("stream.started", _session.DeviceId, _session.Id, "webrtc " + peer.NegotiatedCodec);
                }
                if (state is "failed" or "closed") _input.ReleaseAll();
            };
            peer.CodecNegotiated += codec =>
            {
                lock (_gate)
                {
                    if (!ReferenceEquals(_peer, peer) || _streamer is not null) return;
                    _streamer = CreateStreamer(codec, mode, (frame, _) => peer.SendVideo(frame));
                    _streamer.Start();
                }
            };
            lock (_gate)
            {
                _peer = peer;
                _transport = "webrtc";
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    var sdp = await peer.CreateOfferAsync();
                    _out.SendText(Json(new { type = "offer", sdp }));
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Could not create WebRTC offer");
                    _out.SendText(Json(new { type = "stream-state", state = "failed", reason = "Could not create the WebRTC offer: " + ex.Message }));
                }
            });
        }

        private VideoStreamer CreateStreamer(VideoCodec codec, QualityMode mode, Action<EncodedFrame, StreamInfo> sink)
        {
            var s = new VideoStreamer(_host.Monitors, _monitorId, codec, mode, _host.Settings.Current.Streaming.PreferHardwareEncoder, sink,
                _host.LoggerFactory.CreateLogger("Streamer"));
            s.InfoChanged += info => _out.SendText(Json(new { type = "stream-info", info }));
            s.AvailabilityChanged += (available, message) =>
            {
                if (!available) _input.ReleaseAll();
                _out.SendText(Json(new { type = "desktop-state", available, message }));
            };
            return s;
        }

        /// <summary>Binary relay frame: [ver=1][codec 1=H264 2=VP8][flags bit0=key][reserved][int64 LE timestamp µs][payload].</summary>
        internal static byte[] Pack(EncodedFrame f, VideoCodec codec)
        {
            var packet = new byte[12 + f.Data.Length];
            packet[0] = 1;
            packet[1] = (byte)(codec == VideoCodec.H264 ? 1 : 2);
            packet[2] = (byte)(f.IsKeyFrame ? 1 : 0);
            BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(4), f.Timestamp100ns / 10);
            f.Data.CopyTo(packet, 12);
            return packet;
        }

        private object StatsObject()
        {
            var st = _streamer;
            return new
            {
                transport = _transport,
                webrtcState = _peer?.ConnectionState,
                info = st?.Info,
                captureFps = Math.Round(st?.Stats.CaptureFps ?? 0, 1),
                encodedFps = Math.Round(st?.Stats.EncodedFps ?? 0, 1),
                encodeMs = Math.Round(st?.Stats.AvgEncodeMs ?? 0, 1),
                sentKbps = Math.Round(st?.Stats.SentKbps ?? 0),
                keyFrames = st?.Stats.KeyFrames ?? 0,
                relayDropped = _out.DroppedVideoFrames,
                state = st?.Stats.State ?? "idle",
                inputAccepted = _input.Accepted,
                inputRejected = _input.Rejected,
                quality = st?.Quality.ToString(),
                clientRttMs = Math.Round(_lastClient.RttMs),
                lossFraction = Math.Round(_lastClient.LossFraction, 3),
            };
        }

        private List<IceServerConfig> IceServersForAgent() =>
            _host.Settings.Current.Streaming.IceServers
                .Where(s => !string.IsNullOrWhiteSpace(s.Url))
                .Select(s => new IceServerConfig(s.Url, s.Username, s.CredentialSecretName is null ? null : _host.Secrets.Get(s.CredentialSecretName)))
                .ToList();

        /// <summary>ICE servers for the browser. TURN credentials are included because the phone needs them to allocate a relay.</summary>
        private object[] IceServersForClient() =>
            IceServersForAgent().Select(s => (object)new { urls = s.Url, username = s.Username, credential = s.Credential }).ToArray();

        private void StopStream()
        {
            VideoStreamer? s;
            WebRtcPeer? p;
            lock (_gate)
            {
                s = _streamer; p = _peer;
                _streamer = null; _peer = null;
                _transport = "none";
            }
            _input.ReleaseAll();
            s?.Dispose();
            p?.Dispose();
        }

        private static string Trunc(string s) => s.Length > 40 ? s[..40] : s;

        public void Dispose()
        {
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            lock (_msgGate) _disposed = true;
            _netTimer.Dispose();
            _statsTimer.Dispose();
            _host.Executions.Updated -= _onExecution;
            _input.ReleaseAll();
            StopStream();
            if (_host.ActiveStreamStats == StatsObject) _host.ActiveStreamStats = null;
        }
    }
}
