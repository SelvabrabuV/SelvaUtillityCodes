using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TreeckoRemote.Core.Ai;
using TreeckoRemote.Core.Security;
using TreeckoRemote.Core.Treecko;

namespace TreeckoRemote.Tests.Agent;

/// <summary>End-to-end over HTTP and WebSocket against the real server, with a fake desktop.</summary>
public sealed class ServerIntegrationTests
{
    [Fact]
    public async Task Health_is_public_and_reports_the_desktop()
    {
        await using var a = await TestAgent.StartAsync();
        var h = await a.Http.GetFromJsonAsync<JsonObject>("/api/health");
        Assert.Equal("treecko-remote", h!["name"]!.GetValue<string>());
        Assert.True(h["remoteAccessEnabled"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Security_headers_are_present()
    {
        await using var a = await TestAgent.StartAsync();
        var res = await a.Http.GetAsync("/api/health");
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("frame-ancestors 'none'", res.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("no-store", res.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task Pair_sign_in_and_call_the_api()
    {
        await using var a = await TestAgent.StartAsync();
        var (deviceId, key) = await a.PairAsync();
        var token = await a.TokenAsync(deviceId, key);
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/monitors");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await a.Http.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var monitors = await res.Content.ReadFromJsonAsync<JsonArray>();
        Assert.Equal(2, monitors!.Count);
        Assert.Equal(-1280, monitors[1]!["left"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("forged-token")]
    public async Task Api_rejects_missing_or_forged_tokens(string? token)
    {
        await using var a = await TestAgent.StartAsync();
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/monitors");
        if (token is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await a.Http.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task Unpaired_device_cannot_get_a_challenge()
    {
        await using var a = await TestAgent.StartAsync();
        var res = await a.Http.PostAsJsonAsync("/api/auth/challenge", new { deviceId = "nobody" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Pairing_is_refused_when_remote_access_is_off()
    {
        await using var a = await TestAgent.StartAsync(s => s.RemoteAccessEnabled = false);
        using var key = new FakePhoneKey();
        var res = await a.Http.PostAsJsonAsync("/api/pairing", new { deviceName = "x", publicKey = key.PublicKeyBase64 });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task WebSocket_session_receives_welcome_and_delivers_input()
    {
        await using var a = await TestAgent.StartAsync();
        var (id, key) = await a.PairAsync();
        using var ws = await a.ConnectAsync(await a.TokenAsync(id, key));
        var welcome = await ws.WaitForAsync("welcome");
        Assert.NotNull(welcome);
        Assert.Equal(2, welcome!["monitors"]!.AsArray().Count);
        Assert.Equal(id, a.Host.Sessions.Active!.DeviceId);

        await ws.SendAsync(new { type = "input", @event = new { t = "click", b = "left", n = 1, x = 0.5, y = 0.5 } });
        await ws.SendAsync(new { type = "ping", t = 1.0 });
        Assert.NotNull(await ws.WaitForAsync("pong"));
        Assert.Contains("move 960,540", a.Injector.Snapshot());
        Assert.Contains("left down", a.Injector.Snapshot());

        // Monitor switch changes coordinate mapping.
        await ws.SendAsync(new { type = "select-monitor", monitorId = FakeMonitors.Left.Id });
        await ws.SendAsync(new { type = "input", @event = new { t = "mm", x = 0, y = 0 } });
        await ws.SendAsync(new { type = "ping", t = 2.0 });
        await ws.WaitForAsync("pong");
        Assert.Contains("move -1280,-200", a.Injector.Snapshot());
    }

    [Fact]
    public async Task WebSocket_with_a_bad_token_is_closed_with_4401()
    {
        await using var a = await TestAgent.StartAsync();
        using var ws = await a.ConnectAsync("not-a-token");
        var err = await ws.WaitForAsync("error");
        Assert.Equal(4401, err!["code"]!.GetValue<int>());
        Assert.Null(await ws.WaitForAsync("anything"));
        Assert.Equal((WebSocketCloseStatus)4401, ws.Socket.CloseStatus);
        Assert.Null(a.Host.Sessions.Active);
    }

    [Fact]
    public async Task Second_device_is_busy_while_first_controls()
    {
        await using var a = await TestAgent.StartAsync();
        var (id1, k1) = await a.PairAsync("Phone 1");
        var (id2, k2) = await a.PairAsync("Phone 2");
        using var ws1 = await a.ConnectAsync(await a.TokenAsync(id1, k1));
        await ws1.WaitForAsync("welcome");
        using var ws2 = await a.ConnectAsync(await a.TokenAsync(id2, k2));
        var err = await ws2.WaitForAsync("error");
        Assert.Equal(4409, err!["code"]!.GetValue<int>());
        Assert.Equal(id1, a.Host.Sessions.Active!.DeviceId);
    }

    [Fact]
    public async Task Reconnect_from_the_same_device_replaces_the_old_session()
    {
        await using var a = await TestAgent.StartAsync();
        var (id, key) = await a.PairAsync();
        using var ws1 = await a.ConnectAsync(await a.TokenAsync(id, key));
        var w1 = await ws1.WaitForAsync("welcome");
        using var ws2 = await a.ConnectAsync(await a.TokenAsync(id, key));
        var w2 = await ws2.WaitForAsync("welcome");
        Assert.NotEqual(w1!["sessionId"]!.GetValue<string>(), w2!["sessionId"]!.GetValue<string>());
        var ended = await ws1.WaitForAsync("session-ended");
        Assert.Contains("Replaced", ended!["reason"]!.GetValue<string>());
        Assert.Equal(w2["sessionId"]!.GetValue<string>(), a.Host.Sessions.Active!.Id);
    }

    [Fact]
    public async Task Disconnect_releases_held_input()
    {
        await using var a = await TestAgent.StartAsync();
        var (id, key) = await a.PairAsync();
        using (var ws = await a.ConnectAsync(await a.TokenAsync(id, key)))
        {
            await ws.WaitForAsync("welcome");
            await ws.SendAsync(new { type = "input", @event = new { t = "md", b = "left", x = 0.2, y = 0.2 } });
            await ws.SendAsync(new { type = "input", @event = new { t = "key", k = "Shift", a = "down" } });
            await ws.SendAsync(new { type = "ping", t = 1.0 });
            await ws.WaitForAsync("pong");
            await ws.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }
        for (int i = 0; i < 100 && a.Host.Sessions.Active is not null; i++) await Task.Delay(20);
        Assert.Null(a.Host.Sessions.Active);
        var calls = a.Injector.Snapshot();
        Assert.Contains("left up", calls);
        Assert.Contains("key 0xA0 up", calls);
    }

    [Fact]
    public async Task Revoking_a_device_ends_its_live_session()
    {
        await using var a = await TestAgent.StartAsync();
        var (id, key) = await a.PairAsync();
        using var ws = await a.ConnectAsync(await a.TokenAsync(id, key));
        await ws.WaitForAsync("welcome");
        a.Host.RevokeDevice(id);
        var ended = await ws.WaitForAsync("session-ended");
        Assert.Contains("revoked", ended!["reason"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Unauthorized, (await a.Http.PostAsJsonAsync("/api/auth/challenge", new { deviceId = id })).StatusCode);
    }

    [Fact]
    public async Task Start_stream_over_webrtc_produces_an_sdp_offer()
    {
        await using var a = await TestAgent.StartAsync();
        var (id, key) = await a.PairAsync();
        using var ws = await a.ConnectAsync(await a.TokenAsync(id, key));
        await ws.WaitForAsync("welcome");
        await ws.SendAsync(new { type = "start-stream", transport = "webrtc", quality = "balanced" });
        var offer = await ws.WaitForAsync("offer");
        var sdp = offer!["sdp"]!.GetValue<string>();
        Assert.Contains("m=video", sdp);
        Assert.Contains("H264", sdp);
        Assert.Contains("VP8", sdp);
        Assert.Contains("m=application", sdp);           // data channel
        Assert.Contains("a=fingerprint:sha-256", sdp);    // DTLS
    }

    [Fact]
    public async Task Webrtc_start_waits_while_the_pc_has_no_network_and_continues_when_it_is_back()
    {
        // A Wi-Fi band switch: the PC briefly has no usable address. An offer made then could not connect.
        await using var a = await TestAgent.StartAsync();
        bool ready = false;
        a.Host.NetworkReady = () => ready;
        var (id, key) = await a.PairAsync();
        using var ws = await a.ConnectAsync(await a.TokenAsync(id, key));
        await ws.WaitForAsync("welcome");
        await ws.SendAsync(new { type = "start-stream", transport = "webrtc", quality = "balanced" });
        var waiting = await ws.WaitForAsync("stream-state");
        Assert.Equal("waiting-network", waiting!["state"]!.GetValue<string>());

        ready = true; // the network is back; the held start goes ahead without the phone asking again
        var offer = await ws.WaitForAsync("offer", 5000);
        Assert.Contains("m=video", offer!["sdp"]!.GetValue<string>());
    }

    [Fact]
    public async Task Websocket_relay_is_refused_when_disabled()
    {
        await using var a = await TestAgent.StartAsync(s => s.Streaming.AllowWebSocketRelay = false);
        var (id, key) = await a.PairAsync();
        using var ws = await a.ConnectAsync(await a.TokenAsync(id, key));
        await ws.WaitForAsync("welcome");
        await ws.SendAsync(new { type = "start-stream", transport = "websocket" });
        var st = await ws.WaitForAsync("stream-state");
        Assert.Equal("failed", st!["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ai_command_runs_and_pushes_progress_over_the_session()
    {
        await using var a = await TestAgent.StartAsync(s => { s.Ai.Enabled = true; s.Ai.AutoExecute = true; s.Ai.Provider = "anthropic"; });
        a.Planner.Plan = _ => new AgentPlan { Actions = [DesktopAction.Create("launch_allowed_application", new { app = "notepad" }), DesktopAction.Create("type_text", new { text = "Hello from Treecko" })] };
        var (id, key) = await a.PairAsync();
        var token = await a.TokenAsync(id, key);
        using var ws = await a.ConnectAsync(token);
        await ws.WaitForAsync("welcome");

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/commands") { Content = JsonContent.Create(new { instruction = "Open Notepad and write Hello from Treecko" }) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var res = await a.Http.SendAsync(req);
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);

        var seen = new List<string>();
        string? final = null;
        while (final is null)
        {
            var m = await ws.WaitForAsync("execution");
            Assert.NotNull(m);
            var state = m!["execution"]!["state"]!.GetValue<string>();
            seen.Add(state);
            if (state is "COMPLETED" or "FAILED" or "CANCELLED") final = state + " " + m["execution"]!["error"];
        }
        Assert.True(final.StartsWith("COMPLETED"), $"Ended {final}; states: {string.Join(",", seen)}");
        Assert.Contains("PLANNING", seen);
        Assert.Contains("RUNNING", seen);
        Assert.Equal(["launch_allowed_application", "type_text"], a.Desktop.Executed);
    }

    [Fact]
    public async Task Ai_command_is_refused_when_ai_is_off()
    {
        await using var a = await TestAgent.StartAsync();
        var (id, key) = await a.PairAsync();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/commands") { Content = JsonContent.Create(new { instruction = "open notepad" }) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await a.TokenAsync(id, key));
        Assert.Equal(HttpStatusCode.Conflict, (await a.Http.SendAsync(req)).StatusCode);
        Assert.Empty(a.Planner.Requests);
    }

    [Fact]
    public async Task Api_keys_are_write_only()
    {
        await using var a = await TestAgent.StartAsync();
        var (id, key) = await a.PairAsync();
        var token = await a.TokenAsync(id, key);
        var put = new HttpRequestMessage(HttpMethod.Put, "/api/ai/keys/anthropic") { Content = JsonContent.Create(new { apiKey = "sk-ant-secret-value" }) };
        put.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.NoContent, (await a.Http.SendAsync(put)).StatusCode);
        var get = new HttpRequestMessage(HttpMethod.Get, "/api/ai/settings");
        get.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var text = await (await a.Http.SendAsync(get)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("sk-ant-secret-value", text);
        Assert.True(JsonNode.Parse(text)!["keys"]!["anthropic"]!.GetValue<bool>());
        Assert.Equal("sk-ant-secret-value", a.Host.Secrets.Get(SecretNames.AnthropicKey));
    }

    // ---------------- Treecko over HTTP ----------------

    private static HttpRequestMessage Signed(HttpMethod method, string path, string secret, object? body = null)
    {
        var json = body is null ? "" : JsonSerializer.Serialize(body);
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var nonce = Guid.NewGuid().ToString("N");
        var sig = TreeckoRequestAuthenticator.Sign(secret, TreeckoRequestAuthenticator.Canonical(method.Method, path, ts, nonce, Encoding.UTF8.GetBytes(json)));
        var req = new HttpRequestMessage(method, path);
        if (body is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        req.Headers.Add("X-Treecko-Timestamp", ts);
        req.Headers.Add("X-Treecko-Nonce", nonce);
        req.Headers.Add("X-Treecko-Signature", sig);
        return req;
    }

    [Fact]
    public async Task Treecko_endpoints_are_hidden_when_disabled()
    {
        await using var a = await TestAgent.StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await a.Http.GetAsync("/api/treecko/v1/requests/x")).StatusCode);
    }

    [Fact]
    public async Task Treecko_contract_submit_status_events_cancel()
    {
        const string secret = "treecko-test-secret-0123456789";
        await using var a = await TestAgent.StartAsync(s => { s.Treecko.Enabled = true; s.Treecko.AllowUnconfirmed = true; s.Ai.AutoExecute = true; });
        a.Host.Secrets.Set(SecretNames.TreeckoSharedSecret, secret);
        var desktopId = a.Host.Settings.Current.DesktopId;

        // Unsigned → 401
        var unsigned = await a.Http.PostAsJsonAsync("/api/treecko/v1/requests", new { requestId = "r1" });
        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);

        // Signed manual request runs.
        var submit = await a.Http.SendAsync(Signed(HttpMethod.Post, "/api/treecko/v1/requests", secret, new
        {
            requestId = "r1", desktopId, mode = "manual", requireConfirmation = false, instruction = "",
            actions = new object[] { new { type = "launch_allowed_application", parameters = new { app = "notepad" } } },
        }));
        Assert.Equal(HttpStatusCode.Accepted, submit.StatusCode);

        // Events stream ends with the final status.
        var events = await a.Http.SendAsync(Signed(HttpMethod.Get, "/api/treecko/v1/requests/r1/events", secret), HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", events.Content.Headers.ContentType!.MediaType);
        var sse = await events.Content.ReadAsStringAsync(new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token);
        Assert.Contains("event: status", sse);
        Assert.Contains("\"state\":\"COMPLETED\"", sse);

        var status = await (await a.Http.SendAsync(Signed(HttpMethod.Get, "/api/treecko/v1/requests/r1", secret))).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal("COMPLETED", status!["state"]!.GetValue<string>());
        Assert.Equal("r1", status["requestId"]!.GetValue<string>());

        // Replaying the exact same signed request is rejected.
        var replay = Signed(HttpMethod.Get, "/api/treecko/v1/requests/r1", secret);
        await a.Http.SendAsync(replay);
        var again = new HttpRequestMessage(HttpMethod.Get, "/api/treecko/v1/requests/r1");
        foreach (var h in replay.Headers) again.Headers.TryAddWithoutValidation(h.Key, h.Value);
        Assert.Equal(HttpStatusCode.Unauthorized, (await a.Http.SendAsync(again)).StatusCode);

        // Cancel of a finished request → 409.
        Assert.Equal(HttpStatusCode.Conflict, (await a.Http.SendAsync(Signed(HttpMethod.Post, "/api/treecko/v1/requests/r1/cancel", secret))).StatusCode);
    }
}
