using GalaxyCommand.Simulation;

internal static class NativeFreight
{
    public static FreightResult Run(FreightScenario scenario)
    {
        var world = new FreightRun();
        world.StartOrRetry(SimulationTime.Zero);

        ApplyInventoryChange(scenario.BlockAt, () => world.Block(8));
        ApplyInventoryChange(scenario.FirstClearAt, () => world.Clear(4));
        ApplyInventoryChange(scenario.SecondClearAt, () => world.Clear(4));
        world.AdvanceTo(new SimulationTime((ulong)scenario.Through));
        return world.Result();

        void ApplyInventoryChange(int? when, Action change)
        {
            if (when is not { } time || time > scenario.Through)
            {
                return;
            }

            var now = new SimulationTime((ulong)time);
            world.AdvanceTo(now);
            change();
            world.StartOrRetry(now);
        }
    }

    private sealed class FreightRun
    {
        private static readonly MaterialId Freight = new(1);
        private static readonly MaterialId Blockers = new(2);
        private static readonly LocationId SourceLocation = new(1);
        private static readonly LocationId DestinationLocation = new(2);
        private static readonly TransportTiming Timing =
            new(SimulationDuration.Zero, new TransferRate(400), new TransferRate(400));

        private readonly RouteGraph _navigation = new();
        private readonly InventoryRegistry _inventories = new();
        private readonly ShipRegistry _ships = new();
        private readonly TransportBoard _board = new();
        private readonly TransportSystem _transport = new();
        private readonly IdSequence<CapacityReservationId> _capacityIds = new();
        private readonly EventAgenda<TransportEvent> _agenda = new();
        private readonly Inventory _source = new(new InventoryId(1), new Quantity(8));
        private readonly Inventory _destination = new(new InventoryId(2), new Quantity(8));
        private readonly TransportJob[] _jobs = new TransportJob[2];
        private readonly Inventory[] _cargo = new Inventory[2];
        private readonly Shipment[] _shipments = new Shipment[2];
        private int _peakWaiting;

        public FreightRun()
        {
            _navigation.AddLocation(SourceLocation);
            _navigation.AddLocation(DestinationLocation);
            _navigation.AddRoute(SourceLocation, DestinationLocation, new SimulationDuration(20));

            _source.Add(Freight, new Quantity(8));
            _inventories.Add(_source);
            _inventories.Add(_destination);
            var transportIds = new TransportIdSequences();
            var reservationIds = new IdSequence<ReservationId>();
            _board.PublishSupply(transportIds, _source.Id, SourceLocation, Freight, new Quantity(8));
            _board.PublishDemand(transportIds, _destination.Id, DestinationLocation, Freight,
                new Quantity(8), new DemandPriority(1), SimulationTime.Zero);

            for (var index = 0; index < _jobs.Length; index++)
            {
                var shipId = new ShipId((ulong)(index + 1));
                var cargo = new Inventory(new InventoryId((ulong)(index + 3)), new Quantity(4));
                _cargo[index] = cargo;
                _inventories.Add(cargo);
                _ships.AddFreighter(shipId, SourceLocation, cargo.Id);
                Freighter freighter = _ships.GetFreighter(shipId)
                    ?? throw new InvalidOperationException("Fixture freighter is missing.");
                TransportJobId jobId = _board.AssignBest(transportIds, reservationIds, freighter,
                    _inventories, _navigation, SimulationTime.Zero)
                    ?? throw new InvalidOperationException("Fixture freight was not assigned.");
                _jobs[index] = Job(jobId);
                _shipments[index] = new Shipment(index + 1, -1, null, null);
            }
        }

        public void Block(ulong units) => _destination.Add(Blockers, new Quantity(units));

        public void Clear(ulong units) => _destination.RemoveAvailable(Blockers, new Quantity(units));

        public void StartOrRetry(SimulationTime now)
        {
            TransportAdvanceCommitResult commit = _transport.Reconcile(
                _board, _ships, _inventories, _capacityIds, _navigation, Timing, now).Commit;
            foreach (TransportEventProposal proposal in commit.EventProposals)
            {
                _agenda.Schedule(proposal.Timestamp, EventPhase.PhysicalCompletion, proposal.Generation, proposal.Event);
            }
            Observe(now);
        }

        public void AdvanceTo(SimulationTime target)
        {
            while (_agenda.PopNextThrough(target) is { } scheduled)
            {
                TransportJob job = Job(scheduled.Payload.JobId);
                Freighter freighter = _ships.GetFreighter(job.ShipId)
                    ?? throw new InvalidOperationException("Scheduled freighter is missing.");
                SimulationTime now = scheduled.Key.Timestamp;
                if (_board.HandleEvent(scheduled.Payload, freighter, _inventories, _capacityIds,
                        _navigation, _agenda, Timing, now) != ScheduledEventDisposition.Applied)
                {
                    throw new InvalidOperationException("A fixture transport event was not applied.");
                }

                if (scheduled.Payload is TransportEvent.Arrive { Target: TravelTarget.Destination })
                {
                    var index = checked((int)job.ShipId.Value - 1);
                    _shipments[index] = _shipments[index] with { Arrival = checked((int)now.Milliseconds) };
                }
                Observe(now);
            }
        }

        public FreightResult Result() => new(_shipments, Units(_destination.Stored(Freight)),
            Units(_destination.Stored(Blockers)), CargoAboard(), Units(_destination.ReservedCapacity), _peakWaiting);

        private void Observe(SimulationTime now)
        {
            if (Units(_source.Stored(Freight)) + CargoAboard() + Units(_destination.Stored(Freight)) != 8)
            {
                throw new InvalidOperationException("A freight transition failed to conserve cargo.");
            }

            int waiting = 0;
            ulong reserved = 0;
            int time = checked((int)now.Milliseconds);
            for (var index = 0; index < _jobs.Length; index++)
            {
                Shipment shipment = _shipments[index];
                switch (_jobs[index].Status)
                {
                    case TransportJobStatus.WaitingForDestinationCapacity:
                        if (_cargo[index].Stored(Freight) != new Quantity(4))
                        {
                            throw new InvalidOperationException("A waiting freighter lost its cargo.");
                        }
                        waiting++;
                        break;
                    case TransportJobStatus.Unloading:
                        reserved += 4;
                        if (shipment.BeginUnload is null)
                        {
                            _shipments[index] = shipment with { BeginUnload = time };
                        }
                        break;
                    case TransportJobStatus.Completed when shipment.Completion is null:
                        _shipments[index] = shipment with { Completion = time };
                        break;
                }
            }
            if (_destination.ReservedCapacity.Units != reserved)
            {
                throw new InvalidOperationException("Destination reservations must match freighters currently unloading.");
            }

            _peakWaiting = Math.Max(_peakWaiting, waiting);
        }

        private TransportJob Job(TransportJobId id) => _board.GetJob(id)
            ?? throw new InvalidOperationException("Fixture transport job is missing.");

        private int CargoAboard() => _cargo.Sum(cargo => Units(cargo.Stored(Freight)));

        private static int Units(Quantity quantity) => checked((int)quantity.Units);
    }
}
