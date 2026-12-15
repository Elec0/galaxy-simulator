using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class GroupMoveCommandTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 1)]
    public void WorkerMovesPreserveFifoAndAppendToTheCommittedReplacement(int workers, int batchSize)
    {
        using GameSession staged = CreateFourShipSession();
        using GameSession serial = CreateFourShipSession();
        CommandSource source = GameSessionTestFixture.Player;
        var old = new MoveShipCommand(new ShipId(1), GameSessionTestFixture.Destination(900, 50), OrderPlacement.ReplaceAll);
        staged.SubmitCommand(source, old);
        serial.SubmitCommand(source, old);
        var replace = new MoveShipCommand(new ShipId(1), GameSessionTestFixture.Destination(100, 0), OrderPlacement.ReplaceAll);
        var other = new MoveShipCommand(new ShipId(2), GameSessionTestFixture.Destination(200, 200), OrderPlacement.Append);
        var append = new MoveShipCommand(new ShipId(1), GameSessionTestFixture.Destination(100, 100), OrderPlacement.Append,
            requestedHeading: null, flyThroughPrevious: true);
        var reject = new MoveShipCommand(new ShipId(99), GameSessionTestFixture.Destination(100, 100), OrderPlacement.ReplaceAll);
        var execution = new RoutePlanningExecution(workers, batchSize);

        Assert.Throws<ArgumentException>(() => staged.BeginMovePreparation([(source, replace), (source, append)], execution));
        var follow = new MoveShipCommand(new ShipId(2), new NavigationDestination.Entity(new EntityId(1)), OrderPlacement.ReplaceAll);
        Assert.Throws<ArgumentException>(() => staged.BeginMovePreparation([(source, replace), (source, follow)], execution));
        using (MovePreparation first = staged.BeginMovePreparation([(source, other), (source, replace)], execution))
        {
            Assert.False(first.Advance(2));
            Assert.Throws<InvalidOperationException>(() => first.Commit());
            Assert.Throws<InvalidOperationException>(() => staged.BeginMovePreparation([(source, append)], execution));
            Assert.Throws<InvalidOperationException>(() => staged.AdvanceTo(new SimulationTime(1)));
            Assert.False(staged.CaptureCheckpoint().IsSuccess);
            Assert.True(SpinWait.SpinUntil(() => first.Advance(2), TimeSpan.FromSeconds(15)));
            Assert.Single(staged.CommandRecords);
            Assert.Equal([serial.SubmitCommand(source, other), serial.SubmitCommand(source, replace)], first.Commit());
        }

        using (MovePreparation second = staged.BeginMovePreparation([(source, reject), (source, append)], execution))
        {
            Assert.True(SpinWait.SpinUntil(() => second.Advance(2), TimeSpan.FromSeconds(15)));
            Assert.Equal([serial.SubmitCommand(source, reject), serial.SubmitCommand(source, append)], second.Commit());
        }

        Assert.All(staged.CommandRecords, record => Assert.Equal(SimulationTime.Zero, record.Envelope.SubmittedAt));
        var codec = new CheckpointValueCodec();
        CheckpointJsonContracts.Register(codec);
        Assert.Equal(codec.Encode(serial.CaptureCheckpoint().Value!).GetRawText(),
            codec.Encode(staged.CaptureCheckpoint().Value!).GetRawText());
        GameSessionTestFixture.AdvanceUntilOrderTerminal(staged);
        GameSessionTestFixture.AdvanceUntilOrderTerminal(serial);
        Assert.Equal(serial.ReadFactsAfter(null, 256).Facts, staged.ReadFactsAfter(null, 256).Facts);
        Assert.Equal(GameSessionTestFixture.Position(100, 0), Assert.Single(staged.ReadFactsAfter(null, 256).Facts
            .Select(fact => fact.Fact).OfType<ShipWaypointArrivedFact>()).Waypoint);
        Assert.Equal(GameSessionTestFixture.Position(100, 100), Ship(staged, 1).Position);
        Assert.Equal(ShipVelocity.Zero, Ship(staged, 1).Velocity);
    }

    [Fact]
    public void AbandoningWorkerMovesReleasesTheBoundaryWithoutAdmittingCommands()
    {
        using GameSession session = CreateFourShipSession();
        var move = new MoveShipCommand(new ShipId(1), GameSessionTestFixture.Destination(25_000, 2_000), OrderPlacement.ReplaceAll);
        using (MovePreparation preparation = session.BeginMovePreparation([(GameSessionTestFixture.Player, move)], new(2, 1)))
            Assert.False(preparation.Advance(1));

        Assert.Empty(session.CommandRecords);
        Assert.True(session.CaptureCheckpoint().IsSuccess);
        Assert.Equal(new CommandSequence(1), session.SubmitCommand(GameSessionTestFixture.Player, move).Envelope.Sequence);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(4, 2)]
    public void StagedGroupMovePublishesOnlyOnCommitAndMatchesDirectSubmission(int workers, int batchSize)
    {
        using GameSession staged = CreateFourShipSession();
        using GameSession direct = CreateFourShipSession();
        var initial = new MoveShipCommand(new ShipId(1), GameSessionTestFixture.Destination(90_000, 0), OrderPlacement.ReplaceAll);
        var heldTime = new SimulationTime(4_000);
        foreach (GameSession session in new[] { staged, direct })
        {
            session.SubmitCommand(GameSessionTestFixture.Player, initial);
            session.AdvanceTo(heldTime);
        }

        var command = new MoveShipGroupCommand([new ShipId(1), new ShipId(2), new ShipId(3), new ShipId(4)],
            GameSessionTestFixture.Position(8_000, 2_000));
        RoutePlanningExecution? execution = workers == 0 ? null : new RoutePlanningExecution(workers, batchSize);
        using GroupMovePreparation preparation = staged.BeginGroupMovePreparation(GameSessionTestFixture.Player, command, execution);
        Assert.False(preparation.Advance(workers == 0 ? 1 : 8));
        Assert.Equal(heldTime, staged.CurrentTime);
        Assert.Single(staged.CommandRecords);
        Assert.Null(Ship(staged, 2).CurrentOrder);
        Assert.Throws<InvalidOperationException>(() => staged.AdvanceTo(heldTime));
        Assert.Throws<InvalidOperationException>(() => staged.SubmitCommand(GameSessionTestFixture.Player, initial));
        Assert.Throws<InvalidOperationException>(() => preparation.Commit());
        Assert.Equal("Finish the pending group move before saving.", staged.CaptureCheckpoint().Failure?.Message);
        Assert.True(SpinWait.SpinUntil(() => preparation.Advance(1), TimeSpan.FromSeconds(15)));
        Assert.Single(staged.CommandRecords);
        Assert.Null(Ship(staged, 2).CurrentOrder);
        GameplayCommandRecord actual = preparation.Commit();
        Assert.Equal(direct.SubmitCommand(GameSessionTestFixture.Player, command), actual);
        Assert.Equal(direct.ReadFactsAfter(null, 256).Facts, staged.ReadFactsAfter(null, 256).Facts);
        CheckpointResult<GameSessionCheckpoint> checkpoint = staged.CaptureCheckpoint();
        Assert.True(checkpoint.IsSuccess, checkpoint.Failure?.Message);
        var codec = new CheckpointValueCodec();
        CheckpointJsonContracts.Register(codec);
        Assert.Equal(codec.Encode(direct.CaptureCheckpoint().Value!).GetRawText(),
            codec.Encode(checkpoint.Value!).GetRawText());

        var sampleTime = new SimulationTime(10_000);
        staged.AdvanceTo(sampleTime);
        direct.AdvanceTo(sampleTime);
        Assert.Equal(direct.CaptureSnapshot().Ships.Select(ship => ship.SpatialState),
            staged.CaptureSnapshot().Ships.Select(ship => ship.SpatialState));
        Assert.Equal(direct.EventRecords, staged.EventRecords);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StagedGroupRejectsWithoutPublishingAnyMemberOrder(bool background)
    {
        using GameSession session = CreateFourShipSession(new ActorController(ActorControllerKind.Player, new CommandSourceId("other-player")));
        var move = new MoveShipGroupCommand([new ShipId(1), new ShipId(2), new ShipId(3), new ShipId(4)],
            GameSessionTestFixture.Position(1_000, 2_000));
        RoutePlanningExecution? execution = background ? new RoutePlanningExecution(2, 1) : null;
        using GroupMovePreparation preparation = session.BeginGroupMovePreparation(GameSessionTestFixture.Player, move, execution);
        Assert.False(preparation.Advance(2));
        Assert.True(preparation.Advance(1));
        Assert.Empty(session.CommandRecords);

        GameplayCommandRecord rejection = preparation.Commit();
        Assert.Equal(CommandResultStatus.Rejected, rejection.Result.Status);
        Assert.Equal(CommandRejectionCodes.InvalidSource, rejection.Result.RejectionCode);
        Assert.All(session.CaptureSnapshot().Ships, ship => Assert.Null(ship.CurrentOrder));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposingPreparationLeavesTheFirstCommandSequenceUnused(bool background)
    {
        using GameSession session = CreateFourShipSession();
        var move = new MoveShipGroupCommand([new ShipId(1), new ShipId(2)], GameSessionTestFixture.Position(1_000, 2_000));
        RoutePlanningExecution? execution = background ? new RoutePlanningExecution(2, 1) : null;
        using (GroupMovePreparation preparation = session.BeginGroupMovePreparation(GameSessionTestFixture.Player, move, execution))
            Assert.False(preparation.Advance(background ? 4 : 3));

        Assert.All(session.CaptureSnapshot().Ships, ship => Assert.Null(ship.CurrentOrder));
        Assert.Equal(new CommandSequence(1), session.SubmitCommand(GameSessionTestFixture.Player, move).Envelope.Sequence);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StagedGroupMoveStartsOtherShipsWhileKeepingThePilotedShipsOrderSuspended(bool background)
    {
        using GameSession session = CreateFourShipSession();
        ShipId piloted = new(1);
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(GameSessionTestFixture.Player,
            new TakeManualFlightControlCommand(piloted)).Result.Status);
        var move = new MoveShipGroupCommand([piloted, new ShipId(2)], GameSessionTestFixture.Position(8_000, 0));
        RoutePlanningExecution? execution = background ? new RoutePlanningExecution(2, 1) : null;
        using GroupMovePreparation preparation = session.BeginGroupMovePreparation(GameSessionTestFixture.Player, move, execution);
        Assert.True(SpinWait.SpinUntil(() => preparation.Advance(4), TimeSpan.FromSeconds(15)));
        Assert.Empty(Ship(session, 1).SuspendedOrders);
        Assert.Null(Ship(session, 2).Maneuver);

        Assert.Equal(CommandResultStatus.Accepted, preparation.Commit().Result.Status);
        Assert.Equal(piloted, session.ManualFlight?.ShipId);
        ShipOrderSnapshot suspended = Assert.Single(Ship(session, 1).SuspendedOrders);
        Assert.NotNull(Ship(session, 2).Maneuver);
        Assert.Equal(CommandResultStatus.Accepted, session.SubmitCommand(GameSessionTestFixture.Player,
            new ReleaseManualFlightControlCommand(piloted)).Result.Status);
        Assert.Equal(suspended.Destination, Ship(session, 1).CurrentOrder?.Destination);
        Assert.NotNull(Ship(session, 1).Maneuver);
    }

    [Fact]
    public void MoveCanonicalizesMembersAndCreatesIndependentFormationOrders()
    {
        GameSession session = CreateFourShipSession();

        GameplayCommandRecord record = session.SubmitCommand(
            GameSessionTestFixture.Player,
            new MoveShipGroupCommand(
                [new ShipId(4), new ShipId(1), new ShipId(3), new ShipId(2)],
                GameSessionTestFixture.Position(1_000, 2_000)));

        Assert.Equal(CommandResultStatus.Accepted, record.Result.Status);
        Assert.Equal(
            [new ShipId(1), new ShipId(2), new ShipId(3), new ShipId(4)],
            Assert.IsType<MoveShipGroupCommand>(record.Envelope.Command).ShipIds);
        Assert.Equal(
            GameSessionTestFixture.Position(1_100, 2_000),
            Assert.IsType<NavigationDestination.Position>(
                Ship(session, 1).CurrentOrder?.Destination).Value);
        Assert.Equal(
            GameSessionTestFixture.Position(1_000, 1_900),
            Assert.IsType<NavigationDestination.Position>(
                Ship(session, 2).CurrentOrder?.Destination).Value);
        Assert.Equal(
            GameSessionTestFixture.Position(900, 2_000),
            Assert.IsType<NavigationDestination.Position>(
                Ship(session, 3).CurrentOrder?.Destination).Value);
        Assert.Equal(
            GameSessionTestFixture.Position(1_000, 2_100),
            Assert.IsType<NavigationDestination.Position>(
                Ship(session, 4).CurrentOrder?.Destination).Value);
        Assert.All(
            session.CaptureSnapshot().Ships,
            ship =>
            {
                Assert.Equal(ShipOrderStatus.Active, ship.CurrentOrder?.Status);
                Assert.NotNull(ship.Maneuver);
            });
    }

    [Fact]
    public void MoveRejectsEveryMemberWhenOneMemberIsNotControlledByTheSource()
    {
        var otherController = new ActorController(
            ActorControllerKind.Player,
            new CommandSourceId("other-player"));
        GameSession session = CreateFourShipSession(otherController);

        GameplayCommandRecord record = session.SubmitCommand(
            GameSessionTestFixture.Player,
            new MoveShipGroupCommand(
                [new ShipId(1), new ShipId(2), new ShipId(3), new ShipId(4)],
                GameSessionTestFixture.Position(1_000, 2_000)));

        Assert.Equal(CommandResultStatus.Rejected, record.Result.Status);
        Assert.Equal(CommandRejectionCodes.InvalidSource, record.Result.RejectionCode);
        Assert.All(
            session.CaptureSnapshot().Ships,
            ship =>
            {
                Assert.Null(ship.CurrentOrder);
                Assert.Null(ship.Motion);
                Assert.Null(ship.Maneuver);
            });
    }

    [Fact]
    public void CancelCancelsCurrentOrdersAndTreatsIdleMembersAsNoOps()
    {
        GameSession session = CreateFourShipSession();
        foreach (uint id in new uint[] { 1, 3 })
        {
            GameplayCommandRecord move = session.SubmitCommand(
                GameSessionTestFixture.Player,
                new MoveShipCommand(
                    new ShipId(id),
                    GameSessionTestFixture.Destination(id * 100, 0),
                    OrderPlacement.ReplaceAll));
            Assert.Equal(CommandResultStatus.Accepted, move.Result.Status);
        }

        GameplayCommandRecord cancellation = session.SubmitCommand(
            GameSessionTestFixture.Player,
            new CancelShipGroupCommand(
                [new ShipId(4), new ShipId(1), new ShipId(3), new ShipId(2)]));

        Assert.Equal(CommandResultStatus.Accepted, cancellation.Result.Status);
        Assert.Equal(ShipOrderStatus.Cancelled, Ship(session, 1).CurrentOrder?.Status);
        Assert.Equal(ShipOrderStatus.Cancelled, Ship(session, 3).CurrentOrder?.Status);
        Assert.Null(Ship(session, 2).CurrentOrder);
        Assert.Null(Ship(session, 4).CurrentOrder);
        Assert.All(
            session.CaptureSnapshot().Ships,
            ship =>
            {
                Assert.Null(ship.Motion);
                Assert.Null(ship.Maneuver);
            });
    }

    [Fact]
    public void CancelRejectsEveryMemberWhenOneMemberIsNotControlledByTheSource()
    {
        var otherController = new ActorController(
            ActorControllerKind.Player,
            new CommandSourceId("other-player"));
        GameSession session = CreateFourShipSession(otherController);
        GameplayCommandRecord move = session.SubmitCommand(
            GameSessionTestFixture.Player,
            new MoveShipCommand(
                new ShipId(1),
                GameSessionTestFixture.Destination(100, 0),
                OrderPlacement.ReplaceAll));
        Assert.Equal(CommandResultStatus.Accepted, move.Result.Status);

        GameplayCommandRecord cancellation = session.SubmitCommand(
            GameSessionTestFixture.Player,
            new CancelShipGroupCommand(
                [new ShipId(1), new ShipId(2), new ShipId(3), new ShipId(4)]));

        Assert.Equal(CommandResultStatus.Rejected, cancellation.Result.Status);
        Assert.Equal(CommandRejectionCodes.InvalidSource, cancellation.Result.RejectionCode);
        Assert.Equal(ShipOrderStatus.Active, Ship(session, 1).CurrentOrder?.Status);
        Assert.NotNull(Ship(session, 1).Maneuver);
    }

    private static GameSession CreateFourShipSession(
        ActorController? thirdShipController = null)
    {
        InitialShipSetup[] ships = Enumerable.Range(1, 4)
            .Select(id => new InitialShipSetup(
                new EntityId((ulong)id),
                new ShipId((uint)id),
                new InventoryId((uint)id),
                GameSessionTestFixture.Principal,
                GameSessionTestFixture.Design,
                GameSessionTestFixture.Position(0, 0),
                id == 3
                    ? thirdShipController ?? GameSessionTestFixture.PlayerController
                    : GameSessionTestFixture.PlayerController))
            .ToArray();
        var setup = new GameSessionSetup(
            [new StarSystem(GameSessionTestFixture.System, "Test System")],
            ships,
            GameSessionTestFixture.Relationships,
            GameSessionTestFixture.RootSeed,
            factRetentionCapacity: 256, playerCommandSource: GameSessionTestFixture.Player);

        return new GameSession(
            setup,
            new DirectLocalNavigationPlanner(
                new ChebyshevLocalTravelTimeEstimator(millisecondsPerMapUnit: 1)));
    }

    private static GameShipSnapshot Ship(GameSession session, uint id) =>
        Assert.Single(session.CaptureSnapshot().Ships, ship => ship.Id == new ShipId(id));
}
