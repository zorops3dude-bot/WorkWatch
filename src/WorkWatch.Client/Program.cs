using System.Net.Http.Headers;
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

        if (!File.Exists(configPath))
        {
            MessageBox.Show(
                "WorkWatch is not configured yet. Create this file and add your server URL and device token:\n\n" +
                configPath,
                "WorkWatch setup",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ClientSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize<ClientSettings>(
                File.ReadAllText(configPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not read WorkWatch settings: " + ex.Message,
                "WorkWatch", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (settings is null ||
            !Uri.TryCreate(settings.ServerUrl, UriKind.Absolute, out var serverUri) ||
            (serverUri.Scheme != Uri.UriSchemeHttps && serverUri.Host != "127.0.0.1" && serverUri.Host != "localhost") ||
            string.IsNullOrWhiteSpace(settings.DeviceToken))
        {
            MessageBox.Show(
                "Settings are invalid. Use an HTTPS server URL (or localhost for testing) and a device token.",
                "WorkWatch", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        Application.Run(new TrayStatusForm(serverUri, settings.DeviceToken));
    }
}

internal sealed record ClientSettings(string ServerUrl, string DeviceToken);

internal sealed class TrayStatusForm : Form
{
    private readonly Uri _serverUri;
    private readonly string _deviceToken;
    private readonly HttpClient _http = new();
    private readonly NotifyIcon _trayIcon;
    private readonly Label _statusLabel;
    private readonly System.Windows.Forms.Timer _heartbeatTimer;
    private bool _checking;

    public TrayStatusForm(Uri serverUri, string deviceToken)
    {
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
        _heartbeatTimer.Tick += async (_, _) => await SendHeartbeatAsync();
        Shown += async (_, _) =>
        {
            await SendHeartbeatAsync();
            _heartbeatTimer.Start();
        };
        FormClosed += (_, _) =>
        {
            _heartbeatTimer.Stop();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _http.Dispose();
        };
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
