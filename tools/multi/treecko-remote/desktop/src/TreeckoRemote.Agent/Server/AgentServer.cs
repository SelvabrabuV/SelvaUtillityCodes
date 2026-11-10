using Microsoft.AspNetCore.StaticFiles;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TreeckoRemote.Agent.Services;
using TreeckoRemote.Core.Ai;
using TreeckoRemote.Core.Contracts;
using TreeckoRemote.Core.Security;
using TreeckoRemote.Core.Treecko;

namespace TreeckoRemote.Agent.Server;

public sealed class AgentServerOptions
{
    public string Urls { get; set; } = "http://127.0.0.1:47800";
    /// <summary>Folder with the built mobile PWA. Optional; API works without it.</summary>
    public string? WebRoot { get; set; }
    /// <summary>Use the in-memory test server instead of Kestrel.</summary>
    public bool UseTestServer { get; set; }
    /// <summary>Certificate for the same-Wi-Fi HTTPS endpoint. Null turns that endpoint off.</summary>
    public X509Certificate2? LanCertificate { get; set; }
    public int LanPort { get; set; } = LocalNetwork.DefaultPort;
    /// <summary>Where the same-Wi-Fi endpoint listens. All interfaces normally; tests use loopback.</summary>
    public IPAddress LanBindAddress { get; set; } = IPAddress.IPv6Any;
}

