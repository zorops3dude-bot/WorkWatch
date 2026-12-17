using System.Security.Cryptography;
using System.Text;

namespace WorkWatch.Server.Security;

public sealed record TvControlSessionView(
    string Id, string DeviceId, string DeviceName, string Status,
    DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc);

public sealed record TvControlDeviceRequest(
    string SessionId, string SessionToken, DateTimeOffset ExpiresUtc);

public sealed record TvControlCommandView(
    string Id, string Action, int X, int Y, int EndX, int EndY,
    int DurationMs, string? Text);

/// <summary>
/// Short-lived, explicitly approved remote-control sessions. Commands are
/// allow-listed, bounded, held in memory, and removed after acknowledgement.
/// </summary>
public sealed class TvControlCoordinator
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CommandLifetime = TimeSpan.FromSeconds(15);
    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);

    public TvControlSessionView? Create(string deviceId, string deviceName)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            RemoveExpired(now);
            if (_sessions.Values.Any(s => s.DeviceId == deviceId && s.Status is "Pending" or "Active"))
                return null;
            var token = CreateToken();
            var session = new Session
            {
                Id = Guid.NewGuid().ToString("N"),
                DeviceId = deviceId,
                DeviceName = deviceName,
                TokenHash = Hash(token),
                DeviceToken = token,
                Status = "Pending",
                CreatedUtc = now,
                ExpiresUtc = now.Add(Lifetime)
            };
            _sessions.Add(session.Id, session);
            return View(session);
        }
    }

    public TvControlDeviceRequest? GetPending(string deviceId)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            RemoveExpired(now);
            var s = _sessions.Values.Where(x => x.DeviceId == deviceId && x.Status == "Pending")
                .OrderByDescending(x => x.CreatedUtc).FirstOrDefault();
            return s is null ? null : new(s.Id, s.DeviceToken, s.ExpiresUtc);
        }
    }

    public bool Decide(string id, string deviceId, string token, bool accept)
    {
        lock (_gate)
        {
            if (!TryLive(id, out var s) || s.Status != "Pending" ||
                s.DeviceId != deviceId || !Matches(s, token)) return false;
            s.Status = accept ? "Active" : "Declined";
            if (!accept) Stop(s, "Declined");
            return true;
        }
    }

    public TvControlSessionView? Get(string id)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var s)) return null;
            Expire(s);
            return View(s);
        }
    }

    public bool StopByAdministrator(string id)
    {
        lock (_gate)
        {
            if (!TryLive(id, out var s) || s.Status is not ("Pending" or "Active")) return false;
            Stop(s, "Stopped");
            return true;
        }
    }

    public bool StopByDevice(string id, string deviceId, string token)
    {
        lock (_gate)
        {
            if (!TryLive(id, out var s) || s.Status is not ("Pending" or "Active") ||
                s.DeviceId != deviceId || !Matches(s, token)) return false;
            Stop(s, "Stopped");
            return true;
        }
    }

    public bool Enqueue(string id, string action, int x, int y, int endX, int endY,
        int durationMs, string? text, out string error)
    {
        error = "The control session is not active.";
        lock (_gate)
        {
            if (!TryLive(id, out var s) || s.Status != "Active") return false;
            if (s.Commands.Count >= 30) { error = "The TV command queue is full. Try again."; return false; }
            if (action is not ("tap" or "swipe" or "back" or "home" or "text"))
            { error = "Unsupported TV control action."; return false; }
            if ((action is "tap" or "swipe") &&
                (x is < 0 or > 1000 || y is < 0 or > 1000 ||
                 endX is < 0 or > 1000 || endY is < 0 or > 1000))
            { error = "Touch coordinates must be between 0 and 1000."; return false; }
            if (action == "swipe" && durationMs is < 120 or > 1500)
            { error = "Swipe duration must be between 120 and 1500 milliseconds."; return false; }
            if (action == "text" && (string.IsNullOrEmpty(text) || text.Length > 500))
            { error = "Text must contain 1 to 500 characters."; return false; }
            if (action != "text") text = null;
            var command = new Command
            {
                Id = Guid.NewGuid().ToString("N"),
                Action = action, X = x, Y = y, EndX = endX, EndY = endY,
                DurationMs = durationMs, Text = text,
                ExpiresUtc = DateTimeOffset.UtcNow.Add(CommandLifetime)
            };
            s.Commands.Add(command.Id, command);
            return true;
        }
    }

    public IReadOnlyList<TvControlCommandView>? GetCommands(string id, string deviceId, string token)
    {
        lock (_gate)
        {
            if (!TryLive(id, out var s) || s.Status != "Active" ||
                s.DeviceId != deviceId || !Matches(s, token)) return null;
            var now = DateTimeOffset.UtcNow;
            foreach (var key in s.Commands.Where(p => p.Value.ExpiresUtc <= now).Select(p => p.Key).ToArray())
                s.Commands.Remove(key);
            return s.Commands.Values.OrderBy(c => c.ExpiresUtc)
                .Select(c => new TvControlCommandView(c.Id, c.Action, c.X, c.Y,
                    c.EndX, c.EndY, c.DurationMs, c.Text)).ToArray();
        }
    }

    public bool Acknowledge(string id, string deviceId, string token, string commandId)
    {
        lock (_gate)
        {
            if (!TryLive(id, out var s) || s.Status != "Active" ||
                s.DeviceId != deviceId || !Matches(s, token)) return false;
            return s.Commands.Remove(commandId);
        }
    }

    private bool TryLive(string id, out Session s)
    {
        if (_sessions.TryGetValue(id, out s!))
        {
            Expire(s);
            return s.Status is "Pending" or "Active";
        }
        s = null!;
        return false;
    }

    private static void Expire(Session s)
    {
        if (s.Status is "Pending" or "Active" && DateTimeOffset.UtcNow >= s.ExpiresUtc)
            Stop(s, "Expired");
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        foreach (var s in _sessions.Values) Expire(s);
        foreach (var id in _sessions.Values.Where(s => s.Status is "Stopped" or "Declined" or "Expired")
            .Select(s => s.Id).ToArray()) _sessions.Remove(id);
    }

    private static void Stop(Session s, string status)
    {
        s.Status = status;
        s.DeviceToken = string.Empty;
        s.Commands.Clear();
    }

    private static bool Matches(Session s, string token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        var supplied = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        var expected = Convert.FromHexString(s.TokenHash);
        return CryptographicOperations.FixedTimeEquals(supplied, expected);
    }

    private static string CreateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    private static TvControlSessionView View(Session s) =>
        new(s.Id, s.DeviceId, s.DeviceName, s.Status, s.CreatedUtc, s.ExpiresUtc);

    private sealed class Session
    {
        public required string Id { get; init; }
        public required string DeviceId { get; init; }
        public required string DeviceName { get; init; }
        public required string TokenHash { get; init; }
        public required string DeviceToken { get; set; }
        public required string Status { get; set; }
        public required DateTimeOffset CreatedUtc { get; init; }
        public required DateTimeOffset ExpiresUtc { get; init; }
        public Dictionary<string, Command> Commands { get; } = new(StringComparer.Ordinal);
    }
    private sealed class Command
    {
        public required string Id { get; init; }
        public required string Action { get; init; }
        public required int X { get; init; }
        public required int Y { get; init; }
        public required int EndX { get; init; }
        public required int EndY { get; init; }
        public required int DurationMs { get; init; }
        public required string? Text { get; init; }
        public required DateTimeOffset ExpiresUtc { get; init; }
    }
}
