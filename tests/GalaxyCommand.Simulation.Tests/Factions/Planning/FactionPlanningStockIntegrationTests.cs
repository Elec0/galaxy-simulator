using GalaxyCommand.Simulation;
using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class FactionPlanningStockIntegrationTests
{
    private static readonly PrincipalId Faction = GameSessionTestFixture.Principal;
    private static readonly InventoryId StationStock = new(2);
    private static readonly MaterialId Regulators = new(1);
    private static readonly MaterialId SubstituteParts = new(2);
    private static readonly MaterialId DefenseAssembly = new(3);
    private static readonly MaterialId Controller = new(4);
    private static readonly MaterialId DepotHardware = new(5);
    private static readonly FacilityId DefenseLine = new(1);
    private static readonly FacilityId ControllerLine = new(2);
    private static readonly FacilityId DepotLine = new(3);
    private static readonly FacilityId AlternateControllerLine = new(4);
    private static readonly FacilityId UnapprovedControllerLine = new(5);
    private static readonly SimulationTime Deadline = new(20_000);

    [Theory]
    [InlineData(CouncilStyle.Charter, CouncilRole.Military, CouncilDecisionSource.Charter)]
    [InlineData(CouncilStyle.ChairLed, CouncilRole.Industry, CouncilDecisionSource.Chair)]
    public void GovernmentCanChooseDifferentWorkFromTheSameStationStock(
        CouncilStyle style, CouncilRole winningRole, CouncilDecisionSource expectedSource)
    {
        using GameSession session = CreateSession(8,
            [Facility(DefenseLine, DefenseAssembly, 6), Facility(ControllerLine, Controller, 5)],
            [
                Request(CouncilRole.Military, DefenseLine, DefenseAssembly, CouncilOutcomeTier.EssentialOperation),
                Request(CouncilRole.Industry, ControllerLine, Controller, CouncilOutcomeTier.ExistingCommitment),
            ],
            new(style, CouncilRole.Industry));

        session.AdvanceTo(SimulationTime.Zero);

        Assert.Equal([winningRole], AdmittedRoles(session));
        Assert.Equal(expectedSource, Assert.Single(Assert.Single(session.CaptureFactionDisputes().Disputes).Decisions).Source);
        Assert.Equal(new Quantity(winningRole == CouncilRole.Military ? 2UL : 3UL), Stored(session, Regulators));
    }

    [Fact]
    public void ThreeIndividuallyCompatiblePairsStillCompeteForTheWholeStockPool()
    {
        using GameSession session = CreateSession(8,
            [Facility(DefenseLine, DefenseAssembly, 4), Facility(ControllerLine, Controller, 4),
                Facility(DepotLine, DepotHardware, 4)],
            [
                Request(CouncilRole.Military, DefenseLine, DefenseAssembly, CouncilOutcomeTier.EssentialOperation),
                Request(CouncilRole.Industry, ControllerLine, Controller, CouncilOutcomeTier.ExistingCommitment),
                Request(CouncilRole.Logistics, DepotLine, DepotHardware, CouncilOutcomeTier.StandingGoal),
            ]);

        session.AdvanceTo(SimulationTime.Zero);

        Assert.Equal([CouncilRole.Military, CouncilRole.Industry], AdmittedRoles(session));
        Assert.Equal(PlanningRequestDisposition.Deferred, session.CaptureFactionPlanningRequests()
            .Single(request => request.Role == CouncilRole.Logistics).Disposition);
        Assert.Equal(Quantity.Zero, Stored(session, Regulators));
        CouncilDisputeDecision decision = Assert.Single(Assert.Single(session.CaptureFactionDisputes().Disputes).Decisions);
        Assert.Equal(2, decision.SelectedRequests.Count);
        Assert.Empty(ProductionLine(session, DepotLine).Jobs);
    }

    [Fact]
    public void MajorityCanChooseTwoCompatibleRequestsOverTheDefaultChartersSingleWinner()
    {
        ProductionFacilitySetup[] facilities = [
            Facility(DefenseLine, DefenseAssembly, 6), Facility(ControllerLine, Controller, 4),
            Facility(DepotLine, DepotHardware, 4),
        ];
        InitialPlanningRequest[] requests = [
            Request(CouncilRole.Military, DefenseLine, DefenseAssembly, CouncilOutcomeTier.EssentialOperation),
            Request(CouncilRole.Industry, ControllerLine, Controller, CouncilOutcomeTier.ExistingCommitment),
            Request(CouncilRole.Logistics, DepotLine, DepotHardware, CouncilOutcomeTier.StandingGoal),
        ];
        using GameSession charter = CreateSession(8, facilities, requests);
        using GameSession majority = CreateSession(8, facilities, requests, new(CouncilStyle.Majority));

        charter.AdvanceTo(SimulationTime.Zero);
        majority.AdvanceTo(SimulationTime.Zero);

        Assert.Equal([CouncilRole.Military], AdmittedRoles(charter));
        Assert.Equal([CouncilRole.Industry, CouncilRole.Logistics], AdmittedRoles(majority));
        Assert.Equal(CouncilDecisionSource.Majority,
            Assert.Single(Assert.Single(majority.CaptureFactionDisputes().Disputes).Decisions).Source);
        Assert.Empty(ProductionLine(majority, DefenseLine).Jobs);
        Assert.Equal(Quantity.Zero, Stored(majority, Regulators));
    }

    [Fact]
    public void CompatibleProductionUsesTheStockWithoutOpeningADispute()
    {
        using GameSession session = CreateSession(11,
            [Facility(DefenseLine, DefenseAssembly, 6), Facility(ControllerLine, Controller, 5)],
            [
                Request(CouncilRole.Military, DefenseLine, DefenseAssembly, CouncilOutcomeTier.EssentialOperation),
                Request(CouncilRole.Industry, ControllerLine, Controller, CouncilOutcomeTier.ExistingCommitment),
            ]);

        session.AdvanceTo(SimulationTime.Zero);

        Assert.Equal([CouncilRole.Military, CouncilRole.Industry], AdmittedRoles(session));
        Assert.Empty(session.CaptureFactionDisputes().Disputes);
        Assert.Equal(Quantity.Zero, Stored(session, Regulators));
    }

    [Fact]
    public void TargetedRevisionUsesOnlyTheApprovedAlternateAndPreservesTheSpentRoundOnRestore()
    {
        using GameSession original = CreateSession(8,
            [
                Facility(DefenseLine, DefenseAssembly, 6),
                Facility(ControllerLine, Controller, 5),
                Facility(AlternateControllerLine, Controller, 2, substituteParts: 2),
                Facility(UnapprovedControllerLine, Controller, 1),
            ],
            [
                Request(CouncilRole.Military, DefenseLine, DefenseAssembly, CouncilOutcomeTier.EssentialOperation),
                Request(CouncilRole.Industry, ControllerLine, Controller, CouncilOutcomeTier.ExistingCommitment) with
                {
                    Alternatives = [new ProductionPlanningTerms(AlternateControllerLine, Controller, Deadline)],
                },
            ],
            auxiliaryParts: 2);
        original.AdvanceTo(SimulationTime.Zero);

        Assert.Equal([CouncilRole.Military, CouncilRole.Industry], AdmittedRoles(original));
        Assert.Null(ProductionLine(original, ControllerLine).ActiveJobId);
        Assert.NotNull(ProductionLine(original, AlternateControllerLine).ActiveJobId);
        Assert.Empty(ProductionLine(original, UnapprovedControllerLine).Jobs);
        Assert.Equal(Quantity.Zero, Stored(original, Regulators));
        Assert.Equal(Quantity.Zero, Stored(original, SubstituteParts));

        CouncilDisputeRecord originalDispute = Assert.Single(original.CaptureFactionDisputes().Disputes);
        Assert.True(originalDispute.RevisionUsed);
        Assert.Single(originalDispute.Decisions, decision => decision.RevisionRequested);

        using GameSession restored = Restore(original);
        original.AdvanceTo(new(30_000));
        restored.AdvanceTo(new(30_000));

        Assert.All(restored.CaptureFactionPlanningRequests(), request =>
            Assert.Equal(PlanningRequestDisposition.Satisfied, request.Disposition));
        Assert.Equal(original.CaptureFactionPlanningRequests().Select(request => (request.Version, request.Disposition)),
            restored.CaptureFactionPlanningRequests().Select(request => (request.Version, request.Disposition)));
        CouncilDisputeRecord restoredDispute = Assert.Single(restored.CaptureFactionDisputes().Disputes);
        Assert.Equal(originalDispute.Id, restoredDispute.Id);
        Assert.True(restoredDispute.RevisionUsed);
        Assert.Single(restoredDispute.Decisions, decision => decision.RevisionRequested);
        Assert.Equal(new Quantity(1), Stored(restored, DefenseAssembly));
        Assert.Equal(new Quantity(1), Stored(restored, Controller));
        Assert.Empty(ProductionLine(restored, ControllerLine).Jobs);
        Assert.Empty(ProductionLine(restored, UnapprovedControllerLine).Jobs);
    }

    private static CouncilRole[] AdmittedRoles(GameSession session) => session.CaptureFactionPlanningRequests()
        .Where(request => request.Disposition == PlanningRequestDisposition.Admitted)
        .Select(request => request.Role).Order().ToArray();

    private static ProductionLineCheckpoint ProductionLine(GameSession session, FacilityId facility) =>
        session.CaptureCheckpoint().Value!.Economy!.Production.Lines.Single(line => line?.FacilityId == facility)!;

    private static Quantity Stored(GameSession session, MaterialId material) =>
        session.CaptureCheckpoint().Value!.Lifecycle.Inventories.Inventories.Single(inventory => inventory.Id == StationStock)
            .StoredMaterials.SingleOrDefault(entry => entry.MaterialId == material)?.Quantity ?? Quantity.Zero;

    private static InitialPlanningRequest Request(CouncilRole role, FacilityId facility, MaterialId output,
        CouncilOutcomeTier tier) =>
        new(Faction, role, new(facility.Value), new ProductionPlanningTerms(facility, output, Deadline),
            Outcomes: [new(FormattableString.Invariant($"stock/{facility.Value}"), tier, Deadline)]);

    private static ProductionFacilitySetup Facility(FacilityId facility, MaterialId output, ulong regulators,
        ulong substituteParts = 0) =>
        new(facility,
            new Recipe(MaterialStock(regulators, substituteParts), output, new(1), new(2)),
            new Throughput(1), Repeat: false, PlanningControlled: true);

    private static KeyValuePair<MaterialId, Quantity>[] MaterialStock(ulong regulators, ulong substituteParts) =>
        substituteParts == 0 ? [new(Regulators, new(regulators))]
            : [new(Regulators, new(regulators)), new(SubstituteParts, new(substituteParts))];

    private static GameSession CreateSession(ulong regulators, ProductionFacilitySetup[] lines,
        InitialPlanningRequest[] requests, CouncilGovernment? government = null, ulong auxiliaryParts = 0)
    {
        SystemPosition position = GameSessionTestFixture.Position(0, 0);
        var navigation = new DirectLocalNavigationPlanner(new ChebyshevLocalTravelTimeEstimator(1));
        var economy = new GameSessionEconomySetup(
            [new(StationStock, new(40), MaterialStock(regulators, auxiliaryParts))],
            lines.Select(line => new EconomyFacilitySetup(line.FacilityId, StationStock, new(line.FacilityId.Value), position)),
            lines, [], [], [], [],
            new HierarchicalLogisticsNavigation(lines.ToDictionary(line => new LocationId(line.FacilityId.Value), _ => position), navigation),
            new TransportTiming(SimulationDuration.Zero, new(2), new(2)),
            initialPlanningRequests: requests,
            factionGovernments: government is null ? null : [new(Faction, government)]);
        var setup = new GameSessionSetup([new StarSystem(GameSessionTestFixture.System, "System")], [],
            new ConnectorTopology([], []), [], economy, GameSessionTestFixture.Relationships,
            GameSessionTestFixture.RootSeed, 256, GameSessionTestFixture.Player);
        return new(setup, navigation);
    }

    private static GameSession Restore(GameSession original)
    {
        SaveJsonLimits limits = new(16_777_216, 128, 65_536, 100_000);
        var metadata = new GameSessionSaveMetadata(Guid.Parse("5f336859-73eb-4b70-9f57-4b30dccca971"),
            DateTimeOffset.UnixEpoch, "faction-stock-revision");
        var encoded = SaveContentTestFixture.Encode(original, metadata, limits);
        Assert.True(encoded.IsSuccess, encoded.Failure?.Message);
        var restored = SaveContentTestFixture.Restore(encoded.Value!, limits, original);
        Assert.True(restored.IsSuccess, restored.Failure?.Message);
        return restored.Value!;
    }
}
