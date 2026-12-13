using SimSharp;

internal static class SimSharpFreight
{
    private const int PerShip = 4;
    private const int StorageCapacity = 8;

    /// <summary>Runs the isolated freight model and reports the storage queue's time-weighted area.</summary>
    public static (FreightResult Freight, double QueueArea) Run(FreightScenario scenario, bool reverseStarts = false)
    {
        var simulation = new Simulation(randomSeed: 42, defaultStep: TimeSpan.FromMilliseconds(1));
        var queue = new TimeSeriesMonitor(simulation, initial: 0);
        var storage = new Container(simulation, StorageCapacity) { PutQueueLength = queue };
        var ships = new[] { new Shipment(1, 0, null, null), new Shipment(2, 0, null, null) };
        var delivered = 0;
        var blockers = 0;
        var cargo = 0;
        var reserved = 0;

        simulation.Process(ChangesToStorage());
        foreach (var ship in reverseStarts ? new[] { 2, 1 } : new[] { 1, 2 })
            simulation.Process(SailAndUnload(ship));
        simulation.Run(TimeSpan.FromMilliseconds(scenario.Through));

        if (checked((int)storage.Level) != delivered + blockers + reserved || delivered + cargo != StorageCapacity)
            throw new InvalidOperationException("The offline model lost cargo or miscounted destination capacity.");
        return (new(ships, delivered, blockers, cargo, reserved, (int)queue.Max), queue.Area);

        // A Put claims space immediately. Record delivery only after unloading finishes.
        IEnumerable<Event> SailAndUnload(int ship)
        {
            yield return simulation.Timeout(TimeSpan.FromMilliseconds(10));
            cargo += PerShip;
            yield return simulation.Timeout(TimeSpan.FromMilliseconds(20));
            var index = ship - 1;
            ships[index] = ships[index] with { Arrival = Now() };
            yield return storage.Put(PerShip);
            reserved += PerShip;
            ships[index] = ships[index] with { BeginUnload = Now() };
            yield return simulation.Timeout(TimeSpan.FromMilliseconds(10));
            reserved -= PerShip;
            cargo -= PerShip;
            delivered += PerShip;
            ships[index] = ships[index] with { Completion = Now() };
        }

        // The container represents shared space. The fixture separately tracks the units that can be removed.
        IEnumerable<Event> ChangesToStorage()
        {
            if (scenario.BlockAt is not { } blockAt)
                yield break;
            yield return simulation.Timeout(TimeSpan.FromMilliseconds(blockAt));
            yield return storage.Put(StorageCapacity);
            blockers = StorageCapacity;
            foreach (var clearAt in new[] { scenario.FirstClearAt, scenario.SecondClearAt })
            {
                if (clearAt is not { } timestamp)
                    continue;
                yield return simulation.Timeout(TimeSpan.FromMilliseconds(timestamp - Now()));
                yield return storage.Get(PerShip);
                blockers -= PerShip;
            }
        }

        int Now() => checked((int)Math.Round(simulation.NowD));
    }
}
