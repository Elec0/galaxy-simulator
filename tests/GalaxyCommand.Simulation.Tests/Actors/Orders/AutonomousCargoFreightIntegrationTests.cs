using GalaxyCommand.Content;
using GalaxyCommand.Simulation;
using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class AutonomousCargoFreightIntegrationTests
{
    private static readonly PrincipalId Faction = GameSessionTestFixture.Principal;
    private static readonly ShipId FreightCapableCollector = new(2);
    private static readonly ShipId FreeCollector = new(3);
    private static readonly CommandSourceId FreightController = new("freight-and-salvage");
    private static readonly SimulationTime DirectiveExpiry = new(10);

    [Fact]
    public void FreshFreightOccupiesTheEligibleShipBeforeCargoSelection()
    {
        using GameSession session = Create(bindingAssignment: false);
        EntityId looseCargo = Assert.Single(session.CaptureVisibleCargo()).EntityId;

        session.AdvanceTo(SimulationTime.Zero);

        TransportJobCheckpoint job = Assert.IsType<TransportJobCheckpoint>(
            Assert.Single(session.CaptureCheckpoint().Value!.Economy!.Transport.Board.Jobs));
        Assert.Equal(FreightCapableCollector, job.ShipId);
        GameShipSnapshot freighter = session.CaptureSnapshot().Ships.Single(ship => ship.Id == FreightCapableCollector);
        Assert.Equal(AutonomousCargoWaitReason.Freight, freighter.AutonomousCargoWork?.Reason);
        Assert.Null(freighter.CurrentOrder);
        GameplayCommandRecord cargoAdmission = Assert.Single(session.CommandRecords,
            record => record.Envelope.Command is CollectCargoObjectCommand);
        var collect = Assert.IsType<CollectCargoObjectCommand>(cargoAdmission.Envelope.Command);
        Assert.Equal(CommandResultStatus.Accepted, cargoAdmission.Result.Status);
        Assert.Equal(FreeCollector, collect.ShipId);
        Assert.Equal(looseCargo, collect.TargetEntityId);
    }

    [Fact]
    public void ExpiringBindingFreightDirectionReleasesTheShipToSelectCargo()
    {
        using GameSession session = Create(bindingAssignment: true);
        EntityId looseCargo = Assert.Single(session.CaptureVisibleCargo()).EntityId;

        session.AdvanceTo(new SimulationTime(DirectiveExpiry.Milliseconds - 1));

        GameShipSnapshot blocked = session.CaptureSnapshot().Ships.Single(ship => ship.Id == FreightCapableCollector);
        Assert.Null(blocked.CurrentOrder);
        Assert.Equal(new AutonomousCargoWorkView(AutonomousCargoWaitReason.BindingDirection, null, Faction),
            blocked.AutonomousCargoWork);
        Assert.DoesNotContain(session.CommandRecords, record => record.Envelope.Command is CollectCargoObjectCommand);

        session.AdvanceTo(DirectiveExpiry);

        GameplayCommandRecord cargoAdmission = Assert.Single(session.CommandRecords,
            record => record.Envelope.Command is CollectCargoObjectCommand);
        var collect = Assert.IsType<CollectCargoObjectCommand>(cargoAdmission.Envelope.Command);
        Assert.Equal(CommandResultStatus.Accepted, cargoAdmission.Result.Status);
        Assert.Equal(FreightCapableCollector, collect.ShipId);
        Assert.Equal(looseCargo, collect.TargetEntityId);
    }

    private static GameSession Create(bool bindingAssignment)
    {
        var item = new PhysicalDefinition(QualifiedContentKey.Create("test.cargo", "cargo", "salvage"),
            PhysicalHoldingKind.Discrete, new(4));
        var cargoPolicy = new CargoDispositionPolicy(QualifiedContentKey.Create("test.cargo", "cargo-policy", "freight-order"),
            1, 1, 1, 1, Enum.GetValues<CargoLossCause>().Select(cause =>
                new KeyValuePair<CargoLossCause, CargoRecoveryFraction>(cause, new(1, 1))),
            1, 0, new(20_000), new(1_000), new(1_000), new(100));
        var collectorDesign = new ShipDesign(new(2), "Salvage collector", new ConstructionRecipe([], new(1)), new(10),
            GameSessionTestFixture.ManeuverCapability, 10_000, 5_000, autonomousCargoCollection: true);
        SystemPosition cargoPosition = GameSessionTestFixture.Position(0, 0);
        var ships = new List<InitialShipSetup>
        {
            new(new(1), new(1), new(1), Faction, GameSessionTestFixture.Design,
                cargoPosition, GameSessionTestFixture.PlayerController, cargo: [item]),
            new(new(2), FreightCapableCollector, new(2), Faction, collectorDesign, cargoPosition,
                new(ActorControllerKind.Autonomous, FreightController)),
        };
        if (!bindingAssignment)
            ships.Add(new(new(3), FreeCollector, new(3), Faction, collectorDesign, cargoPosition,
                new(ActorControllerKind.Autonomous, new("salvage-only"))));

        var navigation = new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(1));
        var economy = CreateEconomy(navigation, bindingAssignment);
        var setup = new GameSessionSetup([new StarSystem(cargoPosition.SystemId, "System")], ships,
            new ConnectorTopology([], []), [], economy, GameSessionTestFixture.Relationships,
            GameSessionTestFixture.RootSeed, 256, GameSessionTestFixture.Player, cargoPolicy: cargoPolicy);
        var session = new GameSession(setup, navigation);
        GameplayCommandRecord sourceCommand = session.SubmitCommand(GameSessionTestFixture.Player,
            new MoveShipCommand(new(1), new NavigationDestination.Position(cargoPosition), OrderPlacement.ReplaceAll));
        Assert.True(session.CommitCargoDisposition(new(new(new CargoDispositionTrigger.Command(sourceCommand.Envelope.Sequence), new(1), 0),
            new(1), cargoPosition, CargoLossCause.FunctionalEjection, cargoPolicy,
            [new CargoDispositionSelection.Discrete(item.Key, new(1))], [])).WasApplied);
        return session;
    }

    private static GameSessionEconomySetup CreateEconomy(ISpatialNavigationPlanner navigation, bool bindingAssignment)
    {
        MaterialId freight = new(1);
        var locations = new Dictionary<LocationId, SystemPosition>
        {
            [new(1)] = GameSessionTestFixture.Position(100, 0),
            [new(2)] = GameSessionTestFixture.Position(0, 0),
        };
        return new GameSessionEconomySetup(
            [new(new(4), new(20), [new(freight, new(5))]), new(new(5), new(20), [])],
            [new(new(1), new(4), new(1), locations[new(1)]), new(new(2), new(5), new(2), locations[new(2)])],
            [new(new(1), new Recipe([], freight, new(1), new(1)), new(1), false),
             new(new(2), new Recipe([new(freight, new(1))], new(2), new(1), new(1)), new(1), false)],
            [], [], [], bindingAssignment ? [] : [new(FreightCapableCollector, new(2))],
            new HierarchicalLogisticsNavigation(locations, navigation), new(SimulationDuration.Zero, new(1), new(1)),
            planningDelegations: bindingAssignment ? [new(Faction, FreightCapableCollector, FreightController)] : [],
            initialPlanningDirections: bindingAssignment
                ? [new(Faction, new(1), new PlanningAssignmentDirection(new FreightPlanningTerms(new(5), new(2), freight, new(1)), []),
                    [FreightCapableCollector], ExpiresAt: DirectiveExpiry)]
                : []);
    }
}
