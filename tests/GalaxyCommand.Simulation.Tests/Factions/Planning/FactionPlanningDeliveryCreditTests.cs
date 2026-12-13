using GalaxyCommand.Simulation.Factions.Planning;

namespace GalaxyCommand.Simulation.Tests;

public sealed class FactionPlanningDeliveryCreditTests
{
    private static readonly PrincipalId Faction = new(1);
    private static readonly PlanningObjectiveId Objective = new(1);
    private static readonly InventoryId Destination = new(2);
    private static readonly LocationId Location = new(1);
    private static readonly MaterialId Cargo = new(1);

    [Fact]
    public void RevisionCreditsTheEarlierDeliveryAndOnlyNeedsTheRemainingQuantity()
    {
        var planning = new FactionPlanningDomain();
        var transport = new TransportFixture();
        PlanningRequest first = Submit(planning, Terms(6));
        TransportJobId firstJob = transport.Dispatch(6, new(0));
        planning.RecordTransportAdmission(first.Version, firstJob);
        FreightPlanningTerms increased = Terms(8);
        PlanningRequest current = planning.Revise(first.Version, increased);
        var delivery = transport.Finish(firstJob);

        Assert.True(planning.RecordFreightDelivery(first.Version, delivery.Job, delivery.At));
        Assert.False(planning.RecordFreightDelivery(first.Version, delivery.Job, delivery.At));
        Assert.Equal(new Quantity(6), planning.CreditedFreightQuantity(current.Version.Id, increased));
        Assert.Equal(new Quantity(2), planning.RemainingFreightQuantity(current.Version.Id, increased));

        planning.ForgetTransportAdmission(first.Version.Id);
        TransportJobId balanceJob = transport.Dispatch(2, new(20));
        planning.RecordTransportAdmission(current.Version, balanceJob);
        var balance = transport.Finish(balanceJob);
        Assert.True(planning.RecordFreightDelivery(current.Version, balance.Job, balance.At));
        Assert.Equal(Quantity.Zero, planning.RemainingFreightQuantity(current.Version.Id, increased));
    }

    [Fact]
    public void CreditsRequireTheSameNeedDestinationMaterialAndActualDeliveryWindow()
    {
        var planning = new FactionPlanningDomain();
        var transport = new TransportFixture();
        PlanningRequest original = Submit(planning, Terms(6));
        TransportJobId job = transport.Dispatch(6, new(0));
        planning.RecordTransportAdmission(original.Version, job);
        var delivery = transport.Finish(job);
        Assert.True(planning.RecordFreightDelivery(original.Version, delivery.Job, delivery.At));

        var current = Terms(8) with { LatestDelivery = delivery.At };
        PlanningRequestId id = original.Version.Id;
        Assert.Equal(new Quantity(6), planning.CreditedFreightQuantity(id, current));
        Assert.Equal(Quantity.Zero, planning.CreditedFreightQuantity(id,
            current with { LatestDelivery = new(delivery.At.Milliseconds - 1) }));
        Assert.Equal(Quantity.Zero, planning.CreditedFreightQuantity(id, current with { DestinationInventory = new(3) }));
        Assert.Equal(Quantity.Zero, planning.CreditedFreightQuantity(id, current with { Material = new(2) }));
        Assert.Equal(new Quantity(6), planning.CreditedFreightQuantity(id, current with { SourceInventory = new(1) }));
        Assert.Equal(Quantity.Zero, planning.CreditedFreightQuantity(id, current with { SourceInventory = new(7) }));
        PlanningRequest replacement = planning.Replace(original.Version, new(2), current);
        Assert.Equal(new Quantity(8), planning.RemainingFreightQuantity(replacement.Version.Id, current));
    }

    [Fact]
    public void RestoredOwnerDeliveriesRemainCreditedAndDeduplicated()
    {
        var planning = new FactionPlanningDomain();
        var transport = new TransportFixture();
        PlanningRequest request = Submit(planning, Terms(8));
        TransportJobId job = transport.Dispatch(6, new(0));
        planning.RecordTransportAdmission(request.Version, job);
        var delivery = transport.Finish(job);
        planning.RecordFreightDelivery(request.Version, delivery.Job, delivery.At);
        PlanningFreightDeliveryCredit credited = Assert.Single(planning.CaptureFreightDeliveryCredits());

        var resumed = new FactionPlanningDomain();
        PlanningRequest recreated = Submit(resumed, Terms(8));
        resumed.RestoreFreightDeliveryCredits([credited], transport.Board);
        Assert.False(resumed.RecordFreightDelivery(recreated.Version, delivery.Job, delivery.At));
        Assert.Equal(new Quantity(2), resumed.RemainingFreightQuantity(recreated.Version.Id, Terms(8)));
        Assert.Equal(delivery.At, Assert.Single(resumed.CaptureFreightDeliveryCredits()).CompletedAt);
    }

