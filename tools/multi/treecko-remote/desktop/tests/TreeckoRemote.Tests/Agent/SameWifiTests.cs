using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using TreeckoRemote.Agent.Server;
using TreeckoRemote.Agent.Services;
using TreeckoRemote.Core.Security;

namespace TreeckoRemote.Tests.Agent;

/// <summary>Same-Wi-Fi mode: the agent's own certificate and the real Kestrel HTTPS endpoint (on loopback).</summary>
public class SameWifiTests
{
    [Fact]
    public void Certificate_is_created_once_and_reloaded_with_the_same_fingerprint()
    {
        var secrets = new InMemorySecretStore();
        string fp;
        using (var first = LanCertificate.LoadOrCreate(secrets, "Test PC"))
        {
            Assert.True(first.HasPrivateKey);
            Assert.True(first.NotAfter > DateTime.Now.AddYears(9));
            fp = LanCertificate.FingerprintOf(first);
        }
        using var again = LanCertificate.LoadOrCreate(secrets, "Test PC");
        Assert.Equal(fp, LanCertificate.FingerprintOf(again));
    }

    [Fact]
    public void A_damaged_stored_certificate_is_replaced()
    {
        var secrets = new InMemorySecretStore();
        secrets.Set(LanCertificate.SecretName, "not base64!");
        using var cert = LanCertificate.LoadOrCreate(secrets, "Test PC");
        Assert.True(cert.HasPrivateKey);
        Assert.NotEqual("not base64!", secrets.Get(LanCertificate.SecretName));
    }

    [Fact]
    public async Task Https_endpoint_serves_api_and_websocket_to_a_client_that_pins_the_certificate()
    {
        await using var agent = await RealAgent.StartAsync();

        using var pinned = agent.Client(agent.Fingerprint);
        var health = await pinned.GetFromJsonAsync<JsonObject>($"{agent.LanUrl}/api/health", TestContext.Current.CancellationToken);
        Assert.Equal("treecko-remote", health!["name"]!.GetValue<string>());

        // The phone's WebView pins the fingerprint the same way; a different certificate is refused.
        using var wrong = agent.Client(new string('0', 64));
        await Assert.ThrowsAsync<HttpRequestException>(() => wrong.GetAsync($"{agent.LanUrl}/api/health", TestContext.Current.CancellationToken));

        using var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) => cert is not null && LocalNetwork.Fingerprint(cert.GetRawCertData()) == agent.Fingerprint;
        await ws.ConnectAsync(new Uri($"wss://127.0.0.1:{agent.LanPort}/ws"), TestContext.Current.CancellationToken);
        Assert.Equal(WebSocketState.Open, ws.State);
        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Turning_same_wifi_off_closes_the_https_endpoint_but_not_the_local_one()
    {
        await using var agent = await RealAgent.StartAsync();
        using var pinned = agent.Client(agent.Fingerprint);
        Assert.True((await pinned.GetAsync($"{agent.LanUrl}/api/health", TestContext.Current.CancellationToken)).IsSuccessStatusCode);

        agent.Host.Settings.Update(s => s.LocalNetwork.Enabled = false);
        await Assert.ThrowsAsync<HttpRequestException>(() => pinned.GetAsync($"{agent.LanUrl}/api/health", TestContext.Current.CancellationToken));

        using var local = new HttpClient();
        Assert.True((await local.GetAsync($"{agent.LocalUrl}/api/health", TestContext.Current.CancellationToken)).IsSuccessStatusCode);

        agent.Host.Settings.Update(s => s.LocalNetwork.Enabled = true);
        Assert.True((await pinned.GetAsync($"{agent.LanUrl}/api/health", TestContext.Current.CancellationToken)).IsSuccessStatusCode);
    }

    /// <summary>The agent on real Kestrel sockets, bound to loopback so no firewall prompt appears.</summary>
    private sealed class RealAgent : IAsyncDisposable
    {
        public required TempDir Dir { get; init; }
        public required AgentHost Host { get; init; }
        public required WebApplication App { get; init; }
        public required X509Certificate2 Certificate { get; init; }
        public required int LanPort { get; init; }
        public required int LocalPort { get; init; }
        public string Fingerprint => LanCertificate.FingerprintOf(Certificate);
        public string LanUrl => $"https://127.0.0.1:{LanPort}";
        public string LocalUrl => $"http://127.0.0.1:{LocalPort}";

        public static async Task<RealAgent> StartAsync()
        {
            var dir = new TempDir();
            var desktop = new FakeDesktop();
            var secrets = new InMemorySecretStore();
            var host = AgentHost.Create(new AgentPaths(dir.Path), new FakeMonitors(), new RecordingInjector(), (_, _, _) => (desktop, desktop), secrets);
            var cert = LanCertificate.LoadOrCreate(secrets, "Test PC");
            int lanPort = FreePort(), localPort = FreePort();
            var app = AgentServer.Build(host, new AgentServerOptions
            {
                Urls = $"http://127.0.0.1:{localPort}",
                LanCertificate = cert,
                LanPort = lanPort,
                LanBindAddress = IPAddress.Loopback,
            });
            await app.StartAsync();
            return new RealAgent { Dir = dir, Host = host, App = app, Certificate = cert, LanPort = lanPort, LocalPort = localPort };
        }

        public HttpClient Client(string pinnedFingerprint) => new(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert is not null && LocalNetwork.Fingerprint(cert.RawData) == pinnedFingerprint,
        });

        private static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        public async ValueTask DisposeAsync()
        {
            await App.StopAsync();
            await App.DisposeAsync();
            Host.Dispose();
            Certificate.Dispose();
            Dir.Dispose();
        }
    }
}
