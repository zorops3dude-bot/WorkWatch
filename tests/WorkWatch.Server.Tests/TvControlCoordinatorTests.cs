using WorkWatch.Server.Security;
using Xunit;

namespace WorkWatch.Server.Tests;

public sealed class TvControlCoordinatorTests
{
    [Fact]
    public void SessionRequiresMatchingDeviceAndTokenApproval()
    {
        var coordinator = new TvControlCoordinator();
        var created = coordinator.Create("tv-1", "Ematic TV")!;
        var request = coordinator.GetPending("tv-1")!;

        Assert.NotNull(created);
        Assert.NotNull(request);
        Assert.Null(coordinator.GetPending("tv-2"));
        Assert.False(coordinator.Decide(created.Id, "tv-2", request.SessionToken, true));
        Assert.False(coordinator.Decide(created.Id, "tv-1", "wrong-token", true));
        Assert.True(coordinator.Decide(created.Id, "tv-1", request.SessionToken, true));
        Assert.Equal("Active", coordinator.Get(created.Id)!.Status);
        Assert.Null(coordinator.Create("tv-1", "Ematic TV"));
    }

    [Fact]
    public void CommandsAreUnavailableUntilApprovedAndRequireDeviceToken()
    {
        var coordinator = new TvControlCoordinator();
        var created = coordinator.Create("tv-1", "Ematic TV")!;
        var request = coordinator.GetPending("tv-1")!;

        Assert.False(coordinator.Enqueue(created.Id, "tap", 500, 500, 500, 500, 0, null, out _));
        Assert.Null(coordinator.GetCommands(created.Id, "tv-2", request.SessionToken));
        Assert.True(coordinator.Decide(created.Id, "tv-1", request.SessionToken, true));
        Assert.Null(coordinator.GetCommands(created.Id, "tv-2", request.SessionToken));
        Assert.Null(coordinator.GetCommands(created.Id, "tv-1", "wrong-token"));
        Assert.NotNull(coordinator.GetCommands(created.Id, "tv-1", request.SessionToken));
    }

    [Fact]
    public void EnqueueValidatesActionsCoordinatesDurationAndText()
    {
        var coordinator = new TvControlCoordinator();
        var created = coordinator.Create("tv-1", "Ematic TV")!;
        var request = coordinator.GetPending("tv-1")!;
        Assert.True(coordinator.Decide(created.Id, "tv-1", request.SessionToken, true));

        Assert.False(coordinator.Enqueue(created.Id, "shell", 0, 0, 0, 0, 500, null, out _));
        Assert.False(coordinator.Enqueue(created.Id, "tap", 1001, 500, 0, 0, 0, null, out _));
        Assert.False(coordinator.Enqueue(created.Id, "swipe", 0, 0, 1000, 1000, 100, null, out _));
        Assert.False(coordinator.Enqueue(created.Id, "text", 0, 0, 0, 0, 0, "", out _));
        Assert.False(coordinator.Enqueue(created.Id, "text", 0, 0, 0, 0, 0, new string('x', 501), out _));

        Assert.True(coordinator.Enqueue(created.Id, "tap", 500, 500, 500, 500, 0, null, out _));
        Assert.True(coordinator.Enqueue(created.Id, "swipe", 100, 200, 800, 900, 300, null, out _));
        Assert.True(coordinator.Enqueue(created.Id, "text", 0, 0, 0, 0, 0, "Hello TV", out _));
        Assert.Equal(3, coordinator.GetCommands(created.Id, "tv-1", request.SessionToken)!.Count);
    }

    [Fact]
    public void AcknowledgementRemovesCommandAndCannotBeRepeated()
    {
        var coordinator = new TvControlCoordinator();
        var created = coordinator.Create("tv-1", "Ematic TV")!;
        var request = coordinator.GetPending("tv-1")!;
        Assert.True(coordinator.Decide(created.Id, "tv-1", request.SessionToken, true));
        Assert.True(coordinator.Enqueue(created.Id, "tap", 500, 500, 500, 500, 0, null, out _));
        var command = Assert.Single(coordinator.GetCommands(created.Id, "tv-1", request.SessionToken)!);

        Assert.False(coordinator.Acknowledge(created.Id, "tv-2", request.SessionToken, command.Id));
        Assert.False(coordinator.Acknowledge(created.Id, "tv-1", "wrong-token", command.Id));
        Assert.True(coordinator.Acknowledge(created.Id, "tv-1", request.SessionToken, command.Id));
        Assert.False(coordinator.Acknowledge(created.Id, "tv-1", request.SessionToken, command.Id));
        Assert.Empty(coordinator.GetCommands(created.Id, "tv-1", request.SessionToken)!);
    }

    [Fact]
    public void StopInvalidatesSessionAndClearsQueuedCommands()
    {
        var coordinator = new TvControlCoordinator();
        var created = coordinator.Create("tv-1", "Ematic TV")!;
        var request = coordinator.GetPending("tv-1")!;
        Assert.True(coordinator.Decide(created.Id, "tv-1", request.SessionToken, true));
        Assert.True(coordinator.Enqueue(created.Id, "home", 0, 0, 0, 0, 0, null, out _));

        Assert.False(coordinator.StopByDevice(created.Id, "tv-2", request.SessionToken));
        Assert.False(coordinator.StopByDevice(created.Id, "tv-1", "wrong-token"));
        Assert.True(coordinator.StopByDevice(created.Id, "tv-1", request.SessionToken));
        Assert.Equal("Stopped", coordinator.Get(created.Id)!.Status);
        Assert.False(coordinator.Enqueue(created.Id, "home", 0, 0, 0, 0, 0, null, out _));
        Assert.Null(coordinator.GetCommands(created.Id, "tv-1", request.SessionToken));
    }

    [Fact]
    public void OnlyOnePendingOrActiveSessionCanExistPerDevice()
    {
        var coordinator = new TvControlCoordinator();
        var first = coordinator.Create("tv-1", "Ematic TV")!;
        Assert.Null(coordinator.Create("tv-1", "Ematic TV"));
        var request = coordinator.GetPending("tv-1")!;
        Assert.True(coordinator.Decide(first.Id, "tv-1", request.SessionToken, false));
        Assert.NotNull(coordinator.Create("tv-1", "Ematic TV"));
    }

    [Fact]
    public void CommandQueueIsBounded()
    {
        var coordinator = new TvControlCoordinator();
        var created = coordinator.Create("tv-1", "Ematic TV")!;
        var request = coordinator.GetPending("tv-1")!;
        Assert.True(coordinator.Decide(created.Id, "tv-1", request.SessionToken, true));

        for (var i = 0; i < 30; i++)
            Assert.True(coordinator.Enqueue(created.Id, "home", 0, 0, 0, 0, 0, null, out _));

        Assert.False(coordinator.Enqueue(created.Id, "home", 0, 0, 0, 0, 0, null, out var error));
        Assert.Contains("queue is full", error);
        Assert.Equal(30, coordinator.GetCommands(created.Id, "tv-1", request.SessionToken)!.Count);
    }

    [Fact]
    public void AdministratorCanStopPendingOrActiveSession()
    {
        var coordinator = new TvControlCoordinator();
        var created = coordinator.Create("tv-1", "Ematic TV")!;
        Assert.True(coordinator.StopByAdministrator(created.Id));
        Assert.Equal("Stopped", coordinator.Get(created.Id)!.Status);
        Assert.False(coordinator.StopByAdministrator(created.Id));
    }
}
