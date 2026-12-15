using System.Drawing;
using System.Drawing.Imaging;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace WorkWatch.Client;

internal sealed class ScreenShareService : IDisposable
{
    private readonly Uri _serverUri;
    private readonly string _deviceToken;
    private readonly HttpClient _http;
    private readonly Form _owner;
    private readonly Action<string, bool> _setStatus;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 3_000 };
    private readonly HashSet<string> _handled = new(StringComparer.Ordinal);
    private CancellationTokenSource? _active;
    private bool _polling;

    public ScreenShareService(Uri serverUri, string deviceToken, HttpClient http,
        Form owner, Action<string, bool> setStatus)
    {
        _serverUri = serverUri;
        _deviceToken = deviceToken;
        _http = http;
        _owner = owner;
        _setStatus = setStatus;
        _timer.Tick += async (_, _) => await PollAsync();
    }

    public void Start() => _timer.Start();
    public void Stop() => _active?.Cancel();

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
        Stop();
    }

    private async Task PollAsync()
    {
        if (_polling || _active is not null || _owner.IsDisposed) return;
        _polling = true;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                new Uri(_serverUri, "api/screen-share/device/pending"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _deviceToken);
            using var response = await _http.SendAsync(request);
            if (response.StatusCode == System.Net.HttpStatusCode.NoContent || !response.IsSuccessStatusCode)
                return;

            var pending = await response.Content.ReadFromJsonAsync<PendingScreenShare>();
            if (pending is null || !_handled.Add(pending.SessionId)) return;

            var answer = MessageBox.Show(_owner,
                "An administrator is requesting to view this laptop's screen.\r\n\r\n" +
                "If you choose Yes, your screen will be visible to that administrator. " +
                "This is view-only: no keyboard or mouse control is provided and no recording is made. " +
                "A visible indicator will remain on screen, and you can stop sharing at any time.\r\n\r\n" +
                "Do you approve this screen-sharing session?",
                "WorkWatch - screen-sharing request",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);

            using var decision = new HttpRequestMessage(HttpMethod.Post,
                new Uri(_serverUri, "api/screen-share/device/sessions/" +
                    Uri.EscapeDataString(pending.SessionId) + "/decision"));
            decision.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _deviceToken);
            decision.Content = JsonContent.Create(new
            {
                accept = answer == DialogResult.Yes,
                sessionToken = pending.SessionToken
            });
            using var decisionResponse = await _http.SendAsync(decision);
            if (answer != DialogResult.Yes || !decisionResponse.IsSuccessStatusCode) return;

            using var cancellation = new CancellationTokenSource();
            _active = cancellation;
            await StreamAsync(pending, cancellation.Token);
        }
        catch (Exception ex)
        {
            if (!_owner.IsDisposed) _setStatus("Screen-sharing request error: " + ex.Message, false);
        }
        finally
        {
            _active = null;
            _polling = false;
        }
    }

    private async Task StreamAsync(PendingScreenShare pending, CancellationToken cancellationToken)
    {
        using var indicator = new ScreenShareIndicatorForm();
        indicator.StopRequested += Stop;
        indicator.Show(_owner);
        _setStatus("Screen sharing active — the user has approved viewing.", true);
        var nextStatusCheck = DateTime.UtcNow;

        try
        {
            while (!cancellationToken.IsCancellationRequested && DateTimeOffset.UtcNow < pending.ExpiresUtc)
            {
                if (DateTime.UtcNow >= nextStatusCheck)
                {
                    using var statusRequest = new HttpRequestMessage(HttpMethod.Get,
                        new Uri(_serverUri, "api/screen-share/device/sessions/" +
                            Uri.EscapeDataString(pending.SessionId)));
                    statusRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _deviceToken);
                    using var statusResponse = await _http.SendAsync(statusRequest, cancellationToken);
                    if (!statusResponse.IsSuccessStatusCode) break;
                    var status = await statusResponse.Content.ReadFromJsonAsync<ScreenShareStatus>(
                        cancellationToken: cancellationToken);
                    if (status?.Status != "Active") break;
                    nextStatusCheck = DateTime.UtcNow.AddSeconds(2);
                }

                var jpeg = CapturePrimaryScreenJpeg();
                using var frameRequest = new HttpRequestMessage(HttpMethod.Post,
                    new Uri(_serverUri, "api/screen-share/device/sessions/" +
                        Uri.EscapeDataString(pending.SessionId) + "/frame"));
                frameRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _deviceToken);
                frameRequest.Headers.Add("X-WorkWatch-Screen-Token", pending.SessionToken);
                frameRequest.Content = new ByteArrayContent(jpeg);
                frameRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                using var frameResponse = await _http.SendAsync(frameRequest, cancellationToken);
                if (!frameResponse.IsSuccessStatusCode) break;
                await Task.Delay(1_000, cancellationToken);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_owner.IsDisposed) _setStatus("Screen sharing ended: " + ex.Message, false);
        }
        finally
        {
            try
            {
                using var stopRequest = new HttpRequestMessage(HttpMethod.Post,
                    new Uri(_serverUri, "api/screen-share/device/sessions/" +
                        Uri.EscapeDataString(pending.SessionId) + "/stop"));
                stopRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _deviceToken);
                stopRequest.Headers.Add("X-WorkWatch-Screen-Token", pending.SessionToken);
                using var ignored = await _http.SendAsync(stopRequest);
            }
            catch { }
            indicator.CloseFromController();
            if (!_owner.IsDisposed) _setStatus("Screen sharing ended.", true);
        }
    }

    private static byte[] CapturePrimaryScreenJpeg()
    {
        var bounds = Screen.PrimaryScreen?.Bounds
            ?? throw new InvalidOperationException("The primary display could not be detected.");
        using var captured = new Bitmap(bounds.Width, bounds.Height);
        using (var graphics = Graphics.FromImage(captured))
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);

        var scale = Math.Min(1d, 1280d / bounds.Width);
        var width = Math.Max(1, (int)(bounds.Width * scale));
        var height = Math.Max(1, (int)(bounds.Height * scale));
        using var resized = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(resized))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(captured, 0, 0, width, height);
        }

        var jpeg = ImageCodecInfo.GetImageEncoders().First(codec => codec.MimeType == "image/jpeg");
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 55L);
        using var output = new MemoryStream();
        resized.Save(output, jpeg, parameters);
        return output.ToArray();
    }

    private sealed record PendingScreenShare(string SessionId, string SessionToken, DateTimeOffset ExpiresUtc);
    private sealed record ScreenShareStatus(string Status);
}

internal sealed class ScreenShareIndicatorForm : Form
{
    private bool _stopRaised;
    private bool _closingFromController;
    public event Action? StopRequested;

    public ScreenShareIndicatorForm()
    {
        Text = "WorkWatch - screen sharing active";
        Width = 390;
        Height = 145;
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = true;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1024, 768);
        Location = new Point(Math.Max(area.Left, area.Right - Width - 20),
            Math.Max(area.Top, area.Bottom - Height - 20));
        Controls.Add(new Label
        {
            Left = 14, Top = 12, Width = 345, Height = 48,
            Text = "Your screen is being shared with an authorised administrator.\r\nView-only · Not recorded."
        });
        var stop = new Button { Left = 14, Top = 68, Width = 345, Height = 30, Text = "STOP SCREEN SHARING" };
        stop.Click += (_, _) => { RequestStop(); Close(); };
        Controls.Add(stop);
        FormClosing += (_, _) => { if (!_closingFromController) RequestStop(); };
    }

    private void RequestStop()
    {
        if (_stopRaised) return;
        _stopRaised = true;
        StopRequested?.Invoke();
    }

    public void CloseFromController()
    {
        _closingFromController = true;
        if (!IsDisposed) Close();
    }
}
