using Load = AllocationProblem.Load;

internal sealed record AllocationProblem(string Name, int Ships, int[] LoadingSlots, Load[] Loads)
{
    // The largest total trip time on any fixture is below this factor.
    public const long ServiceScale = 1_000_000;

    public static AllocationProblem[] CreateProblems() =>
    [
        new("compatibility-trap", 2, [2],
        [
            new(0, 0, 24, [new(0, 6), new(1, 7)]),
            new(1, 0, 21, [new(0, 5)])
        ]),
        Generate(new("regional", 96, 128, 24, 36, 8, 3, 9, 35, 8107)),
        Generate(new("depot-bottleneck", 384, 512, 48, 72, 8, 2, 5, 26, 27109)),
        Generate(new("wide-wave", 1024, 1360, 96, 128, 10, 4, 11, 31, 46919))
    ];

    public static AllocationProblem Small(int seed) =>
        Generate(new($"small-{seed}", 6, 7, 3, 4, 6, 1, 3, 30, seed));

    private static AllocationProblem Generate(Shape shape)
    {
        var random = new Random(shape.Seed);
        var ships = new Freighter[shape.Ships];
        for (var i = 0; i < ships.Length; i++)
            ships[i] = new(random.Next(shape.Zones), random.Next(8, 55), random.Next(4), random.Next(0, 6));

        var depotZones = new int[shape.Depots];
        var loadingSlots = new int[shape.Depots];
        for (var i = 0; i < depotZones.Length; i++)
        {
            depotZones[i] = random.Next(shape.Zones);
            loadingSlots[i] = random.Next(shape.MinSlots, shape.MaxSlots + 1);
        }

        var loads = new Load[shape.Loads];
        for (var id = 0; id < loads.Length; id++)
        {
            var depot = random.Next(shape.Depots);
            var source = depotZones[depot];
            var destination = (source + random.Next(3, 15)) % shape.Zones;
            var units = random.Next(8, 47);
            var cargo = random.Next(3);
            var urgency = random.Next(1, 5);
            var deadline = shape.Deadline + random.Next(-9, 10);
            var candidates = new List<Route>();
            for (var ship = 0; ship < ships.Length; ship++)
            {
                var freighter = ships[ship];
                if (freighter.Capacity < units || (freighter.Cargo != cargo && freighter.Cargo != 3))
                    continue;
                var pickup = Distance(freighter.Zone, source, shape.Zones);
                if (pickup > 14)
                    continue;
                var travel = pickup + Distance(source, destination, shape.Zones);
                if (freighter.Ready + travel + 3 <= deadline)
                    candidates.Add(new(ship, travel));
            }
            var options = candidates.OrderBy(route => route.Travel).ThenBy(route => route.Ship)
                .Take(shape.RouteLimit).ToArray();
            loads[id] = new(id, depot, urgency * units, options);
        }
        var ordered = loads.OrderByDescending(load => load.Service)
            .ThenBy(load => load.Routes.Length).ThenBy(load => load.Id).ToArray();
        return new(shape.Name, shape.Ships, loadingSlots, ordered);
    }

    private static int Distance(int a, int b, int count)
    {
        var distance = Math.Abs(a - b);
        return Math.Min(distance, count - distance);
    }

    internal sealed record Load(int Id, int Depot, int Service, Route[] Routes)
    {
        public long Value(Route route) => Service * ServiceScale - route.Travel;
    }

    internal readonly record struct Route(int Ship, int Travel);
    private readonly record struct Freighter(int Zone, int Capacity, int Cargo, int Ready);
    private sealed record Shape(string Name, int Ships, int Loads, int Depots, int Zones, int RouteLimit,
        int MinSlots, int MaxSlots, int Deadline, int Seed);
}
