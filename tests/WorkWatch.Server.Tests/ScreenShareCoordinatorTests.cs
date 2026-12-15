using WorkWatch.Server.Security;
using Xunit;

namespace WorkWatch.Server.Tests;

public sealed class ScreenShareCoordinatorTests
{
    [Fact]
    public void Create_ReturnsPendingRequestOnlyToMatchingDevice()
    {
        var coordinator = new ScreenShareCoordinator();
        var now = DateTimeOffset.Parse("2026-12-15T12:00:00Z");

        var created = coordinator.Create("device-1", "Office laptop", now);

        Assert.NotNull(created);
        Assert.Equal("Pending", created!.Status);
        Assert.Equal("device-1", created.DeviceId);
        Assert.NotNull(coordinator.GetPendingForDevice("device-1", now));
        Assert.Null(coordinator.GetPendingForDevice("device-2", now));
    }

    [Fact]
    public void Create_PreventsMoreThanOnePendingOrActiveSessionPerDevice()
    {
        var coordinator = new ScreenShareCoordinator();
        var now = DateTimeOffset.Parse("2026-12-15T12:00:00Z");
        var created = coordinator.Create("device-1", "Office laptop", now)!;
        var pending = coordinator.GetPendingForDevice("device-1", now)!;

        Assert.Null(coordinator.Create("device-1", "Office laptop", now.AddSeconds(1)));
        Assert.True(coordinator.Decide(created.Id, "device-1", pending.SessionToken, true, now.AddSeconds(2)));
        Assert.Null(coordinator.Create("device-1", "Office laptop", now.AddSeconds(3)));
    }

    [Fact]
    public void FrameRequiresApprovalCorrectDeviceAndSessionToken()
    {
        var coordinator = new ScreenShareCoordinator();
        var now = DateTimeOffset.Parse("2026-12-15T12:00:00Z");
        var created = coordinator.Create("device-1", "Office laptop", now)!;
        var pending = coordinator.GetPendingForDevice("device-1", now)!;
        var frame = new byte[] { 1, 2, 3, 4 };

        Assert.False(coordinator.TryStoreFrame(created.Id, "device-1", pending.SessionToken, frame, now));
        Assert.True(coordinator.Decide(created.Id, "device-1", pending.SessionToken, true, now.AddSeconds(1)));
        Assert.False(coordinator.TryStoreFrame(created.Id, "device-2", pending.SessionToken, frame, now.AddSeconds(2)));
        Assert.False(coordinator.TryStoreFrame(created.Id, "device-1", "wrong-token", frame, now.AddSeconds(2)));
        Assert.True(coordinator.TryStoreFrame(created.Id, "device-1", pending.SessionToken, frame, now.AddSeconds(2)));
        Assert.Equal(frame, coordinator.GetLatestFrame(created.Id, now.AddSeconds(2)));
    }

    [Fact]
    public void DeclineAndStopRemoveFramesAndInvalidateSessionToken()
    {
        var coordinator = new ScreenShareCoordinator();
        var now = DateTimeOffset.Parse("2026-12-15T12:00:00Z");
        var created = coordinator.Create("device-1", "Office laptop", now)!;
        var pending = coordinator.GetPendingForDevice("device-1", now)!;

        Assert.True(coordinator.Decide(created.Id, "device-1", pending.SessionToken, false, now.AddSeconds(1)));
        Assert.Equal("Declined", coordinator.GetSession(created.Id, now.AddSeconds(2))!.Status);
        Assert.Null(coordinator.GetPendingForDevice("device-1", now.AddSeconds(2)));

        var next = coordinator.Create("device-1", "Office laptop", now.AddSeconds(3))!;
        var nextPending = coordinator.GetPendingForDevice("device-1", now.AddSeconds(3))!;
        Assert.True(coordinator.Decide(next.Id, "device-1", nextPending.SessionToken, true, now.AddSeconds(4)));
        Assert.True(coordinator.TryStoreFrame(next.Id, "device-1", nextPending.SessionToken, new byte[] { 9 }, now.AddSeconds(5)));
        Assert.True(coordinator.StopByDevice(next.Id, "device-1", nextPending.SessionToken, now.AddSeconds(6)));
        Assert.Null(coordinator.GetLatestFrame(next.Id, now.AddSeconds(6)));
        Assert.Equal("Stopped", coordinator.GetSession(next.Id, now.AddSeconds(6))!.Status);
    }

    [Fact]
    public void ExpiredSessionCannotBeApprovedOrStreamFrames()
    {
        var coordinator = new ScreenShareCoordinator();
        var now = DateTimeOffset.Parse("2026-12-15T12:00:00Z");
        var created = coordinator.Create("device-1", "Office laptop", now)!;
        var pending = coordinator.GetPendingForDevice("device-1", now)!;

        Assert.False(coordinator.Decide(created.Id, "device-1", pending.SessionToken, true, now.AddMinutes(11)));
        Assert.Equal("Expired", coordinator.GetSession(created.Id, now.AddMinutes(11))!.Status);
    }
}
