using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class GameSessionTests
{
    [Fact]
    public void MoveCommandRetainsOptionalRequestedHeading()
    {
        var requestedHeading = new ShipHeading(90_000);
        var command = new MoveShipCommand(
            GameSessionTestFixture.Ship,
            GameSessionTestFixture.Destination(2, 0),
            OrderPlacement.ReplaceAll,
            requestedHeading);

        Assert.Equal(requestedHeading, command.RequestedHeading);
    }

    [Fact]
    public void MoveOrderAdvancesAndCompletesThroughSession()
    {
        GameSession session = GameSessionTestFixture.Create();
        NavigationDestination destination = GameSessionTestFixture.Destination(100, 50);

        GameplayCommandRecord command = session.SubmitCommand(
            GameSessionTestFixture.Player,
            new MoveShipCommand(
                GameSessionTestFixture.Ship,
                destination,
                OrderPlacement.ReplaceAll));

        Assert.Equal(CommandResultStatus.Accepted, command.Result.Status);
        GameShipSnapshot active = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Equal(ShipOrderStatus.Active, active.CurrentOrder?.Status);
        Assert.Equal(ShipOrderReason.MovingToDestination, active.CurrentOrder?.Reason);
        Assert.Equal(destination, active.CurrentOrder?.Destination);
        Assert.NotNull(active.Maneuver);

        GameSessionTestFixture.AdvanceUntilOrderTerminal(session);

        GameShipSnapshot completed = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Equal(GameSessionTestFixture.Position(100, 50), completed.Position);
        Assert.Null(completed.Motion);
        Assert.Null(completed.Maneuver);
        Assert.Equal(ShipOrderStatus.Completed, completed.CurrentOrder?.Status);
        Assert.Equal(ShipOrderReason.DestinationReached, completed.CurrentOrder?.Reason);
        Assert.NotEmpty(session.EventRecords);
        Assert.All(
            session.EventRecords,
            movement => Assert.Equal(
                ScheduledEventDisposition.Applied,
                movement.Disposition));
    }

    [Fact]
    public void CurrentSystemDestinationCompletesWithoutPhysicalMovement()
    {
        GameSession session = GameSessionTestFixture.Create();

        GameplayCommandRecord command = session.SubmitCommand(
            GameSessionTestFixture.Player,
            new MoveShipCommand(
                GameSessionTestFixture.Ship,
                new NavigationDestination.System(
                    GameSessionTestFixture.System),
                OrderPlacement.ReplaceAll));

        Assert.Equal(CommandResultStatus.Accepted, command.Result.Status);
        GameShipSnapshot completed = Assert.Single(
            session.CaptureSnapshot().Ships);
        Assert.Equal(ShipOrderStatus.Completed, completed.CurrentOrder?.Status);
        Assert.Equal(GameSessionTestFixture.Position(0, 0), completed.Position);
        Assert.Null(completed.Motion);
        Assert.Empty(session.EventRecords);
    }

    [Fact]
    public void ReplacementStartsAtMaterializedCurrentPosition()
    {
        GameSession session = GameSessionTestFixture.Create();
        session.SubmitCommand(
            GameSessionTestFixture.Player,
            new MoveShipCommand(
                GameSessionTestFixture.Ship,
                GameSessionTestFixture.Destination(100, 0),
                OrderPlacement.ReplaceAll));
        session.AdvanceTo(new SimulationTime(1_000));
        SystemPosition materialized = Assert.IsType<SystemPosition>(
            Assert.Single(session.CaptureSnapshot().Ships).Position);

        GameplayCommandRecord replacement = session.SubmitCommand(
            GameSessionTestFixture.Player,
            new MoveShipCommand(
                GameSessionTestFixture.Ship,
                GameSessionTestFixture.Destination(50, 100),
                OrderPlacement.ReplaceAll));

        Assert.Equal(CommandResultStatus.Accepted, replacement.Result.Status);
        GameShipSnapshot replaced = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Equal(materialized, replaced.Position);
        Assert.NotNull(replaced.Maneuver);
        Assert.Equal(new ShipOrderId(2), replaced.CurrentOrder?.Id);

        GameSessionTestFixture.AdvanceUntilOrderTerminal(session);

        GameShipSnapshot completed = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.True(ManeuverArrival.EvaluateTerminal(
            new ShipKinematicState(
                Assert.IsType<SystemPosition>(completed.Position),
                completed.Velocity,
                completed.Heading),
            GameSessionTestFixture.Position(50, 100),
            requestedHeading: null).IsSatisfied);
        Assert.Equal(ShipOrderStatus.Completed, completed.CurrentOrder?.Status);
        Assert.All(
            session.EventRecords,
            applied => Assert.Equal(
                ScheduledEventDisposition.Applied,
                applied.Disposition));
    }

    [Fact]
    public void CancellationMaterializesPositionInvalidatesArrivalAndStartsPassiveDrag()
    {
        GameSession session = GameSessionTestFixture.Create();
        session.SubmitCommand(
            GameSessionTestFixture.Player,
            new MoveShipCommand(
                GameSessionTestFixture.Ship,
                GameSessionTestFixture.Destination(100, 0),
                OrderPlacement.ReplaceAll));
        session.AdvanceTo(new SimulationTime(1_000));
        SystemPosition materialized = Assert.IsType<SystemPosition>(
            Assert.Single(session.CaptureSnapshot().Ships).Position);

        GameplayCommandRecord cancellation = session.SubmitCommand(
            GameSessionTestFixture.Player,
            new CancelShipOrderCommand(
                GameSessionTestFixture.Ship,
                new ShipOrderId(1)));

        Assert.Equal(CommandResultStatus.Accepted, cancellation.Result.Status);
        GameShipSnapshot cancelled = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.Equal(materialized, cancelled.Position);
        Assert.Null(cancelled.Motion);
        Assert.Equal(BoundedTerminalPlanKind.PassiveDrag, cancelled.Maneuver?.PlanKind);
        ManeuverBoundaryDiagnostic coastEnd = Assert.IsType<ManeuverBoundaryDiagnostic>(cancelled.Maneuver?.NextBoundary);
        Assert.Equal(ShipOrderStatus.Cancelled, cancelled.CurrentOrder?.Status);
        Assert.Equal(ShipOrderReason.CancelledByCommand, cancelled.CurrentOrder?.Reason);

        session.AdvanceTo(coastEnd.Timestamp);

        GameShipSnapshot stopped = Assert.Single(session.CaptureSnapshot().Ships);
        Assert.NotEqual(materialized, stopped.Position);
        Assert.NotEqual(GameSessionTestFixture.Position(100, 0), stopped.Position);
        Assert.Equal(ShipVelocity.Zero, stopped.Velocity);
        Assert.Null(stopped.Maneuver);
        Assert.Single(session.EventRecords);
        Assert.Equal(
            ScheduledEventDisposition.Applied,
            session.EventRecords[0].Disposition);
    }

    [Fact]
    public void SameCommandsRemainDeterministicAcrossIncrementalAdvancement()
    {
        GameSession singleRun = GameSessionTestFixture.Create();
        GameSession incremental = GameSessionTestFixture.Create();

        SubmitMove(singleRun);
        SubmitMove(incremental);
        singleRun.AdvanceTo(new SimulationTime(100));
        incremental.AdvanceTo(new SimulationTime(40));
        incremental.AdvanceTo(new SimulationTime(100));

        AssertSnapshotsEqual(
            singleRun.CaptureSnapshot(),
            incremental.CaptureSnapshot());
        Assert.Equal(singleRun.CommandRecords, incremental.CommandRecords);
        Assert.Equal(singleRun.EventRecords, incremental.EventRecords);
    }

    [Fact]
    public void UnsupportedCommandIsRejectedWithoutMutation()
    {
        GameSession session = GameSessionTestFixture.Create();
        GameSnapshot before = session.CaptureSnapshot();

        GameplayCommandRecord record = session.SubmitCommand(
            GameSessionTestFixture.Player,
            new TestCommand());

        Assert.Equal(CommandResultStatus.Rejected, record.Result.Status);
        Assert.Equal(
            CommandRejectionCodes.UnsupportedCommand,
            record.Result.RejectionCode);
        AssertSnapshotsEqual(before, session.CaptureSnapshot());
        Assert.Empty(session.EventRecords);
    }

    [Fact]
    public void SourceThatDoesNotControlActorIsRejected()
    {
        GameSession session = GameSessionTestFixture.Create();
        var source = new CommandSource(
            CommandSourceKind.Autonomous,
            new CommandSourceId("test-autonomy"));

        GameplayCommandRecord record = session.SubmitCommand(
            source,
            new MoveShipCommand(
                GameSessionTestFixture.Ship,
                GameSessionTestFixture.Destination(100, 0),
                OrderPlacement.ReplaceAll));

        Assert.Equal(CommandResultStatus.Rejected, record.Result.Status);
        Assert.Equal(CommandRejectionCodes.InvalidSource, record.Result.RejectionCode);
        Assert.Null(Assert.Single(session.CaptureSnapshot().Ships).CurrentOrder);
    }

    [Fact]
    public void UnreachableReplacementIsRejectedWithoutDisturbingActiveOrder()
    {
        GameSession session = GameSessionTestFixture.Create();
        session.SubmitCommand(
            GameSessionTestFixture.Player,
            new MoveShipCommand(
                GameSessionTestFixture.Ship,
                GameSessionTestFixture.Destination(100, 0),
                OrderPlacement.ReplaceAll));
        session.AdvanceTo(new SimulationTime(25));
        GameShipSnapshot before = Assert.Single(session.CaptureSnapshot().Ships);
        var unreachable = new NavigationDestination.Position(
            new SystemPosition(
                new SystemId(2),
                new SpatialPosition(
                    new SpatialCoordinate(0),
                    new SpatialCoordinate(0))));

        GameplayCommandRecord rejected = session.SubmitCommand(
            GameSessionTestFixture.Player,
            new MoveShipCommand(
                GameSessionTestFixture.Ship,
                unreachable,
                OrderPlacement.ReplaceAll));

        Assert.Equal(CommandResultStatus.Rejected, rejected.Result.Status);
        Assert.Equal(CommandRejectionCodes.InvalidState, rejected.Result.RejectionCode);
        AssertShipSnapshotsEqual(
            before,
            Assert.Single(session.CaptureSnapshot().Ships));
    }

    [Fact]
    public void PublicSessionBoundaryDoesNotExposeMutableRuntime()
    {
        Assert.Null(typeof(GameSession).GetProperty("Runtime"));
        Assert.Null(typeof(GameSession).GetProperty("Movement"));
        Assert.Null(typeof(GameSession).GetProperty("World"));
    }

    private static void SubmitMove(GameSession session) =>
        session.SubmitCommand(
            GameSessionTestFixture.Player,
            new MoveShipCommand(
                GameSessionTestFixture.Ship,
                GameSessionTestFixture.Destination(100, 50),
                OrderPlacement.ReplaceAll));

    private static void AssertSnapshotsEqual(
        GameSnapshot expected,
        GameSnapshot actual)
    {
        Assert.Equal(expected.Time, actual.Time);
        Assert.Equal(expected.Systems, actual.Systems);
        Assert.Equal(expected.Ships.Count, actual.Ships.Count);
        foreach ((GameShipSnapshot expectedShip, GameShipSnapshot actualShip) in
            expected.Ships.Zip(actual.Ships))
        {
            AssertShipSnapshotsEqual(expectedShip, actualShip);
        }
    }

    private static void AssertShipSnapshotsEqual(
        GameShipSnapshot expected,
        GameShipSnapshot actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Position, actual.Position);
        Assert.Equal(expected.Motion, actual.Motion);
        Assert.Equal(expected.Control, actual.Control);
        Assert.Equal(expected.CurrentOrder, actual.CurrentOrder);
        Assert.Equal(expected.QueuedOrders, actual.QueuedOrders);
        Assert.Equal(expected.SuspendedOrders, actual.SuspendedOrders);
    }

    private sealed record TestCommand : GameplayCommand
    {
        internal TestCommand()
            : base("test.unsupported")
        {
        }
    }
}