/// <summary>
/// HTTP surface of the agent. Unauthenticated: health, pairing, challenge/token. Everything
/// else needs a bearer session token (phone) or an HMAC signature (Treecko).
/// Plain HTTP binds to 127.0.0.1 (Tailscale Serve forwards HTTPS to it). Phones on the same
/// Wi-Fi use a second HTTPS endpoint with the agent's own pinned certificate; it serves only
/// local-network addresses and only while that mode is on. Neither loopback nor the local
/// network is treated as trusted: pairing approval only happens in the Windows UI.
/// </summary>
public static class AgentServer
{
    public static WebApplication Build(AgentHost host, AgentServerOptions options, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            WebRootPath = options.WebRoot is not null && Directory.Exists(options.WebRoot) ? options.WebRoot : null,
        });
        builder.Logging.ClearProviders();
        if (host.FileLogs is not null) builder.Logging.AddProvider(host.FileLogs);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        bool lan = !options.UseTestServer && options.LanCertificate is not null;
        if (!options.UseTestServer && !lan) builder.WebHost.UseUrls(options.Urls);
        builder.WebHost.ConfigureKestrel(k =>
        {
            if (lan)
            {
                // Explicit endpoints (UseUrls would be ignored once Listen is used).
                var local = new Uri(options.Urls);
                k.Listen(IPAddress.Parse(local.Host), local.Port);
                k.Listen(options.LanBindAddress, options.LanPort, l => l.UseHttps(options.LanCertificate!));
            }
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 256 * 1024;
        });
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            o.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
            foreach (var c in JsonDefaults.Options.Converters) o.SerializerOptions.Converters.Add(c);
        });
        builder.Services.AddSingleton(host);
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddFixedWindowLimiter("auth", l => { l.PermitLimit = 30; l.Window = TimeSpan.FromMinutes(1); l.QueueLimit = 0; });
            o.AddFixedWindowLimiter("pairing", l => { l.PermitLimit = 10; l.Window = TimeSpan.FromMinutes(1); l.QueueLimit = 0; });
            o.AddFixedWindowLimiter("api", l => { l.PermitLimit = 600; l.Window = TimeSpan.FromMinutes(1); l.QueueLimit = 0; });
        });
        builder.Services.AddCors(o => o.AddPolicy("configured", p =>
            p.WithOrigins(host.Settings.Current.AllowedOrigins.ToArray()).AllowAnyHeader().WithMethods("GET", "POST", "PUT", "DELETE")));
        configure?.Invoke(builder);

        var app = builder.Build();
        if (lan)
        {
            int lanPort = options.LanPort;
            app.Use(async (ctx, next) =>
            {
                // Same-Wi-Fi endpoint: refuse when the mode is off or the caller is not on a local network.
                if (ctx.Connection.LocalPort == lanPort
                    && !LocalNetwork.Allows(host.Settings.Current.LocalNetwork.Enabled, ctx.Connection.RemoteIpAddress))
                {
                    ctx.Abort();
                    return;
                }
                await next();
            });
        }
        app.Use(async (ctx, next) =>
        {
            var h = ctx.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["Referrer-Policy"] = "no-referrer";
            h["X-Frame-Options"] = "DENY";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            h["Content-Security-Policy"] = "default-src 'self'; connect-src 'self' wss: ws:; img-src 'self' data: blob:; media-src 'self' blob:; " +
                                           "style-src 'self' 'unsafe-inline'; script-src 'self'; worker-src 'self'; manifest-src 'self'; frame-ancestors 'none'; base-uri 'none'";
            if (ctx.Request.Path.StartsWithSegments("/api")) h["Cache-Control"] = "no-store";
            await next();
        });
        app.UseCors("configured");
        app.UseRateLimiter();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });

        MapPublic(app, host);
        MapAuthenticated(app, host);
        MapTreecko(app, host);
        MapWebSocket(app, host);

        if (options.WebRoot is not null && Directory.Exists(options.WebRoot))
        {
            var files = new PhysicalFileProvider(Path.GetFullPath(options.WebRoot));
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            // The Android app (TreeckoRemote.apk) is published next to the PWA so a phone can download it.
            var types = new FileExtensionContentTypeProvider();
            types.Mappings[".apk"] = "application/vnd.android.package-archive";
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = files,
                ContentTypeProvider = types,
                OnPrepareResponse = c =>
                {
                    // The service worker and manifest must update promptly; hashed assets can be cached.
                    var name = c.File.Name;
                    c.Context.Response.Headers.CacheControl = name is "sw.js" or "index.html" or "manifest.webmanifest" || name.EndsWith(".apk") ? "no-cache" : "public, max-age=604800, immutable";
                },
            });
            app.MapFallback(async ctx =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api")) { ctx.Response.StatusCode = 404; return; }
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.Headers.CacheControl = "no-cache";
                await ctx.Response.SendFileAsync(files.GetFileInfo("index.html"));
            });
        }
        else
        {
            app.MapGet("/", () => Results.Text("Treecko Remote agent is running. The mobile app is not built into this copy; see the README.", "text/plain"));
        }
        return app;
    }

    // ---------------------------------------------------------------- public

    private static void MapPublic(WebApplication app, AgentHost host)
    {
        app.MapGet("/api/health", () =>
        {
            var s = host.Settings.Current;
            return Results.Ok(new
            {
                name = "treecko-remote",
                version = typeof(AgentServer).Assembly.GetName().Version?.ToString(3),
                desktopId = s.DesktopId,
                desktopName = s.DesktopName,
                remoteAccessEnabled = host.Sessions.RemoteAccessEnabled,
                sessionActive = host.Sessions.Active is not null,
            });
        });

        app.MapPost("/api/pairing", (PairingBody body) =>
        {
            if (!host.Sessions.RemoteAccessEnabled) return Problem(403, "Remote access is turned off on the PC.");
            try
            {
                var r = host.Pairing.Create(body.DeviceName, body.PublicKey);
                return Results.Ok(new { requestId = r.Id, code = r.Code, expiresAt = r.ExpiresAt, desktopName = host.Settings.Current.DesktopName });
            }
            catch (PairingException ex) { return Problem(400, ex.Message); }
        }).RequireRateLimiting("pairing");

        app.MapGet("/api/pairing/{requestId}", (string requestId) =>
        {
            var r = host.Pairing.Get(requestId);
            if (r is null) return Problem(404, "Unknown or expired pairing request.");
            var s = host.Settings.Current;
            return Results.Ok(new
            {
                status = r.Status.ToString().ToLowerInvariant(),
                deviceId = r.DeviceId,
                desktopId = s.DesktopId,
                desktopName = s.DesktopName,
            });
        }).RequireRateLimiting("auth");

        app.MapPost("/api/auth/challenge", (ChallengeBody body) =>
        {
            try
            {
                var c = host.Auth.CreateChallenge(body.DeviceId);
                return Results.Ok(new { challengeId = c.ChallengeId, nonce = c.Nonce, expiresAt = c.ExpiresAt });
            }
            catch (AuthException ex) { return Problem(401, ex.Message); }
        }).RequireRateLimiting("auth");

        app.MapPost("/api/auth/token", (TokenBody body) =>
        {
            try
            {
                var t = host.Auth.Authenticate(body.DeviceId, body.ChallengeId, body.Signature);
                return Results.Ok(new { token = t.Token, expiresAt = t.ExpiresAt });
            }
            catch (AuthException ex) { return Problem(401, ex.Message); }
        }).RequireRateLimiting("auth");
    }

    // ---------------------------------------------------------------- phone API (bearer)

    private static void MapAuthenticated(WebApplication app, AgentHost host)
    {
        var api = app.MapGroup("/api").RequireRateLimiting("api");
        api.AddEndpointFilter(async (ctx, next) =>
        {
            var auth = ctx.HttpContext.Request.Headers.Authorization.ToString();
            var token = auth.StartsWith("Bearer ", StringComparison.Ordinal) ? auth[7..].Trim() : null;
            var info = host.Auth.Validate(token);
            if (info is null) return Problem(401, "Sign in again.");
            ctx.HttpContext.Items["device"] = info;
            return await next(ctx);
        });

        api.MapGet("/monitors", () => Results.Ok(host.Monitors.GetMonitors()));

        api.MapGet("/session", (HttpContext ctx) =>
        {
            var me = (SessionToken)ctx.Items["device"]!;
            var active = host.Sessions.Active;
            return Results.Ok(new
            {
                deviceId = me.DeviceId,
                deviceName = me.DeviceName,
                tokenExpiresAt = me.ExpiresAt,
                activeSession = active is null ? null : new { active.Id, active.DeviceName, active.StartedAt, mine = active.DeviceId == me.DeviceId },
            });
        });

        api.MapDelete("/devices/self", (HttpContext ctx) =>
        {
            var me = (SessionToken)ctx.Items["device"]!;
            host.RevokeDevice(me.DeviceId);
            return Results.NoContent();
        });

        api.MapGet("/diagnostics", () => Results.Ok(Diagnostics(host, includeLogs: false)));

        // ---- AI settings (no secret values ever leave the agent) ----
        api.MapGet("/ai/settings", () => Results.Ok(AiView(host)));

        api.MapPut("/ai/settings", (AiSettings incoming) =>
        {
            var errors = incoming.Validate();
            if (errors.Count > 0) return Problem(400, string.Join(" ", errors));
            host.Settings.Update(s => s.Ai = incoming);
            host.Audit.Write("ai.settings.changed", detail: $"enabled={incoming.Enabled} provider={incoming.Provider} autoExecute={incoming.AutoExecute} screenshotsExternal={incoming.SendScreenshotsToExternalProvider}");
            return Results.Ok(AiView(host));
        });

        api.MapPut("/ai/keys/{provider}", (string provider, ApiKeyBody body, HttpContext ctx) =>
        {
            if (!AiSettings.Providers.Contains(provider) || provider == "local") return Problem(400, "Unknown provider.");
            if (string.IsNullOrWhiteSpace(body.ApiKey) || body.ApiKey.Length > 512) return Problem(400, "The key is empty or too long.");
            host.Secrets.Set(SecretNames.ForProvider(provider), body.ApiKey.Trim());
            host.Audit.Write("ai.key.set", ((SessionToken)ctx.Items["device"]!).DeviceId, detail: provider);
            return Results.NoContent();
        });

        api.MapDelete("/ai/keys/{provider}", (string provider, HttpContext ctx) =>
        {
            if (!AiSettings.Providers.Contains(provider) || provider == "local") return Problem(400, "Unknown provider.");
            host.Secrets.Set(SecretNames.ForProvider(provider), null);
            host.Audit.Write("ai.key.cleared", ((SessionToken)ctx.Items["device"]!).DeviceId, detail: provider);
            return Results.NoContent();
        });

        // ---- AI executions ----
        api.MapPost("/ai/commands", (CommandBody body, HttpContext ctx) =>
        {
            var me = (SessionToken)ctx.Items["device"]!;
            var active = host.Sessions.Active;
            string? sessionId = active?.DeviceId == me.DeviceId ? active.Id : null;
            try
            {
                var snap = host.Executions.Start(body.Instruction ?? "", new ExecutionOrigin(ExecutionOrigin.Mobile, sessionId, me.DeviceId), body.RequireConfirmation);
                return Results.Accepted($"/api/executions/{snap.Id}", snap);
            }
            catch (ExecutionRejectedException ex) { return Problem(409, ex.Message); }
        });

        api.MapGet("/executions", (int? limit) => Results.Ok(host.Executions.List(limit ?? 30)));

        api.MapGet("/executions/{id}", (string id) => host.Executions.Get(id) is { } s ? Results.Ok(s) : Problem(404, "Unknown execution."));

        api.MapPost("/executions/{id}/confirm", (string id, ConfirmBody body, HttpContext ctx) =>
        {
            var me = (SessionToken)ctx.Items["device"]!;
            return host.Executions.Confirm(id, body.Approve, "device " + me.DeviceId) ? Results.NoContent() : Problem(409, "The execution is not waiting for confirmation.");
        });

        api.MapPost("/executions/{id}/cancel", (string id) =>
            host.Executions.Cancel(id) ? Results.NoContent() : Problem(409, "The execution is not running."));
    }

    // ---------------------------------------------------------------- Treecko (HMAC)

    private static void MapTreecko(WebApplication app, AgentHost host)
    {
        // The signature check runs as middleware so it sees the raw body before model binding reads it.
        app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/api/treecko/v1"), branch => branch.Use(async (ctx, next) =>
        {
            if (!host.Settings.Current.Treecko.Enabled) { ctx.Response.StatusCode = 404; return; }
            var req = ctx.Request;
            req.EnableBuffering();
            using var ms = new MemoryStream();
            await req.Body.CopyToAsync(ms);
            req.Body.Position = 0;
            var error = host.TreeckoAuth.Verify(req.Method, req.Path + req.QueryString, req.Headers["X-Treecko-Timestamp"], req.Headers["X-Treecko-Nonce"],
                req.Headers["X-Treecko-Signature"], ms.ToArray());
            if (error is not null)
            {
                host.Audit.Write("treecko.auth.failed", "treecko", detail: error);
                ctx.Response.StatusCode = 401;
                await ctx.Response.WriteAsJsonAsync(new { error });
                return;
            }
            await next();
        }));
        var t = app.MapGroup("/api/treecko/v1");

        t.MapPost("/requests", (TreeckoDesktopRequest body) =>
        {
            try
            {
                var status = host.Treecko.Submit(body);
                return Results.Accepted($"/api/treecko/v1/requests/{status.RequestId}", status);
            }
            catch (TreeckoRequestException ex) { return Problem(ex.Status, ex.Message); }
        });

        t.MapGet("/requests/{requestId}", (string requestId) =>
            host.Treecko.Status(requestId) is { } s ? Results.Ok(s) : Problem(404, "Unknown request."));

        t.MapPost("/requests/{requestId}/cancel", (string requestId) =>
            host.Treecko.Cancel(requestId) ? Results.Accepted() : Problem(409, "The request is not running."));

        // Server-sent events: one "status" event per change until the request ends.
        t.MapGet("/requests/{requestId}/events", async (string requestId, HttpContext ctx) =>
        {
            if (host.Treecko.Status(requestId) is null) { ctx.Response.StatusCode = 404; return; }
            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            var queue = System.Threading.Channels.Channel.CreateBounded<TreeckoRequestStatus>(new System.Threading.Channels.BoundedChannelOptions(64)
            {
                FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest,
            });
            void OnUpdate(ExecutionSnapshot s)
            {
                if (s.Source == ExecutionOrigin.Treecko && s.ExternalRequestId == requestId) queue.Writer.TryWrite(TreeckoRequestStatus.From(s));
            }
            host.Executions.Updated += OnUpdate;
            try
            {
                // Read the status only after subscribing, so a change in between is not lost.
                var first = host.Treecko.Status(requestId)!;
                await WriteEvent(ctx, first);
                if (IsFinal(first.State)) return;
                using var heartbeat = new PeriodicTimer(TimeSpan.FromSeconds(15));
                var ct = ctx.RequestAborted;
                while (!ct.IsCancellationRequested)
                {
                    var read = queue.Reader.WaitToReadAsync(ct).AsTask();
                    var tick = heartbeat.WaitForNextTickAsync(ct).AsTask();
                    if (await Task.WhenAny(read, tick) == tick)
                    {
                        await ctx.Response.WriteAsync(": keep-alive\n\n", ct);
                        await ctx.Response.Body.FlushAsync(ct);
                        if (host.Treecko.Status(requestId) is { } now && IsFinal(now.State)) { await WriteEvent(ctx, now); return; }
                        continue;
                    }
                    while (queue.Reader.TryRead(out var s))
                    {
                        await WriteEvent(ctx, s);
                        if (IsFinal(s.State)) return;
                    }
                }
            }
            catch (OperationCanceledException) { }
            finally { host.Executions.Updated -= OnUpdate; }
        });

        static bool IsFinal(string state) => ExecutionStates.TerminalNames.Contains(state);

        static async Task WriteEvent(HttpContext ctx, TreeckoRequestStatus s)
        {
            await ctx.Response.WriteAsync($"event: status\ndata: {JsonSerializer.Serialize(s, JsonDefaults.Options)}\n\n");
            await ctx.Response.Body.FlushAsync();
        }
    }

    // ---------------------------------------------------------------- WebSocket

    private static void MapWebSocket(WebApplication app, AgentHost host)
    {
        var handler = new RemoteSessionHandler(host);
        app.Map("/ws", async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
            if (!OriginAllowed(ctx, host)) { ctx.Response.StatusCode = 403; return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            string? tailnetUser = ctx.Request.Headers["Tailscale-User-Login"].FirstOrDefault();
            await handler.HandleAsync(ws, tailnetUser, ctx.RequestAborted);
        });
    }

    /// <summary>Browsers send Origin on WebSocket upgrades; it must be this host or a configured origin.</summary>
    private static bool OriginAllowed(HttpContext ctx, AgentHost host)
    {
        var origin = ctx.Request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(origin)) return true; // non-browser client; the token still has to be valid
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var o)) return false;
        var hostHeader = ctx.Request.Headers["X-Forwarded-Host"].FirstOrDefault() ?? ctx.Request.Host.Value;
        if (string.Equals(o.Authority, hostHeader, StringComparison.OrdinalIgnoreCase)) return true;
        if (o.Host is "localhost" or "127.0.0.1") return true; // local development
        return host.Settings.Current.AllowedOrigins.Any(a => string.Equals(a.TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- helpers

    internal static object AiView(AgentHost host)
    {
        var s = host.Settings.Current;
        return new
        {
            settings = s.Ai,
            keys = AiSettings.Providers.Where(p => p != "local").ToDictionary(p => p, p => host.Secrets.Has(SecretNames.ForProvider(p))),
            allowedApplications = s.AllowedApplications.Select(a => new { a.Id, a.DisplayName }),
            defaultModels = AiSettings.Providers.ToDictionary(p => p, AiSettings.DefaultModel),
        };
    }

    public static object Diagnostics(AgentHost host, bool includeLogs)
    {
        var s = host.Settings.Current;
        return new
        {
            agentVersion = typeof(AgentServer).Assembly.GetName().Version?.ToString(3),
            desktopName = s.DesktopName,
            remoteAccessEnabled = host.Sessions.RemoteAccessEnabled,
            port = s.Port,
            tailscaleAddress = Streaming.WebRtcPeer.TailscaleAddress()?.ToString(),
            sameWifi = new { enabled = s.LocalNetwork.Enabled, listening = host.Lan is not null, port = host.Lan?.Port, securityCode = host.Lan is null ? null : LocalNetwork.SecurityCode(host.Lan.Fingerprint), addresses = LanAddresses.Find().Select(a => a.Address.ToString()) },
            encoders = host.Encoders,
            monitors = host.Monitors.GetMonitors(),
            interactiveDesktop = Windows.Native.DesktopState.IsInteractiveDesktopAvailable(),
            activeSession = host.Sessions.Active is { } a ? new { a.Id, a.DeviceName, a.StartedAt, a.LastSeen } : null,
            stream = host.ActiveStreamStats?.Invoke(),
            webrtc = new { interfaces = s.Streaming.WebRtcInterfaces, iceServers = s.Streaming.IceServers.Select(i => i.Url), relayAllowed = s.Streaming.AllowWebSocketRelay },
            ai = new { s.Ai.Enabled, s.Ai.Provider, s.Ai.AutoExecute, s.Ai.PlanningEnabled, s.Ai.RecoveryEnabled },
            treeckoEnabled = s.Treecko.Enabled,
            recentAudit = host.Audit.Recent(30),
            logs = includeLogs ? host.FileLogs?.Recent(100) : null,
        };
    }

    private static IResult Problem(int status, string message) =>
        Results.Json(new { error = message }, statusCode: status);

    public sealed record PairingBody(string? DeviceName, string? PublicKey);
    public sealed record ChallengeBody(string? DeviceId);
    public sealed record TokenBody(string? DeviceId, string? ChallengeId, string? Signature);
    public sealed record ApiKeyBody(string? ApiKey);
    public sealed record CommandBody(string? Instruction, bool RequireConfirmation = false);
    public sealed record ConfirmBody(bool Approve);
}
