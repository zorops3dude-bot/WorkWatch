using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace WorkWatch.Server.Security;

public sealed class TvDiscoveryService
{
    public const int Port = 5081;
    private const string RequestText = "WORKWATCH_DISCOVER_V1";
    private readonly string _httpsUrl;
    private readonly ILogger<TvDiscoveryService> _logger;

    public TvDiscoveryService(string dnsName, ILogger<TvDiscoveryService> logger)
    {
        if (string.IsNullOrWhiteSpace(dnsName) ||
            !Uri.TryCreate($"https://{dnsName}:5080/", UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("A valid HTTPS discovery host name is required.", nameof(dnsName));
        _httpsUrl = endpoint.GetLeftPart(UriPartial.Authority);
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, Port));
        _logger.LogInformation("WorkWatch TV discovery is listening on UDP {Port} (LAN HTTPS mode).", Port);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var packet = await udp.ReceiveAsync(cancellationToken);
                if (!string.Equals(Encoding.UTF8.GetString(packet.Buffer), RequestText, StringComparison.Ordinal))
                    continue;
                var response = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    service = "workwatch-tv",
                    version = 1,
                    httpsUrl = _httpsUrl,
                    serverName = Environment.MachineName
                });
                await udp.SendAsync(response, packet.RemoteEndPoint, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (SocketException exception)
            {
                _logger.LogWarning(exception, "WorkWatch TV discovery socket error.");
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
        }
    }
}
