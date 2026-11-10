using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.Json;
using Microsoft.Win32;
using TreeckoRemote.Agent.Server;
using TreeckoRemote.Agent.Services;
using TreeckoRemote.Core.Ai;
using TreeckoRemote.Core.Contracts;
using TreeckoRemote.Core.Security;
using TreeckoRemote.Core.Sessions;

namespace TreeckoRemote.Agent.Tray;

/// <summary>
/// Tray icon and windows. Icon colour: green = ready, red = someone is in control,
/// grey = remote access off. While a session is active a banner stays on top of the
/// desktop so anyone at the PC can see it and disconnect.
/// </summary>
public sealed class TrayApplication : ApplicationContext
{
    private readonly AgentHost _host;
    private readonly string _localUrl;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _status = new() { Enabled = false };
    private readonly ToolStripMenuItem _device = new() { Enabled = false };
    private readonly ToolStripMenuItem _enabled = new("Remote access enabled") { CheckOnClick = true };
    private readonly ToolStripMenuItem _disconnect = new("Disconnect session");
    private readonly Control _ui = new();
    private readonly Icon _green = MakeIcon(Color.FromArgb(46, 160, 67));
    private readonly Icon _red = MakeIcon(Color.FromArgb(218, 54, 51));
    private readonly Icon _grey = MakeIcon(Color.Gray);
    private SessionBanner? _banner;

    public TrayApplication(AgentHost host, string localUrl)
    {
        _host = host;
        _localUrl = localUrl;
        _ui.CreateControl(); // owns the UI thread for BeginInvoke from server threads

        var menu = new ContextMenuStrip();
        menu.Items.Add(_status);
        menu.Items.Add(_device);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Connect a phone (same Wi-Fi)…", null, (_, _) => Show(() => new LanConnectForm(_host)));
        menu.Items.Add(_enabled);
        menu.Items.Add(_disconnect);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Paired devices…", null, (_, _) => Show(() => new DevicesForm(_host)));
        menu.Items.Add("Settings…", null, (_, _) => Show(() => new SettingsForm(_host)));
        menu.Items.Add("Diagnostics…", null, (_, _) => Show(() => new DiagnosticsForm(_host, _localUrl)));
        menu.Items.Add("Open data folder", null, (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_host.Paths.Root}\"") { UseShellExecute = true }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        _enabled.Checked = host.Sessions.RemoteAccessEnabled;
        _enabled.CheckedChanged += (_, _) => _host.Sessions.RemoteAccessEnabled = _enabled.Checked;
        _disconnect.Click += (_, _) => _host.Sessions.EndAll("Disconnected from the PC.");

        _icon = new NotifyIcon { ContextMenuStrip = menu, Visible = true, Text = "Treecko Remote" };
        _icon.DoubleClick += (_, _) => Show(() => new LanConnectForm(_host));

        host.Pairing.RequestCreated += r => OnUi(() => ShowPairing(r));
        host.Sessions.SessionStarted += s => OnUi(() => SessionChanged(s, null));
        host.Sessions.SessionEnded += (s, reason) => OnUi(() => SessionChanged(null, reason));
        host.Sessions.RemoteAccessChanged += on => OnUi(() => { _enabled.Checked = on; Refresh(); });
        host.Executions.Updated += snap => { if (snap.State == ExecutionState.AwaitingConfirmation && snap.Source != ExecutionOrigin.Mobile) OnUi(() => ShowConfirm(snap)); };
        Refresh();
        _icon.ShowBalloonTip(3000, "Treecko Remote", $"Agent running on {_localUrl}. Use Tailscale Serve to reach it from your phone.", ToolTipIcon.Info);
    }

    private void OnUi(Action a)
    {
        if (_ui.IsDisposed) return;
        try { _ui.BeginInvoke(a); } catch (InvalidOperationException) { }
    }

    private readonly Dictionary<Type, Form> _open = new();

    private void Show<T>(Func<T> create) where T : Form
    {
        if (_open.TryGetValue(typeof(T), out var f) && !f.IsDisposed) { f.Activate(); return; }
        var form = create();
        form.FormClosed += (_, _) => _open.Remove(typeof(T));
        _open[typeof(T)] = form;
        form.Show();
        form.Activate();
    }

    private void Refresh()
    {
        var active = _host.Sessions.Active;
        bool on = _host.Sessions.RemoteAccessEnabled;
        _status.Text = !on ? "Remote access is off" : active is null ? "Ready – no one connected" : "Remote session active";
        _device.Text = active is null ? $"Listening on {_localUrl}" : $"Controlled by {active.DeviceName}";
        _disconnect.Enabled = active is not null;
        _icon.Icon = !on ? _grey : active is null ? _green : _red;
        _icon.Text = Truncate("Treecko Remote – " + _status.Text, 63);
    }

