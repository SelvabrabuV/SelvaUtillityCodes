using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using TreeckoRemote.Agent.Server;
using TreeckoRemote.Agent.Services;
using TreeckoRemote.Agent.Tray;
using TreeckoRemote.Windows.Display;
using TreeckoRemote.Windows.Input;
using TreeckoRemote.Windows.Native;
using TreeckoRemote.Windows.Security;
using TreeckoRemote.Windows.Video;

namespace TreeckoRemote.Agent;

public static class Program
{
    private const string Usage = """
        Treecko Remote agent

          TreeckoRemote.Agent.exe [options]

          --headless          Run without the tray UI (Ctrl+C to stop). Pairing still needs the tray,
                              so pair once with the tray before using headless mode.
          --port <n>          Override the port from settings.json.
          --data-dir <path>   Use another data folder (default %LOCALAPPDATA%\TreeckoRemote).
          --web-root <path>   Folder with the built mobile app (default: wwwroot next to the exe).
          --probe             Print monitors and encoder support, then exit.
          --stop              Ask a running agent to shut down cleanly, then exit.
                              Exit code 0 = stopped, 3 = not running, 4 = did not stop in time.
          --help              Show this text.
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h")) { Console.WriteLine(Usage); return 0; }
        DpiAwareness.EnsurePerMonitorV2();

        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        bool headless = args.Contains("--headless");
        var paths = new AgentPaths(Arg("--data-dir"));

        if (args.Contains("--probe"))
        {
            foreach (var m in new MonitorService().GetMonitors()) Console.WriteLine($"{m.Id}  {m.Name}  origin ({m.Left},{m.Top})");
            var (h264, impl, vp8) = EncoderFactory.Probe(Console.WriteLine);
            Console.WriteLine($"H.264: {(h264 ? impl : "not available")}");
            Console.WriteLine($"VP8:   {(vp8 ? "libvpx (software)" : "not available")}");
            Console.WriteLine($"Interactive desktop: {DesktopState.IsInteractiveDesktopAvailable()}");
            return 0;
        }

        // One agent per Windows user and data folder. A custom --data-dir is a separate instance
        // (development and tests), so it neither blocks nor is stopped by the normal one.
        string instance = Environment.UserName;
        if (Arg("--data-dir") is { } customDir)
            instance += "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(customDir).ToUpperInvariant())))[..12];
        string mutexName = @"Local\TreeckoRemote.Agent." + instance;
        string stopName = @"Local\TreeckoRemote.Agent.Stop." + instance;
        if (args.Contains("--stop")) return RequestStop(mutexName, stopName);

        using var mutex = new Mutex(true, mutexName, out bool first);
        if (!first)
        {
            if (!headless) MessageBox.Show("Treecko Remote is already running. Look for its icon in the notification area.", "Treecko Remote");
            return 1;
        }

        // Clean shutdown on request from "TreeckoRemote.Agent.exe --stop" (used by stop.bat).
        // Created before the slow startup work, and it stays signaled until a listener is
        // registered, so a request made while the agent is still starting is not lost.
        using var stopSignal = new EventWaitHandle(false, EventResetMode.AutoReset, stopName);

        using var fileLogs = new FileLoggerProvider(paths.Logs);
        var monitors = new MonitorService();
        var injector = new SendInputInjector(monitors);
        using var host = AgentHost.Create(paths, monitors, injector,
            (m, i, log) => { var a = new WindowsDesktopAutomation(m, i, log); return (a, a); },
            new DpapiSecretStore(paths.Secrets), fileLogs: fileLogs);
        var log = host.LoggerFactory.CreateLogger("Agent");
        var automation = (WindowsDesktopAutomation)host.Executor;
        host.SetAiMonitor = id => automation.DefaultMonitorId = id;

        var probe = EncoderFactory.Probe(msg => log.LogWarning("{Message}", msg));
        host.Encoders = new EncoderCapabilities(probe.H264, probe.H264Implementation, probe.Vp8);
        log.LogInformation("Encoders: H.264 {H264} ({Impl}), VP8 {Vp8}", probe.H264, probe.H264Implementation, probe.Vp8);

        var settings = host.Settings.Current;
        int port = int.TryParse(Arg("--port"), out var p) ? p : settings.Port;
        string url = $"http://{settings.BindAddress}:{port}";
        string webRoot = Arg("--web-root") ?? Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var options = new AgentServerOptions { Urls = url, WebRoot = webRoot, LanPort = settings.LocalNetwork.Port };

        // Same-Wi-Fi HTTPS endpoint. It always listens; the "Same Wi-Fi" setting decides at
        // request time whether it serves, so the tray can switch it without a restart.
        try { options.LanCertificate = LanCertificate.LoadOrCreate(host.Secrets, settings.DesktopName); }
        catch (Exception ex) { log.LogError(ex, "Could not create the same-Wi-Fi certificate; that mode is off."); }

        WebApplication? app = null;
        try
        {
            try
            {
                app = AgentServer.Build(host, options);
                app.StartAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex) when (options.LanCertificate is not null)
            {
                // Usually the same-Wi-Fi port is taken. Keep the local endpoint working without it.
                log.LogError(ex, "Could not listen on the same-Wi-Fi port {Port}; starting without it.", options.LanPort);
                if (app is not null) app.DisposeAsync().AsTask().GetAwaiter().GetResult();
                options.LanCertificate = null;
                app = AgentServer.Build(host, options);
                app.StartAsync().GetAwaiter().GetResult();
            }
            if (options.LanCertificate is not null)
            {
                host.Lan = new LanEndpoint(options.LanPort, LanCertificate.FingerprintOf(options.LanCertificate));
                log.LogInformation("Same-Wi-Fi HTTPS on port {Port}, certificate {Fingerprint}", options.LanPort, host.Lan.Fingerprint);
            }
        }
        catch (Exception ex)
        {
            log.LogCritical(ex, "Could not start the server on {Url}", url);
            var msg = $"Could not start the server on {url}:\n{ex.Message}\n\nIs another program using port {port}? Change the port in settings.json.";
            if (headless) Console.Error.WriteLine(msg); else MessageBox.Show(msg, "Treecko Remote", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }
        log.LogInformation("Treecko Remote agent listening on {Url}; web root {WebRoot}", url, Directory.Exists(webRoot) ? webRoot : "(none)");

#if DEBUG
        // Development only, compiled out of Release builds: lets automated end-to-end tests pair
        // without a person clicking Approve in the tray. Never use it on a PC reachable by others.
        if (args.Contains("--dev-auto-approve-pairing"))
        {
            log.LogWarning("DEV MODE: pairing requests are approved automatically.");
            Console.WriteLine("WARNING: --dev-auto-approve-pairing is on. Any client that reaches this agent can pair.");
            host.Pairing.RequestCreated += r => Task.Run(() => host.Pairing.Approve(r.Id));
        }
#endif

        RegisteredWaitHandle? stopWait = null;
        void ListenForStop(Action exit) => stopWait = ThreadPool.RegisterWaitForSingleObject(stopSignal, (_, _) =>
        {
            log.LogInformation("Stop requested by another process.");
            exit();
        }, null, Timeout.Infinite, executeOnlyOnce: true);

        // Session watchdog: heartbeats and token expiry.
        using var watchdog = new System.Threading.Timer(_ => host.Sessions.CheckTimeouts(), null, 2000, 2000);

        try
        {
            if (headless)
            {
                Console.WriteLine($"Treecko Remote agent listening on {url} (Ctrl+C to stop).");
                if (!Directory.Exists(webRoot)) Console.WriteLine("Note: no mobile app files found at " + webRoot);
                using var stop = new ManualResetEventSlim();
                ListenForStop(stop.Set);
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); };
                stop.Wait();
            }
            else
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var tray = new TrayApplication(host, url);
                ListenForStop(tray.RequestExit);
                Application.Run(tray);
            }
        }
        finally
        {
            // Never hang on exit: a half-open phone connection (common right after a Wi-Fi switch)
            // or a stuck capture must not keep the process alive. Input is released first.
            var exitWatchdog = new Thread(() =>
            {
                Thread.Sleep(TimeSpan.FromSeconds(10));
                log.LogWarning("Shutdown took longer than 10 s; exiting now.");
                Environment.Exit(0);
            }) { IsBackground = true, Name = "exit watchdog" };
            exitWatchdog.Start();
            stopWait?.Unregister(null);
            host.Sessions.EndAll("The agent is shutting down.");
            using (var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            {
                try { app!.StopAsync(stopTimeout.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { log.LogWarning("Server stop timed out; closing open connections."); }
            }
            app!.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        return 0;
    }

    /// <summary>Signals a running agent to exit cleanly and waits for it to release its single-instance mutex.</summary>
    private static int RequestStop(string mutexName, string stopName)
    {
        if (!EventWaitHandle.TryOpenExisting(stopName, out var signal)) { Console.WriteLine("Treecko Remote is not running."); return 3; }
        using (signal) signal.Set();
        if (!Mutex.TryOpenExisting(mutexName, out var running)) { Console.WriteLine("Treecko Remote stopped."); return 0; }
        using (running)
        {
            bool stopped;
            try { stopped = running.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { stopped = true; } // the agent exited; that is what we wanted
            if (stopped) { running.ReleaseMutex(); Console.WriteLine("Treecko Remote stopped."); return 0; }
        }
        Console.WriteLine("Treecko Remote did not stop within 15 seconds.");
        return 4;
    }
}
