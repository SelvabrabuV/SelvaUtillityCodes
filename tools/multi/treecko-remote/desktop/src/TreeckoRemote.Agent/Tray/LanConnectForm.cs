using System.Diagnostics;
using QRCoder;
using TreeckoRemote.Agent.Services;
using TreeckoRemote.Core.Security;

namespace TreeckoRemote.Agent.Tray;

/// <summary>
/// "Connect a phone (same Wi-Fi)": shows a QR code with this PC's local HTTPS address and
/// certificate fingerprint for the Android app, the address to type by hand, and the security
/// code the app shows when the address is typed.
/// </summary>
public sealed class LanConnectForm : Form
{
    private readonly AgentHost _host;
    private readonly PictureBox _qr = new() { Size = new Size(300, 300), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White };
    private readonly ComboBox _addresses = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    private readonly Label _address = new() { AutoSize = true, Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
    private readonly CheckBox _enabled = new() { Text = "Allow phones on this Wi-Fi network to connect", AutoSize = true };
    private readonly Label _publicWarning = Para("", bold: true);
    private readonly Button _makePrivate = new() { Text = "This is my home Wi-Fi: make it Private (needs admin)", AutoSize = true };
    private IReadOnlyList<LanAddress> _found = [];

    public LanConnectForm(AgentHost host)
    {
        _host = host;
        Text = "Treecko Remote – connect a phone (same Wi-Fi)";
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        Font = new Font("Segoe UI", 9.5f);

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Padding = new Padding(16), WrapContents = false, MaximumSize = new Size(420, 0) };
        Controls.Add(layout);

        if (host.Lan is null)
        {
            layout.Controls.Add(Para("Same-Wi-Fi access could not start. The log in the data folder says why (often port "
                + host.Settings.Current.LocalNetwork.Port + " is used by another program).", bold: true));
            return;
        }

        layout.Controls.Add(Para("1. Connect the phone to the same Wi-Fi as this PC.", bold: false));
        layout.Controls.Add(Para("2. In the Treecko Remote app on the phone, tap \"Scan QR code\" and scan this code:", bold: false));
        layout.Controls.Add(_qr);
        layout.Controls.Add(_addresses);
        layout.Controls.Add(Para("Or type this address in the app:", bold: false));
        layout.Controls.Add(_address);
        layout.Controls.Add(Para("When you type the address, the app shows a security code. It must be:", bold: false));
        layout.Controls.Add(new Label
        {
            Text = LocalNetwork.SecurityCode(host.Lan.Fingerprint),
            AutoSize = true,
            Font = new Font("Consolas", 14f, FontStyle.Bold),
        });
        layout.Controls.Add(Para("3. Approve the pairing request that appears on this PC.", bold: false));

        _enabled.Checked = host.Settings.Current.LocalNetwork.Enabled;
        _enabled.CheckedChanged += (_, _) =>
        {
            host.Settings.Update(s => s.LocalNetwork.Enabled = _enabled.Checked);
            host.Audit.Write("lan.access.changed", detail: $"enabled={_enabled.Checked}");
            Reload();
        };
        layout.Controls.Add(_enabled);

        _publicWarning.Visible = _makePrivate.Visible = false;
        _makePrivate.Click += (_, _) =>
        {
            if (SelectedAdapter() is { } adapter && AllowPhones(adapter)) CheckNetworkProfile();
        };
        layout.Controls.Add(_publicWarning);
        layout.Controls.Add(_makePrivate);

        var firewall = new LinkLabel { Text = "Phone cannot connect? Allow Treecko Remote through Windows Firewall", AutoSize = true, MaximumSize = new Size(390, 0) };
        firewall.LinkClicked += (_, _) => AllowPhones(makePrivateAdapter: null);
        layout.Controls.Add(firewall);

        _addresses.SelectedIndexChanged += (_, _) => { ShowSelected(); CheckNetworkProfile(); };
        Reload();
    }

    private void Reload()
    {
        _found = LanAddresses.Find();
        _addresses.Items.Clear();
        foreach (var a in _found) _addresses.Items.Add($"{a.Address}  ({a.Adapter})");
        _addresses.Visible = _found.Count > 1;
        if (_found.Count > 0) _addresses.SelectedIndex = 0;
        else ShowSelected();
        CheckNetworkProfile();
    }

