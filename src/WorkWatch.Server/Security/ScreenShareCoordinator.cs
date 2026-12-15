using System.Security.Cryptography;
using System.Text;

namespace WorkWatch.Server.Security;

public sealed record ScreenShareSessionView(
    string Id,
    string DeviceId,
    string DeviceName,
    string Status,
    DateTimeOffset RequestedUtc,
    DateTimeOffset ExpiresUtc,
    DateTimeOffset? LastFrameUtc);

public sealed record ScreenShareDeviceRequest(
    string SessionId,
    string SessionToken,
    DateTimeOffset ExpiresUtc);

/// <summary>
/// Holds short-lived, consent-based screen-view sessions and the latest frame in memory only.
/// No frame is written to disk or retained after the session ends.
/// </summary>
public sealed class ScreenShareCoordinator
{
    public const int MaximumFrameBytes = 1_000_000;
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MinimumFrameInterval = TimeSpan.FromMilliseconds(750);
    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);

    public ScreenShareSessionView? Create(
        string deviceId, string deviceName, DateTimeOffset? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceName);
        var issued = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();

        lock (_gate)
        {
            RemoveExpired(issued);
            if (_sessions.Values.Any(session =>
                session.DeviceId == deviceId &&
                (session.Status == "Pending" || session.Status == "Active")))
                return null;

            var token = CreateToken();
            var session = new Session
            {
                Id = Guid.NewGuid().ToString("N"),
                DeviceId = deviceId,
                DeviceName = deviceName,
                TokenHash = HashToken(token),
                DeviceToken = token,
                Status = "Pending",
                RequestedUtc = issued,
                ExpiresUtc = issued.Add(SessionLifetime)
            };
            _sessions.Add(session.Id, session);
            return ToView(session);
        }
    }

    public ScreenShareDeviceRequest? GetPendingForDevice(
        string deviceId, DateTimeOffset? now = null)
    {
        var current = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (_gate)
        {
            RemoveExpired(current);
            var session = _sessions.Values
                .Where(item => item.DeviceId == deviceId && item.Status == "Pending")
                .OrderByDescending(item => item.RequestedUtc)
                .FirstOrDefault();
            return session is null
                ? null
                : new ScreenShareDeviceRequest(session.Id, session.DeviceToken, session.ExpiresUtc);
        }
    }

    public bool Decide(
        string sessionId, string deviceId, string sessionToken, bool accept,
        DateTimeOffset? now = null)
    {
        var current = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (_gate)
        {
            if (!TryGetActiveWindow(sessionId, current, out var session) ||
                session.Status != "Pending" ||
                session.DeviceId != deviceId ||
                !TokenMatches(session, sessionToken))
                return false;

            session.Status = accept ? "Active" : "Declined";
            if (!accept)
            {
                session.DeviceToken = string.Empty;
                session.Frame = null;
            }
            return true;
        }
    }

    public bool TryStoreFrame(
        string sessionId, string deviceId, string sessionToken, byte[] frame,
        DateTimeOffset? now = null)
    {
        if (frame is null || frame.Length is 0 or > MaximumFrameBytes)
            return false;

        var current = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (_gate)
        {
            if (!TryGetActiveWindow(sessionId, current, out var session) ||
                session.Status != "Active" ||
                session.DeviceId != deviceId ||
                !TokenMatches(session, sessionToken) ||
                (session.LastFrameUtc.HasValue &&
                 current - session.LastFrameUtc.Value < MinimumFrameInterval))
                return false;

            session.Frame = frame.ToArray();
            session.LastFrameUtc = current;
            return true;
        }
    }

    public ScreenShareSessionView? GetSession(
        string sessionId, DateTimeOffset? now = null)
    {
        var current = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (_gate)
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return null;
            ExpireIfNeeded(session, current);
            return ToView(session);
        }
    }

    public byte[]? GetLatestFrame(string sessionId, DateTimeOffset? now = null)
    {
        var current = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (_gate)
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return null;
            ExpireIfNeeded(session, current);
            return session.Status == "Active" && session.Frame is not null
                ? session.Frame.ToArray()
                : null;
        }
    }

    public bool StopByAdministrator(string sessionId, DateTimeOffset? now = null)
    {
        var current = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (_gate)
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return false;
            ExpireIfNeeded(session, current);
            if (session.Status is not ("Pending" or "Active"))
                return false;
            Stop(session);
            return true;
        }
    }

    public bool StopByDevice(
        string sessionId, string deviceId, string sessionToken,
        DateTimeOffset? now = null)
    {
        var current = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (_gate)
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
                return false;
            ExpireIfNeeded(session, current);
            if (session.Status is not ("Pending" or "Active") ||
                session.DeviceId != deviceId ||
                !TokenMatches(session, sessionToken))
                return false;
            Stop(session);
            return true;
        }
    }

    private bool TryGetActiveWindow(string id, DateTimeOffset now, out Session session)
    {
        if (_sessions.TryGetValue(id, out session!))
        {
            ExpireIfNeeded(session, now);
            return session.Status is "Pending" or "Active";
        }
        session = null!;
        return false;
    }

    private static void ExpireIfNeeded(Session session, DateTimeOffset now)
    {
        if (session.Status is "Pending" or "Active" && now >= session.ExpiresUtc)
            Stop(session, "Expired");
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        foreach (var session in _sessions.Values)
            ExpireIfNeeded(session, now);
        foreach (var id in _sessions.Values
            .Where(item => item.Status is "Stopped" or "Declined" or "Expired")
            .Select(item => item.Id).ToArray())
            _sessions.Remove(id);
    }

    private static bool TokenMatches(Session session, string token)
    {
        if (string.IsNullOrEmpty(token))
            return false;
        var supplied = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        var expected = Convert.FromHexString(session.TokenHash);
        return CryptographicOperations.FixedTimeEquals(supplied, expected);
    }

    private static string CreateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static void Stop(Session session, string status = "Stopped")
    {
        session.Status = status;
        session.DeviceToken = string.Empty;
        session.Frame = null;
    }

    private static ScreenShareSessionView ToView(Session session) =>
        new(session.Id, session.DeviceId, session.DeviceName, session.Status,
            session.RequestedUtc, session.ExpiresUtc, session.LastFrameUtc);

    private sealed class Session
    {
        public required string Id { get; init; }
        public required string DeviceId { get; init; }
        public required string DeviceName { get; init; }
        public required string TokenHash { get; init; }
        public required string DeviceToken { get; set; }
        public required string Status { get; set; }
        public required DateTimeOffset RequestedUtc { get; init; }
        public required DateTimeOffset ExpiresUtc { get; init; }
        public DateTimeOffset? LastFrameUtc { get; set; }
        public byte[]? Frame { get; set; }
    }
}
