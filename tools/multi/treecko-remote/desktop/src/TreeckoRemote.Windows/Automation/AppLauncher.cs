using System.ComponentModel;
using System.Diagnostics;
using TreeckoRemote.Core.Ai;

namespace TreeckoRemote.Windows.Automation;

/// <summary>
/// Starts allowlisted applications with ShellExecute (so App Paths entries like chrome.exe
/// and shell: folders work) and verifies a matching window reaches the foreground.
/// No arguments from the planner are passed through; only the allowlist entry's own.
/// </summary>
public sealed class AppLauncher
{
    private readonly WindowService _windows;

    public AppLauncher(WindowService windows) => _windows = windows;

    public async Task<(bool Started, bool Verified, string Note)> LaunchAsync(AllowedApplication app, CancellationToken ct)
    {
        var before = _windows.ListWindows(200).Select(w => w.Handle).ToHashSet();
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = app.Command,
                Arguments = app.Arguments ?? "",
                UseShellExecute = true,
            });
        }
        catch (Win32Exception ex)
        {
            return (false, false, $"Could not start {app.DisplayName}: {ex.Message}");
        }

        // Verify: a matching window appears (new, or an existing one is activated) and is in front.
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(200, ct).ConfigureAwait(false);
            var match = _windows.ListWindows(200).FirstOrDefault(w => Matches(app, w) && (!before.Contains(w.Handle) || w.IsForeground));
            if (match is null) continue;
            if (!match.IsForeground) _windows.Focus((nint)match.Handle);
            bool fg = _windows.WaitForForeground((nint)match.Handle, 1500);
            return (true, fg, fg ? $"Window \"{match.Title}\" is in the foreground." : $"Window \"{match.Title}\" opened but is not in front.");
        }
        return (true, false, $"{app.DisplayName} was started, but no matching window appeared within 10 seconds.");
    }

    public static bool Matches(AllowedApplication app, WindowSummary w) =>
        app.ProcessNames.Any(p => p.Equals(w.ProcessName, StringComparison.OrdinalIgnoreCase)
                                  && (p != "ApplicationFrameHost" || app.WindowTitles.Any(t => w.Title.Contains(t, StringComparison.OrdinalIgnoreCase))))
        || (app.ProcessNames.Length == 0 && app.WindowTitles.Any(t => w.Title.Contains(t, StringComparison.OrdinalIgnoreCase)))
        || (app.Command.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) && w.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)
            && app.WindowTitles.Any(t => w.Title.Contains(t, StringComparison.OrdinalIgnoreCase)));
}
