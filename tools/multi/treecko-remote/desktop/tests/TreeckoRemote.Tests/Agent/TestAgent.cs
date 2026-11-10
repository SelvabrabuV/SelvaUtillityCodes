using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using TreeckoRemote.Agent.Server;
using TreeckoRemote.Agent.Services;
using TreeckoRemote.Core.Security;

namespace TreeckoRemote.Tests.Agent;

/// <summary>The real agent server (endpoints, auth, sessions, WebSocket handler) on an in-memory test server with a fake desktop.</summary>
public sealed class TestAgent : IAsyncDisposable
{
    public required TempDir Dir { get; init; }
    public required AgentHost Host { get; init; }
    public required WebApplication App { get; init; }
    public required TestServer Server { get; init; }
    public required HttpClient Http { get; init; }
    public required RecordingInjector Injector { get; init; }
    public required FakeDesktop Desktop { get; init; }
    public required FakePlanner Planner { get; init; }

    public static async Task<TestAgent> StartAsync(Action<AgentSettings>? configure = null)
    {
        var dir = new TempDir();
        var injector = new RecordingInjector();
        var desktop = new FakeDesktop();
        var planner = new FakePlanner();
        var host = AgentHost.Create(new AgentPaths(dir.Path), new FakeMonitors(), injector, (_, _, _) => (desktop, desktop),
            new InMemorySecretStore(), new FakePlannerFactory(planner));
        host.Encoders = new EncoderCapabilities(true, "test encoder", true);
        host.NetworkReady = () => true; // do not depend on this machine's adapters
        if (configure is not null) host.Settings.Update(configure);
        var app = AgentServer.Build(host, new AgentServerOptions { UseTestServer = true }, b => b.WebHost.UseTestServer());
        await app.StartAsync();
        var server = app.GetTestServer();
        return new TestAgent
        {
            Dir = dir, Host = host, App = app, Server = server, Http = server.CreateClient(),
            Injector = injector, Desktop = desktop, Planner = planner,
        };
    }

    /// <summary>Full pairing as a phone would do it, with approval done the way the tray does it.</summary>
    public async Task<(string DeviceId, FakePhoneKey Key)> PairAsync(string name = "Test phone")
    {
        var key = new FakePhoneKey();
        var start = await Http.PostAsJsonAsync("/api/pairing", new { deviceName = name, publicKey = key.PublicKeyBase64 });
        start.EnsureSuccessStatusCode();
        var body = await start.Content.ReadFromJsonAsync<JsonObject>();
        var requestId = body!["requestId"]!.GetValue<string>();
        Assert.Equal("pending", (await Http.GetFromJsonAsync<JsonObject>($"/api/pairing/{requestId}"))!["status"]!.GetValue<string>());
        Host.Pairing.Approve(requestId);
        var status = await Http.GetFromJsonAsync<JsonObject>($"/api/pairing/{requestId}");
        Assert.Equal("approved", status!["status"]!.GetValue<string>());
        return (status["deviceId"]!.GetValue<string>(), key);
    }

    public async Task<string> TokenAsync(string deviceId, FakePhoneKey key)
    {
        var ch = await (await Http.PostAsJsonAsync("/api/auth/challenge", new { deviceId })).Content.ReadFromJsonAsync<JsonObject>();
        var challengeId = ch!["challengeId"]!.GetValue<string>();
        var nonce = ch["nonce"]!.GetValue<string>();
        var res = await Http.PostAsJsonAsync("/api/auth/token", new { deviceId, challengeId, signature = key.Sign(deviceId, challengeId, nonce) });
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<JsonObject>())!["token"]!.GetValue<string>();
    }

    public async Task<WsClient> ConnectAsync(string? token)
    {
        var client = Server.CreateWebSocketClient();
        var ws = await client.ConnectAsync(new Uri(Server.BaseAddress, "ws"), CancellationToken.None);
        var c = new WsClient(ws);
        if (token is not null) await c.SendAsync(new { type = "hello", token });
        return c;
    }

    public async ValueTask DisposeAsync()
    {
        Host.Sessions.EndAll("test over");
        await App.StopAsync();
        await App.DisposeAsync();
        Host.Dispose();
        Dir.Dispose();
    }
}

public sealed class WsClient(WebSocket ws) : IDisposable
{
    public WebSocket Socket => ws;

    public Task SendAsync(object o) =>
        ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(o), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>Next text message whose type matches, skipping others (stats, etc.). Null if the socket closed.</summary>
    public async Task<JsonObject?> WaitForAsync(string type, int timeoutMs = 10_000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        var buffer = new byte[256 * 1024];
        while (true)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buffer, cts.Token);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                ms.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage);
            if (r.MessageType != WebSocketMessageType.Text) continue;
            var msg = JsonNode.Parse(Encoding.UTF8.GetString(ms.ToArray()))!.AsObject();
            if (msg["type"]?.GetValue<string>() == type) return msg;
        }
    }

    public void Dispose() => ws.Dispose();
}