    private void SessionChanged(ControlSession? started, string? endReason)
    {
        Refresh();
        if (started is not null)
        {
            _banner?.Close();
            _banner = new SessionBanner(started.DeviceName, () => _host.Sessions.End(started, "Disconnected from the PC."));
            _banner.Show();
            _icon.ShowBalloonTip(4000, "Remote session started", $"{started.DeviceName} is now controlling this PC.", ToolTipIcon.Warning);
        }
        else
        {
            _banner?.Close();
            _banner = null;
            if (endReason is not null) _icon.ShowBalloonTip(2500, "Remote session ended", endReason, ToolTipIcon.Info);
        }
    }

    private void ShowPairing(PairingRequest r)
    {
        using var dlg = new PairingDialog(r);
        var result = dlg.ShowDialog();
        try
        {
            if (result == DialogResult.Yes)
            {
                var device = _host.Pairing.Approve(r.Id);
                _icon.ShowBalloonTip(3000, "Device paired", $"{device.Name} can now connect.", ToolTipIcon.Info);
            }
            else _host.Pairing.Reject(r.Id);
        }
        catch (PairingException ex)
        {
            MessageBox.Show(ex.Message, "Treecko Remote", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private readonly HashSet<string> _confirming = new();

    private void ShowConfirm(ExecutionSnapshot snap)
    {
        if (!_confirming.Add(snap.Id + snap.Steps.Count)) return;
        var text = $"Treecko asks to run on this PC:\n\n\"{snap.Instruction}\"\n\nSteps:\n" +
                   string.Join("\n", snap.Steps.Where(s => s.State == StepState.Pending).Select(s => $"  {s.Index + 1}. {s.ActionType} {s.Summary}")) +
                   (snap.ConfirmationReasons.Count > 0 ? "\n\nWhy you are asked:\n  " + string.Join("\n  ", snap.ConfirmationReasons) : "") +
                   "\n\nAllow it?";
        var r = MessageBox.Show(text, "Treecko Remote – approve AI actions", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2, MessageBoxOptions.DefaultDesktopOnly);
        _host.Executions.Confirm(snap.Id, r == DialogResult.Yes, "tray");
    }

    /// <summary>Exits the tray app from any thread (used by the --stop signal).</summary>
    public void RequestExit() => _ui.BeginInvoke(ExitThread);

    protected override void ExitThreadCore()
    {
        _banner?.Close();
        _icon.Visible = false;
        _icon.Dispose();
        base.ExitThreadCore();
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    private static Icon MakeIcon(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var monitor = new SolidBrush(Color.FromArgb(240, 240, 240));
            using var pen = new Pen(Color.FromArgb(60, 60, 60), 2);
            g.FillRectangle(monitor, 2, 4, 28, 19);
            g.DrawRectangle(pen, 2, 4, 28, 19);
            g.FillRectangle(Brushes.DimGray, 12, 24, 8, 3);
            g.FillRectangle(Brushes.DimGray, 8, 27, 16, 2);
            using var dot = new SolidBrush(color);
            g.FillEllipse(dot, 17, 13, 14, 14);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    public static void SetStartWithWindows(bool enabled, string exePath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
        if (key is null) return;
        if (enabled) key.SetValue("TreeckoRemote", $"\"{exePath}\"");
        else key.DeleteValue("TreeckoRemote", throwOnMissingValue: false);
    }
}

/// <summary>Topmost strip at the top of the primary screen while someone is in control.</summary>
public sealed class SessionBanner : Form
{
    public SessionBanner(string deviceName, Action disconnect)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(180, 30, 30);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        var label = new Label { Text = $"●  Remote control active – {deviceName}", AutoSize = true, Location = new Point(12, 8) };
        var button = new Button { Text = "Disconnect", AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(140, 20, 20) };
        button.FlatAppearance.BorderColor = Color.White;
        button.Click += (_, _) => disconnect();
        Controls.Add(label);
        Controls.Add(button);
        Load += (_, _) =>
        {
            int width = label.PreferredWidth + button.PreferredSize.Width + 40;
            Size = new Size(width, 36);
            button.Location = new Point(width - button.PreferredSize.Width - 8, 4);
            var screen = Screen.PrimaryScreen!.WorkingArea;
            Location = new Point(screen.Left + (screen.Width - width) / 2, screen.Top);
        };
    }

    // Do not steal focus from the app the phone is driving.
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x00000080 /* WS_EX_TOOLWINDOW */ | 0x00000008 /* WS_EX_TOPMOST */;
            return cp;
        }
    }
}

public sealed class PairingDialog : Form
{
    public PairingDialog(PairingRequest r)
    {
        Text = "Treecko Remote – pair a device";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        Font = new Font("Segoe UI", 10f);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        layout.Controls.Add(new Label { Text = $"“{r.DeviceName}” wants to control this PC.", AutoSize = true, Font = new Font("Segoe UI", 11f, FontStyle.Bold) });
        layout.Controls.Add(new Label { Text = "Approve only if the phone shows this code:", AutoSize = true, Margin = new Padding(0, 12, 0, 0) });
        layout.Controls.Add(new Label { Text = r.Code[..3] + " " + r.Code[3..], AutoSize = true, Font = new Font("Consolas", 28f, FontStyle.Bold), Margin = new Padding(0, 4, 0, 8) });
        layout.Controls.Add(new Label { Text = "An approved device can see your screen and use your mouse and keyboard\nwhenever remote access is on. You can revoke it later under Paired devices.", AutoSize = true });
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        var reject = new Button { Text = "Reject", DialogResult = DialogResult.No, AutoSize = true };
        var approve = new Button { Text = "Approve", DialogResult = DialogResult.Yes, AutoSize = true };
        buttons.Controls.Add(reject);
        buttons.Controls.Add(approve);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        CancelButton = reject;
        // Expire the dialog with the request so a stale approval cannot happen.
        var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += (_, _) => { if (DateTimeOffset.UtcNow > r.ExpiresAt) { timer.Stop(); DialogResult = DialogResult.No; } };
        timer.Start();
        FormClosed += (_, _) => timer.Dispose();
    }
}

public sealed class DevicesForm : Form
{
    private readonly AgentHost _host;
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill };

    public DevicesForm(AgentHost host)
    {
        _host = host;
        Text = "Treecko Remote – paired devices";
        Size = new Size(640, 360);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);
        _list.Columns.Add("Device", 200);
        _list.Columns.Add("Paired", 150);
        _list.Columns.Add("Last seen", 150);
        _list.Columns.Add("Id", 120);
        var revoke = new Button { Text = "Revoke selected", Dock = DockStyle.Bottom, Height = 36 };
        revoke.Click += (_, _) =>
        {
            if (_list.SelectedItems.Count == 0) return;
            var id = (string)_list.SelectedItems[0].Tag!;
            if (MessageBox.Show("Revoke this device? It will be disconnected and must pair again.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            {
                _host.RevokeDevice(id);
                Reload();
            }
        };
        Controls.Add(_list);
        Controls.Add(revoke);
        Reload();
    }

    private void Reload()
    {
        _list.Items.Clear();
        foreach (var d in _host.Store.ListDevices())
        {
            var item = new ListViewItem([d.Name, d.CreatedAt.LocalDateTime.ToString("g"), d.LastSeenAt?.LocalDateTime.ToString("g") ?? "never", d.Id]) { Tag = d.Id };
            _list.Items.Add(item);
        }
    }
}

public sealed class SettingsForm : Form
{
    public SettingsForm(AgentHost host)
    {
        Text = "Treecko Remote – settings";
        Size = new Size(620, 700);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);
        var working = SettingsStore.Clone(host.Settings.Current);
        var grid = new PropertyGrid { Dock = DockStyle.Fill, SelectedObject = working, PropertySort = PropertySort.Categorized };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
        var save = new Button { Text = "Save", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true };
        var secret = new Button { Text = "New Treecko secret…", AutoSize = true };
        save.Click += (_, _) =>
        {
            var errors = working.Ai.Validate();
            if (errors.Count > 0) { MessageBox.Show(string.Join("\n", errors), Text); return; }
            bool restart = working.Port != host.Settings.Current.Port || working.BindAddress != host.Settings.Current.BindAddress;
            host.Settings.Replace(working);
            TrayApplication.SetStartWithWindows(working.StartWithWindows, Environment.ProcessPath!);
            host.Audit.Write("settings.changed", detail: "from tray");
            if (restart) MessageBox.Show("Restart the agent to use the new port or bind address.", Text);
            Close();
        };
        cancel.Click += (_, _) => Close();
        secret.Click += (_, _) =>
        {
            var value = RandomIds.New(32);
            host.Secrets.Set(SecretNames.TreeckoSharedSecret, value);
            host.Audit.Write("treecko.secret.rotated");
            Clipboard.SetText(value);
            MessageBox.Show("A new Treecko shared secret was generated and copied to the clipboard.\n\n" +
                            "Paste it into your Treecko configuration now. It is stored encrypted on this PC and will not be shown again.", Text);
        };
        bottom.Controls.Add(save);
        bottom.Controls.Add(cancel);
        bottom.Controls.Add(secret);
        Controls.Add(grid);
        Controls.Add(bottom);
    }
}

public sealed class DiagnosticsForm : Form
{
    private readonly AgentHost _host;
    private readonly string _url;
    private readonly TextBox _text = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f), WordWrap = false };

    public DiagnosticsForm(AgentHost host, string url)
    {
        _host = host;
        _url = url;
        Text = "Treecko Remote – diagnostics";
        Size = new Size(860, 640);
        StartPosition = FormStartPosition.CenterScreen;
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, FlowDirection = FlowDirection.RightToLeft };
        var refresh = new Button { Text = "Refresh", AutoSize = true };
        var copy = new Button { Text = "Copy", AutoSize = true };
        refresh.Click += (_, _) => Reload();
        copy.Click += (_, _) => Clipboard.SetText(_text.Text);
        bottom.Controls.Add(refresh);
        bottom.Controls.Add(copy);
        Controls.Add(_text);
        Controls.Add(bottom);
        Reload();
    }

    private void Reload()
    {
        var diag = AgentServer.Diagnostics(_host, includeLogs: true);
        var json = JsonSerializer.Serialize(diag, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true });
        _text.Text = $"Local URL: {_url}\r\nData folder: {_host.Paths.Root}\r\n\r\n" + json.Replace("\n", "\r\n");
    }
}
