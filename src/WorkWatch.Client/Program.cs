using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security;
using System.Text;
using System.Text.Json;

namespace WorkWatch.Client;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var configPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "WorkWatch",
            "client.json");

        ClientSettings? settings = null;
        if (File.Exists(configPath))
        {
            try
            {
                var stored = JsonSerializer.Deserialize<StoredClientSettings>(
                    File.ReadAllText(configPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                if (stored is not null && !string.IsNullOrWhiteSpace(stored.ProtectedDeviceToken))
                {
                    settings = new ClientSettings(stored.ServerUrl, UnprotectToken(stored.ProtectedDeviceToken));
                }
                else if (stored is not null && !string.IsNullOrWhiteSpace(stored.DeviceToken))
                {
                    // Migrate older development settings that stored the token as plain text.
                    settings = new ClientSettings(stored.ServerUrl, stored.DeviceToken);
                    SaveSettings(configPath, settings);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not read or decrypt WorkWatch settings: " + ex.Message,
                    "WorkWatch", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        if (settings is null)
        {
            using var setup = new SetupForm();
            if (setup.ShowDialog() != DialogResult.OK || setup.Settings is null)
                return;
            settings = setup.Settings;
            SaveSettings(configPath, settings);
        }

        if (!Uri.TryCreate(settings.ServerUrl, UriKind.Absolute, out var serverUri) ||
            (serverUri.Scheme != Uri.UriSchemeHttps && serverUri.Host != "127.0.0.1" && serverUri.Host != "localhost") ||
            string.IsNullOrWhiteSpace(settings.DeviceToken))
        {
            MessageBox.Show(
                "Settings are invalid. Use an HTTPS server URL (or localhost for testing) and a device token. Delete or correct " + configPath + " to set it up again.",
                "WorkWatch", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        Application.Run(new TrayStatusForm(serverUri, settings.DeviceToken, configPath));
    }

    internal static void SaveSettings(string configPath, ClientSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        var protectedToken = ProtectToken(settings.DeviceToken);
        var stored = new StoredClientSettings(settings.ServerUrl, protectedToken);
        File.WriteAllText(configPath, JsonSerializer.Serialize(stored, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string ProtectToken(string token)
    {
        var bytes = Encoding.UTF8.GetBytes(token);
        var protectedBytes = ProtectedData.Protect(bytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    private static string UnprotectToken(string protectedToken)
    {
        var protectedBytes = Convert.FromBase64String(protectedToken);
        var bytes = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }
}

internal sealed record ClientSettings(string ServerUrl, string DeviceToken);
internal sealed record StoredClientSettings(string ServerUrl, string? ProtectedDeviceToken, string? DeviceToken = null);

internal sealed class SetupForm : Form
{
    private readonly TextBox _server = new() { Left = 18, Top = 48, Width = 420, Text = "http://127.0.0.1:5080/" };
    private readonly TextBox _token = new() { Left = 18, Top = 112, Width = 420, UseSystemPasswordChar = true };
    private readonly Label _error = new() { Left = 18, Top = 202, Width = 420, Height = 38, ForeColor = Color.Firebrick };
    public ClientSettings? Settings { get; private set; }

    public SetupForm(ClientSettings? existingSettings = null)
    {
        if (existingSettings is not null)
        {
            _server.Text = existingSettings.ServerUrl;
            _token.Text = existingSettings.DeviceToken;
        }
        Text = "WorkWatch first-time setup";
        Width = 480;
        Height = 345;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        Controls.Add(new Label { Left = 18, Top = 15, Width = 420, Height = 28, Text = "WorkWatch setup — configure this authorised device." });
        Controls.Add(new Label { Left = 18, Top = 32, Width = 420, Height = 18, Text = "Server URL" });
        Controls.Add(_server);
        Controls.Add(new Label { Left = 18, Top = 88, Width = 420, Height = 18, Text = "One-time registered device token" });
        Controls.Add(_token);
        Controls.Add(new Label { Left = 18, Top = 155, Width = 420, Height = 66, Text = "This visible client sends device check-ins. Screen sharing happens only after you approve a request. It is view-only, visibly indicated, not recorded, and you can stop it at any time. Use HTTPS for a secured server." });
        _error.Top = 226;
        Controls.Add(_error);

        var save = new Button { Text = "Save and start WorkWatch", Left = 18, Top = 274, Width = 220, Height = 30 };
        save.Click += (_, _) => SaveSettings();
        Controls.Add(save);
        var cancel = new Button { Text = "Cancel", Left = 250, Top = 274, Width = 90, Height = 30, DialogResult = DialogResult.Cancel };
        Controls.Add(cancel);
        AcceptButton = save;
        CancelButton = cancel;
    }

    private void SaveSettings()
    {
        var url = _server.Text.Trim();
        var token = _token.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Host != "127.0.0.1" && uri.Host != "localhost"))
        {
            _error.Text = "Use HTTPS, or localhost for same-PC testing.";
            return;
        }
        if (string.IsNullOrWhiteSpace(token))
        {
            _error.Text = "Paste the device token from the registration step.";
            return;
        }
        Settings = new ClientSettings(uri.ToString().TrimEnd('/') + "/", token);
        DialogResult = DialogResult.OK;
        Close();
    }
}

internal sealed class TrayStatusForm : Form
{
    private Uri _serverUri;
    private string _deviceToken;
    private readonly string _configPath;
    private readonly HttpClient _http = new();
    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _stopSharingItem;
    private readonly Label _statusLabel;
    private readonly System.Windows.Forms.Timer _heartbeatTimer;
    private bool _checking;
    private ScreenShareService _screenShareService;

    public TrayStatusForm(Uri serverUri, string deviceToken, string configPath)
    {
        _configPath = configPath;
        _serverUri = new Uri(serverUri.ToString().TrimEnd('/') + "/");
        _deviceToken = deviceToken;

        Text = "WorkWatch";
        Width = 390;
        Height = 170;
        StartPosition = FormStartPosition.CenterScreen;

        _statusLabel = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Text = "WorkWatch is starting...",
            Padding = new Padding(16)
        };
        Controls.Add(_statusLabel);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open WorkWatch", null, (_, _) => ShowWindow());
        menu.Items.Add("Check connection now", null, async (_, _) => await SendHeartbeatAsync());
        menu.Items.Add("Reconfigure this device...", null, (_, _) => ReconfigureDevice());
        _stopSharingItem = new ToolStripMenuItem("Stop screen sharing") { Enabled = false };
        _stopSharingItem.Click += (_, _) => _screenShareService.Stop();
        menu.Items.Add(_stopSharingItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit WorkWatch", null, (_, _) => Close());

        _trayIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "WorkWatch - starting",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowWindow();

        _heartbeatTimer = new System.Windows.Forms.Timer { Interval = 15_000 };
        _screenShareService = new ScreenShareService(_serverUri, _deviceToken, _http, this, SetStatus, SetSharing);
        _heartbeatTimer.Tick += async (_, _) => await SendHeartbeatAsync();
        Shown += async (_, _) =>
        {
            await SendHeartbeatAsync();
            _heartbeatTimer.Start();
            _screenShareService.Start();
        };
        FormClosed += (_, _) =>
        {
            _heartbeatTimer.Stop();
            _screenShareService.Dispose();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _http.Dispose();
        };
    }

    private void ReconfigureDevice()
    {
        using var setup = new SetupForm(new ClientSettings(_serverUri.ToString(), _deviceToken));
        setup.Text = "WorkWatch device configuration";
        if (setup.ShowDialog(this) != DialogResult.OK || setup.Settings is null)
            return;

        try
        {
            Program.SaveSettings(_configPath, setup.Settings);
            _serverUri = new Uri(setup.Settings.ServerUrl.TrimEnd('/') + "/");
            _deviceToken = setup.Settings.DeviceToken;

            // Recreate the screen-sharing poller so it uses the newly saved
            // server URL and device token after reconfiguration or token rotation.
            _screenShareService.Dispose();
            _screenShareService = new ScreenShareService(_serverUri, _deviceToken, _http, this, SetStatus, SetSharing);
            _screenShareService.Start();

            SetStatus("Configuration saved — checking connection...", false);
            _ = SendHeartbeatAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not save WorkWatch configuration: " + ex.Message,
                "WorkWatch", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void SetSharing(bool active)
    {
        if (IsDisposed) return;
        _stopSharingItem.Enabled = active;
        _trayIcon.Icon = active ? SystemIcons.Warning : SystemIcons.Application;
        _trayIcon.Text = active ? "WorkWatch - SCREEN SHARING ACTIVE" : "WorkWatch - connected";
    }

    private void ShowWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private async Task SendHeartbeatAsync()
    {
        if (_checking) return;
        _checking = true;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_serverUri, "api/heartbeat"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _deviceToken);
            using var response = await _http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException("Server returned " + (int)response.StatusCode);

            SetStatus("Connected — last check-in: " + DateTime.Now.ToString("HH:mm:ss"), true);
        }
        catch (Exception ex)
        {
            SetStatus("Not connected — " + ex.Message, false);
        }
        finally
        {
            _checking = false;
        }
    }

    private void SetStatus(string message, bool connected)
    {
        if (IsDisposed) return;
        _statusLabel.Text = message;
        _trayIcon.Text = connected ? "WorkWatch - connected" : "WorkWatch - not connected";
    }
}