    [Fact]
    public void ACheckpointCannotInventTheQuantityOfAnOwnerDelivery()
    {
        var transport = new TransportFixture();
        var planning = new FactionPlanningDomain();
        PlanningRequest request = Submit(planning, Terms(8));
        var delivery = transport.Finish(transport.Dispatch(6, new(0)));
        var invalid = new PlanningFreightDeliveryCredit(request.Version, delivery.Job.Id,
            new(1), Destination, Cargo, new Quantity(7), delivery.At);

        Assert.Throws<ArgumentException>(() => planning.RestoreFreightDeliveryCredits([invalid], transport.Board));
        Assert.Throws<ArgumentException>(() => planning.RestoreFreightDeliveryCredits(
            [invalid with { Quantity = new(6), SourceInventoryId = new(7) }], transport.Board));
        Assert.Empty(planning.CaptureFreightDeliveryCredits());
    }

    [Fact]
    public void AMatchingOwnerDeliveryRequiresAnExactPlanningAdmission()
    {
        var planning = new FactionPlanningDomain();
        var transport = new TransportFixture();
        PlanningRequest request = Submit(planning, Terms(6));
        var delivery = transport.Finish(transport.Dispatch(6, new(0)));

        Assert.Throws<InvalidOperationException>(() => planning.RecordFreightDelivery(request.Version, delivery.Job, delivery.At));
        Assert.Equal(Quantity.Zero, planning.CreditedFreightQuantity(request.Version.Id, Terms(6)));
    }

    private static PlanningRequest Submit(FactionPlanningDomain planning, FreightPlanningTerms terms) =>
        planning.Submit(Faction, CouncilRole.Logistics, Objective, terms);

    private static FreightPlanningTerms Terms(ulong units) => new(Destination, Location, Cargo, new(units));

    private sealed class TransportFixture
    {
        private static readonly InventoryId Source = new(1);
        private static readonly InventoryId Hold = new(3);
        private readonly InventoryRegistry _inventories = new();
        private readonly RouteGraph _routes = new();
        private readonly ShipRegistry _ships = new();
        private readonly Freighter _ship;
        private readonly TransportIdSequences _ids = new();
        private readonly IdSequence<ReservationId> _outgoing = new();
        private readonly IdSequence<CapacityReservationId> _incoming = new();
        private readonly TransportTiming _timing = new(SimulationDuration.Zero, new(1_000), new(1_000));
        private readonly EventAgenda<TransportEvent> _agenda = new();

        internal TransportFixture()
        {
            _routes.AddLocation(Location);
            var source = new Inventory(Source, new(64));
            source.Add(Cargo, new(64));
            _inventories.Add(source);
            _inventories.Add(new Inventory(Destination, new(64)));
            _inventories.Add(new Inventory(Hold, new(64)));
            var ship = new Ship(new(1), new(1), new(1), Location, Hold);
            _ships.AddFreighter(ship);
            _ship = _ships.GetFreighter(ship.Id)!;
            Board.PublishSupply(_ids, Source, Location, Cargo, new(64));
        }

        internal TransportBoard Board { get; } = new();

        internal TransportJobId Dispatch(ulong units, SimulationTime start)
        {
            FactionFreightOption quote = Assert.Single(LogisticsSystem.AssessFactionFreight(Board, [_ship], _inventories,
                _routes, _timing, new(Destination, Location, Cargo, new(units)), start).Options);
            TransportJobId job = Assert.IsType<TransportJobId>(
                LogisticsSystem.TryAdmitFactionFreight(quote, Board, _ids, _outgoing, _ships, _inventories,
                    _routes, _timing, start));
            Board.StartOrRetry(job, _ship, _inventories, _incoming, _routes, _agenda, _timing, start);
            return job;
        }

        internal (TransportJob Job, SimulationTime At) Finish(TransportJobId job)
        {
            SimulationTime at = _agenda.CurrentTime;
            while (Board.GetJob(job)?.Status != TransportJobStatus.Completed
                   && _agenda.PopNextThrough(new SimulationTime(ulong.MaxValue)) is { } scheduled)
            {
                at = scheduled.Key.Timestamp;
                Board.HandleEvent(scheduled.Payload, _ship, _inventories, _incoming, _routes, _agenda, _timing, at);
            }

            TransportJob complete = Assert.IsType<TransportJob>(Board.GetJob(job));
            Assert.Equal(TransportJobStatus.Completed, complete.Status);
            return (complete, at);
        }
    }
}
