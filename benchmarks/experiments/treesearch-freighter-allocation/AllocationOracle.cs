internal readonly record struct AllocationSolution(long Value, int[] ShipByLoad);

internal static class AllocationOracle
{
    public static long FindBest(int shipCount, int[] depotSlots, int[] jobDepots,
        (int Ship, long Value)[][] routes)
        => FindBest(shipCount, depotSlots, jobDepots, routes, shipByLoad: null);

    public static AllocationSolution Solve(int shipCount, int[] depotSlots, int[] jobDepots,
        (int Ship, long Value)[][] routes)
    {
        var shipByLoad = new int[jobDepots.Length];
        Array.Fill(shipByLoad, -1);
        var value = FindBest(shipCount, depotSlots, jobDepots, routes, shipByLoad);
        return new(value, shipByLoad);
    }

    private static long FindBest(int shipCount, int[] depotSlots, int[] jobDepots,
        (int Ship, long Value)[][] routes, int[]? shipByLoad)
    {
        var source = 0;
        var firstShip = 1;
        var firstJob = firstShip + shipCount;
        var firstDepot = firstJob + jobDepots.Length;
        var sink = firstDepot + depotSlots.Length;
        var graph = new List<Edge>[sink + 1];
        for (var node = 0; node < graph.Length; node++)
            graph[node] = [];

        long credit = 0;
        foreach (var jobRoutes in routes)
            foreach (var route in jobRoutes)
                credit = Math.Max(credit, route.Value);

        for (var ship = 0; ship < shipCount; ship++)
            AddEdge(source, firstShip + ship, capacity: 1, cost: 0);
        for (var job = 0; job < jobDepots.Length; job++)
        {
            foreach (var route in routes[job])
                AddEdge(firstShip + route.Ship, firstJob + job, capacity: 1, cost: credit - route.Value);
            AddEdge(firstJob + job, firstDepot + jobDepots[job], capacity: 1, cost: 0);
        }
        for (var depot = 0; depot < depotSlots.Length; depot++)
            AddEdge(firstDepot + depot, sink, capacity: depotSlots[depot], cost: 0);

        var potentials = new long[graph.Length];
        var distances = new long[graph.Length];
        var previousNode = new int[graph.Length];
        var previousEdge = new int[graph.Length];
        var pending = new PriorityQueue<int, long>();
        long value = 0;
        while (true)
        {
            Array.Fill(distances, long.MaxValue);
            distances[source] = 0;
            pending.Enqueue(source, 0);
            while (pending.TryDequeue(out var node, out var priority))
            {
                if (priority != distances[node])
                    continue;
                var edges = graph[node];
                for (var edgeIndex = 0; edgeIndex < edges.Count; edgeIndex++)
                {
                    var edge = edges[edgeIndex];
                    if (edge.Capacity == 0)
                        continue;
                    var distance = checked(priority + edge.Cost + potentials[node] - potentials[edge.To]);
                    if (distance >= distances[edge.To])
                        continue;
                    distances[edge.To] = distance;
                    previousNode[edge.To] = node;
                    previousEdge[edge.To] = edgeIndex;
                    pending.Enqueue(edge.To, distance);
                }
            }

            if (distances[sink] == long.MaxValue)
                break;

            // The shift adds one credit per additional match, including through residual reroutes.
            var gain = checked(credit - (distances[sink] + potentials[sink] - potentials[source]));
            if (gain <= 0)
                break;
            value = checked(value + gain);
            for (var node = 0; node < graph.Length; node++)
                if (distances[node] != long.MaxValue)
                    potentials[node] = checked(potentials[node] + distances[node]);
            for (var node = sink; node != source; node = previousNode[node])
            {
                var edge = graph[previousNode[node]][previousEdge[node]];
                edge.Capacity--;
                graph[edge.To][edge.Reverse].Capacity++;
            }
        }

        if (shipByLoad is not null)
        {
            // Reverse capacity identifies final assignments even after residual reroutes.
            for (var job = 0; job < shipByLoad.Length; job++)
                foreach (var edge in graph[firstJob + job])
                    if (edge.To >= firstShip && edge.To < firstJob && edge.Capacity > 0)
                        shipByLoad[job] = edge.To - firstShip;
        }

        return value;

        void AddEdge(int from, int to, int capacity, long cost)
        {
            graph[from].Add(new Edge(to, graph[to].Count, capacity, cost));
            graph[to].Add(new Edge(from, graph[from].Count - 1, 0, -cost));
        }
    }

    private sealed class Edge(int to, int reverse, int capacity, long cost)
    {
        public int To { get; } = to;
        public int Reverse { get; } = reverse;
        public int Capacity { get; set; } = capacity;
        public long Cost { get; } = cost;
    }
}
