using System.Collections.ObjectModel;
using System.Diagnostics;
using GalaxyCommand.Simulation;

namespace GalaxyCommand.Benchmarks;

internal sealed class ManeuverGroupMoveBurstBenchmarkScenario : IBenchmarkScenario
{
    /// <summary>
    /// Measures one atomic group submission separately from session setup and later simulation advancement.
    /// The final digest verifies the authoritative outcome of the accepted order.
    /// </summary>
    public ScenarioCorrectnessResult Run(ResolvedBenchmarkScenario configuration)
    {
        int memberCount = configuration.GetInt32(BenchmarkParameterNames.ShipCount);
        long distance = configuration.Get(BenchmarkParameterNames.DestinationDistance);
        var source = new CommandSource(CommandSourceKind.Player, new CommandSourceId("benchmark-player"));
        InitialShipSetup[] ships = CreateMembers(memberCount, source);
        var destination = ScenarioSetup.Position(1, distance, distance * 3 / 25);
        var command = new MoveShipGroupCommand(ships.Select(ship => ship.Id), destination);
        IReadOnlyList<SystemPosition> formation = new BasicGroupMoveFormationResolver().Resolve(command.ShipIds, destination);
        var travelDuration = new SimulationDuration(configuration.GetUInt64(BenchmarkParameterNames.TravelDurationMilliseconds));
        using var session = new GameSession(
            new GameSessionSetup(ScenarioSetup.CreateSystems(1), ships, ScenarioSetup.Relationships, ScenarioSetup.RootSeed,
                configuration.GetInt32(BenchmarkParameterNames.FactRetentionCapacity), playerCommandSource: source),
            new DirectLocalNavigationPlanner(new FixedTravelTimeEstimator(travelDuration)));

        long allocatedBefore = GC.GetTotalAllocatedBytes(true);
        long started = Stopwatch.GetTimestamp();
        GameplayCommandRecord submitted = session.SubmitCommand(source, command);
        double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        long allocated = GC.GetTotalAllocatedBytes(true) - allocatedBefore;
        ScenarioSetup.RequireAccepted(submitted, configuration.Id);

        int activated = session.CaptureSnapshot().Ships.Count(ship => ship.CurrentOrder?.Status == ShipOrderStatus.Active
            && ship.Maneuver is not null);
        session.AdvanceTo(new SimulationTime(configuration.GetUInt64(BenchmarkParameterNames.SimulatedDurationMilliseconds)));
        int settled = session.CaptureSnapshot().Ships.Count(ship => ship.CurrentOrder?.Status == ShipOrderStatus.Completed
            && ship.Velocity == ShipVelocity.Zero && ship.Position == formation[checked((int)ship.Id.Value - 1)]);
        ScenarioCorrectnessResult result = ScenarioResult.Create(session, configuration);
        var counts = new Dictionary<string, long>(result.Counts, StringComparer.Ordinal)
        {
            ["groupMembersActivated"] = activated,
            ["groupMembersSettled"] = settled,
        };
        return result with
        {
            Counts = new ReadOnlyDictionary<string, long>(counts),
            DomainMeasurements = new Dictionary<string, BenchmarkDomainMeasurement>(StringComparer.Ordinal)
            {
                ["groupMoveSubmission"] = new(elapsed, allocated),
            },
        };
    }

    /// <summary>Spreads stock ships on a grid with varied headings to exercise distinct local routes.</summary>
    private static InitialShipSetup[] CreateMembers(int count, CommandSource source)
    {
        InitialShipSetup template = ScenarioSetup.CreateShips(1, 1)[0];
        var controller = new ActorController(ActorControllerKind.Player, source.Id);
        var ships = new InitialShipSetup[count];
        for (int index = 0; index < count; index++)
        {
            ulong id = (ulong)index + 1;
            long x = index % 16 * 150;
            long y = index / 16 * 150L;
            ships[index] = new InitialShipSetup(new EntityId(id), new ShipId(id), new InventoryId(id),
                template.PrincipalId, template.Design, ScenarioSetup.Position(1, x, y), controller,
                new ShipHeading((uint)(index % 3) * 45_000));
        }

        return ships;
    }
}