    private void ShowSelected()
    {
        var lan = _host.Lan!;
        _qr.Image?.Dispose();
        _qr.Image = null;
        if (!_enabled.Checked)
        {
            _address.Text = "Turned off";
            return;
        }
        if (_addresses.SelectedIndex < 0 || _addresses.SelectedIndex >= _found.Count)
        {
            _address.Text = "This PC is not connected to a network";
            return;
        }
        var url = _found[_addresses.SelectedIndex].Url(lan.Port);
        _address.Text = url;
        var payload = LocalNetwork.ConnectUri(url, lan.Fingerprint, _host.Settings.Current.DesktopName);
        using var data = QRCodeGenerator.GenerateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(10);
        _qr.Image = Image.FromStream(new MemoryStream(png));
    }

    private string? SelectedAdapter() =>
        _addresses.SelectedIndex >= 0 && _addresses.SelectedIndex < _found.Count ? _found[_addresses.SelectedIndex].Adapter : null;

    /// <summary>
    /// Windows Firewall blocks incoming connections on networks marked Public (the default for a
    /// new Wi-Fi). Show a warning and a fix when the selected adapter's network is Public.
    /// </summary>
    private async void CheckNetworkProfile()
    {
        var adapter = SelectedAdapter();
        if (adapter is null || !_enabled.Checked) { _publicWarning.Visible = _makePrivate.Visible = false; return; }
        var category = await Task.Run(() => NetworkCategory(adapter));
        if (IsDisposed || adapter != SelectedAdapter()) return;
        bool isPublic = string.Equals(category, "Public", StringComparison.OrdinalIgnoreCase);
        _publicWarning.Text = $"Windows treats \"{adapter}\" as a Public network, so Windows Firewall blocks the phone. "
            + "If this is your home Wi-Fi, make it a Private network.";
        _publicWarning.Visible = _makePrivate.Visible = isPublic;
    }

    private static string? NetworkCategory(string adapter)
    {
        try
        {
            var script = "$ProgressPreference = 'SilentlyContinue'; "
                + $"(Get-NetConnectionProfile -InterfaceAlias '{adapter.Replace("'", "''")}' -ErrorAction Stop).NetworkCategory";
            using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {Encode(script)}")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            })!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            return output.Split('\n').Select(l => l.Trim())
                .FirstOrDefault(l => l is "Public" or "Private" or "DomainAuthenticated");
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// With administrator approval: optionally marks the adapter's network Private, and adds an
    /// inbound Windows Firewall rule for this program on Private and Domain networks.
    /// </summary>
    private static bool AllowPhones(string? makePrivateAdapter)
    {
        var exe = Environment.ProcessPath!.Replace("'", "''");
        var script = "$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'\n";
        if (makePrivateAdapter is not null)
            script += $"Set-NetConnectionProfile -InterfaceAlias '{makePrivateAdapter.Replace("'", "''")}' -NetworkCategory Private\n";
        script += "netsh advfirewall firewall delete rule name='Treecko Remote' | Out-Null\n"
                + $"netsh advfirewall firewall add rule name='Treecko Remote' dir=in action=allow program='{exe}' enable=yes profile=private,domain | Out-Null\n"
                + "if ($LASTEXITCODE -ne 0) { exit 1 }\n";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -EncodedCommand {Encode(script)}")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            });
            p?.WaitForExit(30000);
            bool ok = p is { HasExited: true, ExitCode: 0 };
            MessageBox.Show(ok
                    ? "Done. Phones on this network can now reach Treecko Remote."
                    : "Windows did not accept the change. Try again, or set the network to Private in Windows Settings → Network & internet.",
                "Treecko Remote", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            return ok;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // the administrator prompt was declined
        }
    }

    private static string Encode(string script) => Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));

    private static Label Para(string text, bool bold, bool muted = false) => new()
    {
        Text = text,
        AutoSize = true,
        MaximumSize = new Size(390, 0),
        Margin = new Padding(0, 6, 0, 2),
        Font = bold ? new Font("Segoe UI", 9.5f, FontStyle.Bold) : null!,
        ForeColor = muted ? SystemColors.GrayText : SystemColors.ControlText,
    };
}
