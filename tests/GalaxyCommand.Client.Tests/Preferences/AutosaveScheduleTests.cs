using GalaxyCommand.Client;

namespace GalaxyCommand.Client.Tests;

public sealed class AutosaveScheduleTests
{
    [Fact]
    public void WaitsForConfiguredRealTimeFromSessionAdmission()
    {
        var schedule = new AutosaveSchedule(new AutosavePreferences(true, 1, 1), TimeSpan.FromMinutes(10));

        Assert.False(schedule.TryBeginAtCompletedBoundary(TimeSpan.FromMinutes(11).Subtract(TimeSpan.FromTicks(1)), isPaused: false));
        Assert.True(schedule.TryBeginAtCompletedBoundary(TimeSpan.FromMinutes(11), isPaused: false));
    }

    [Fact]
    public void DueAutosaveWaitsForTheNextUnpausedBoundary()
    {
        var schedule = new AutosaveSchedule(AutosavePreferences.Defaults, TimeSpan.Zero);

        Assert.False(schedule.TryBeginAtCompletedBoundary(TimeSpan.FromMinutes(5), isPaused: true));
        Assert.False(schedule.TryBeginAtCompletedBoundary(TimeSpan.FromMinutes(9), isPaused: true));
        Assert.True(schedule.TryBeginAtCompletedBoundary(TimeSpan.FromMinutes(9), isPaused: false));
    }

    [Fact]
    public void MissedIntervalsNeverQueueABurstOrRetryEveryBoundary()
    {
        var schedule = new AutosaveSchedule(AutosavePreferences.Defaults, TimeSpan.Zero);

        Assert.True(schedule.TryBeginAtCompletedBoundary(TimeSpan.FromMinutes(20), isPaused: false));
        Assert.False(schedule.TryBeginAtCompletedBoundary(TimeSpan.FromMinutes(20), isPaused: false));
        Assert.False(schedule.TryBeginAtCompletedBoundary(TimeSpan.FromMinutes(24), isPaused: false));
        Assert.True(schedule.TryBeginAtCompletedBoundary(TimeSpan.FromMinutes(25), isPaused: false));
    }

    [Fact]
    public void DisabledAutosavesNeverRequestAnAttempt()
    {
        var schedule = new AutosaveSchedule(new AutosavePreferences(false, 1, 1), TimeSpan.Zero);

        Assert.False(schedule.TryBeginAtCompletedBoundary(TimeSpan.FromDays(1), isPaused: false));
    }
}
