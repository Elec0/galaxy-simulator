internal static class TieBreakOracle
{
    /// <summary>Exhaustively chooses the highest score and then applies the stable-ID rule to complete plans.</summary>
    public static AllocationSolution Solve(AllocationProblem problem)
    {
        var loads = problem.Loads;
        var stableOrder = Enumerable.Range(0, loads.Length).OrderBy(index => loads[index].Id).ToArray();
        var remainingSlots = (int[])problem.LoadingSlots.Clone();
        var taken = new bool[problem.Ships];
        var current = new int[loads.Length];
        var best = new int[loads.Length];
        Array.Fill(best, -1);
        var bestValue = long.MinValue;
        Enumerate(0, 0);
        return new(bestValue, best);

        // Try all feasible assignments and skips, restoring capacity before visiting siblings.
        void Enumerate(int index, long value)
        {
            if (index == loads.Length)
            {
                if (value > bestValue || value == bestValue && EarlierThanBest())
                {
                    bestValue = value;
                    current.CopyTo(best, 0);
                }
                return;
            }

            // Enumerate in input order, with an independent stable-ID comparison at leaves.
            current[index] = -1;
            Enumerate(index + 1, value);
            var load = loads[index];
            if (remainingSlots[load.Depot] == 0)
                return;

            remainingSlots[load.Depot]--;
            foreach (var route in load.Routes)
            {
                if (taken[route.Ship])
                    continue;
                taken[route.Ship] = true;
                current[index] = route.Ship;
                Enumerate(index + 1, checked(value + load.Value(route)));
                taken[route.Ship] = false;
            }
            remainingSlots[load.Depot]++;
        }

        // Compare complete choices independently of the order of enumeration.
        bool EarlierThanBest()
        {
            foreach (var index in stableOrder)
            {
                var candidate = current[index] < 0 ? int.MaxValue : current[index];
                var previous = best[index] < 0 ? int.MaxValue : best[index];
                if (candidate != previous)
                    return candidate < previous;
            }
            return false;
        }
    }

    /// <summary>Provides bounded exhaustive fixtures with both equal-cost alternatives and hard capacity conflicts.</summary>
    public static IEnumerable<AllocationProblem> CreateCases()
    {
        yield return new("tie-ship-swap", 2, [2],
        [
            new(1, 0, 10, [new(1, 3), new(0, 3)]),
            new(0, 0, 10, [new(1, 3), new(0, 3)])
        ]);
        yield return new("tie-three-ship-cycle", 3, [3],
        [
            new(2, 0, 10, [new(0, 3), new(2, 3)]),
            new(0, 0, 10, [new(1, 3), new(0, 3)]),
            new(1, 0, 10, [new(2, 3), new(1, 3)])
        ]);
        yield return new("tie-scarce-ship", 2, [2],
        [
            new(1, 0, 10, [new(0, 3)]),
            new(0, 0, 10, [new(1, 3), new(0, 3)])
        ]);
        yield return new("tie-different-assignment-counts", 2, [1, 1],
        [
            new(2, 0, 1, [new(1, 1)]),
            new(1, 1, 1, [new(0, 1)]),
            new(0, 0, 2, [new(0, 2)])
        ]);
        // Ordering the lighter loads first forces an exchange through the idle-ship bypass.
        yield return new("tie-prefers-two-assignments", 2, [1, 1],
        [
            new(50, 0, 1, [new(1, 1)]),
            new(10, 1, 1, [new(0, 1)]),
            new(90, 0, 2, [new(0, 2)])
        ]);
        yield return new("tie-depot-full", 2, [1, 0],
        [
            new(2, 1, 20, [new(0, 1)]),
            new(1, 0, 10, [new(0, 1)]),
            new(0, 0, 10, [new(1, 1)])
        ]);
        yield return new("tie-no-feasible-route", 2, [0, 1],
        [
            new(1, 1, 10, []),
            new(0, 0, 10, [new(0, 1)])
        ]);

        for (var seed = 0; seed < 384; seed++)
            yield return CreateRandomCase(seed);
    }

    // Vary constraint pressure independently from equal route costs and shuffle the representation.
    private static AllocationProblem CreateRandomCase(int seed)
    {
        var random = new Random(seed);
        var shipCount = random.Next(1, 7);
        var loadCount = random.Next(1, 8);
        var depotCount = random.Next(1, 4);
        var slots = new int[depotCount];
        for (var depot = 0; depot < depotCount; depot++)
            slots[depot] = random.Next(0, 4);

        var denseTies = (seed & 1) == 0;
        var loads = new AllocationProblem.Load[loadCount];
        for (var id = 0; id < loadCount; id++)
        {
            var routes = new List<AllocationProblem.Route>();
            for (var ship = 0; ship < shipCount; ship++)
                if (random.Next(100) < (denseTies ? 85 : 45))
                    routes.Add(new(ship, denseTies ? 2 : random.Next(1, 5)));
            var shuffledRoutes = routes.ToArray();
            random.Shuffle(shuffledRoutes);
            loads[id] = new(id, random.Next(depotCount), random.Next(1, denseTies ? 3 : 5), shuffledRoutes);
        }
        random.Shuffle(loads);
        return new($"tie-small-{seed}", shipCount, slots, loads);
    }
}
