using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class PlanningDirectionRuntimeTests
{
    private static readonly PrincipalId Faction = GameSessionTestFixture.Principal;
    private static readonly ShipId Delegate = GameSessionTestFixture.Ship;
    private static readonly ShipId NonDelegate = new(2);
    private static readonly CommandSourceId Autonomous = new("direction-controller");

    [Fact]
    public void TrustedSetupPublishesEachDirectionFormOnlyToItsAuthorizedShip()
    {
        using GameSession session = CreateSession(
        [
            new(Faction, new(1), new PlanningPriorityDirection(PlanningWorkKind.Freight, 5), [Delegate]),
            new(Faction, new(2), new PlanningConstraintDirection(PlanningWorkKind.Mining, PlanningConstraintMode.Prohibit), [Delegate]),
            new(Faction, new(3), new PlanningAssignmentDirection(new FreightPlanningTerms(new(1), new(1), new(1), new Quantity(2)), []), [Delegate]),
        ]);

        IReadOnlyList<PlanningDirectionSelection> published = session.CaptureFactionDirections(Delegate);
        Assert.Collection(published,
            item => Assert.IsType<PlanningPriorityDirection>(item.Direction.Terms),
            item => Assert.IsType<PlanningConstraintDirection>(item.Direction.Terms),
            item => Assert.IsType<PlanningAssignmentDirection>(item.Direction.Terms));
        Assert.Empty(session.CaptureFactionDirections(NonDelegate));
        Assert.Empty(session.CaptureFactionDirections(new ShipId(999)));
        Assert.Empty(session.CommandRecords);
    }

    [Fact]
    public void GameSessionRejectsAnAuthoredDirectionWithoutMatchingDelegation()
    {
        Assert.Throws<InvalidOperationException>(() => CreateSession(
        [
            new(Faction, new(1), new PlanningPriorityDirection(PlanningWorkKind.Freight, 5), [NonDelegate]),
        ]));
    }

    [Fact]
    public void LiveControlOverrideSuppressesDirectionAndInvalidatesOldSelections()
    {
        using GameSession session = CreateSession(
        [
            new(Faction, new(1), new PlanningPriorityDirection(PlanningWorkKind.Freight, 5), [Delegate]),
        ]);
        var script = new CommandSource(CommandSourceKind.Script, new CommandSourceId("story:override"));
        PlanningDirectionSelection initial = Assert.Single(session.CaptureFactionDirections(Delegate));
        Assert.True(session.CanAdmitFactionDirection(initial));

        GameplayCommandRecord overridden = session.SubmitCommand(script,
            new BeginScriptedOverrideCommand(Delegate, new ActorOverrideReasonId("direction-test"), default));
        Assert.Equal(CommandResultStatus.Accepted, overridden.Result.Status);
        Assert.Empty(session.CaptureFactionDirections(Delegate));
        Assert.False(session.CanAdmitFactionDirection(initial));

        GameplayCommandRecord released = session.SubmitCommand(script,
            new EndScriptedOverrideCommand(Delegate, ScriptedOverrideReleasePolicy.CancelOutstanding, new(1)));
        Assert.Equal(CommandResultStatus.Accepted, released.Result.Status);
        PlanningDirectionSelection resumed = Assert.Single(session.CaptureFactionDirections(Delegate));
        Assert.Equal(new ActorControlRevision(2), resumed.ControlRevision);
        Assert.False(session.CanAdmitFactionDirection(initial));
        Assert.True(session.CanAdmitFactionDirection(resumed));
    }

    [Fact]
    public void AuthoredDirectionKeepsItsEffectiveWindowAcrossSaveRestore()
    {
        using GameSession original = CreateSession(
        [
            new(Faction, new(1), new PlanningPriorityDirection(PlanningWorkKind.Freight, 5), [Delegate],
                EffectiveFrom: new(4), ExpiresAt: new(7)),
        ]);
        original.AdvanceTo(SimulationTime.Zero);
        Assert.Empty(original.CaptureFactionDirections(Delegate));

        var limits = new SaveJsonLimits(16_777_216, 128, 65_536, 100_000);
        var metadata = new GameSessionSaveMetadata(Guid.Parse("95365637-8146-487f-8cce-a3a6426bdcc0"),
            DateTimeOffset.UnixEpoch, "direction-test");
        var encoded = SaveContentTestFixture.Encode(original, metadata, limits);
        Assert.True(encoded.IsSuccess, encoded.Failure?.Message);
        var decoded = SaveContentTestFixture.Restore(encoded.Value!, limits, original);
        Assert.True(decoded.IsSuccess, decoded.Failure?.Message);
        using GameSession restored = decoded.Value!;
        restored.AdvanceTo(new(4));

        Assert.Contains(restored.EventRecords, item => item.Timestamp == new SimulationTime(4)
            && item.Kind is GameEventKind.FactionPlanningReevaluation);
        PlanningDirectionSelection selected = Assert.Single(restored.CaptureFactionDirections(Delegate));
        Assert.Equal(new PlanningDirectionVersion(new(1), 1), selected.Direction.Version);
        restored.AdvanceTo(new(7));
        Assert.Contains(restored.EventRecords, item => item.Timestamp == new SimulationTime(7)
            && item.Kind is GameEventKind.FactionPlanningReevaluation);
        Assert.Empty(restored.CaptureFactionDirections(Delegate));
        Assert.False(restored.CanAdmitFactionDirection(selected));
    }

    private static GameSession CreateSession(IReadOnlyList<InitialPlanningDirection> directions)
    {
        SystemPosition position = GameSessionTestFixture.Position(0, 0);
        var navigation = new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(1));
        var economy = new GameSessionEconomySetup([], [], [], [], [], [], [],
            new HierarchicalLogisticsNavigation(new Dictionary<LocationId, SystemPosition>(), navigation),
            new TransportTiming(SimulationDuration.Zero, new(2), new(2)),
            planningDelegations: [new(Faction, Delegate, Autonomous)], initialPlanningDirections: directions);
        var setup = new GameSessionSetup([new StarSystem(position.SystemId, "System")],
            [
                new InitialShipSetup(new(1), Delegate, new(1), Faction, GameSessionTestFixture.Design, position,
                    new ActorController(ActorControllerKind.Autonomous, Autonomous)),
                new InitialShipSetup(new(2), NonDelegate, new(2), Faction, GameSessionTestFixture.Design, position,
                    new ActorController(ActorControllerKind.Autonomous, new("not-delegated"))),
            ],
            new ConnectorTopology([], []), [], economy, GameSessionTestFixture.Relationships,
            GameSessionTestFixture.RootSeed, 256, GameSessionTestFixture.Player);
        return new(setup, navigation);
    }
}
