internal static class CanonicalAllocation
{
    /// <summary>
    /// Selects the accepted load-ID and ship-ID ordering from a feasible optimum.
    /// Uses private residual state, preserves both objective totals, and rejects a non-optimal seed.
    /// </summary>
    public static TieBreakResult Select(AllocationProblem problem, FlowInput input, AllocationSolution optimum)
    {
        var residual = new ResidualNetwork(input, optimum);
        var passes = residual.PrepareZeroCostGraph();
        var orderedLoads = Enumerable.Range(0, problem.Loads.Length).OrderBy(index => problem.Loads[index].Id);
        var ships = new int[problem.Loads.Length];
        foreach (var load in orderedLoads)
            ships[load] = residual.FixLoad(load);
        return new(new(optimum.Value, ships), passes, residual.Searches, residual.Exchanges);
    }

    private sealed class ResidualNetwork
    {
        private const int Source = 0;
        private const int FirstShip = 1;
        private readonly int _firstLoad;
        private readonly Arc[] _arcs;
        private readonly int[][] _routes;
        private readonly List<int>[] _zeroOutgoing;
        private readonly bool[] _zeroCost;
        private readonly bool[] _fixedVertices;
        private readonly int[] _visited;
        private readonly int[] _parentArc;
        private readonly int[] _queue;
        private int _arcCount;
        private int _searchStamp;
        public int Searches => _searchStamp;
        public int Exchanges { get; private set; }

        // Reconstruct the full flow, including unused ships, so ties can change how many trips are assigned.
        public ResidualNetwork(FlowInput input, AllocationSolution optimum)
        {
            _firstLoad = FirstShip + input.Ships;
            var firstDepot = _firstLoad + input.JobDepots.Length;
            var sink = firstDepot + input.DepotSlots.Length;
            var vertexCount = sink + 1;
            _arcs = new Arc[2 * (input.Ships + input.JobDepots.Length + input.DepotSlots.Length + input.RouteCount + 1)];
            _routes = new int[input.JobDepots.Length][];
            _zeroOutgoing = new List<int>[vertexCount];
            for (var node = 0; node < vertexCount; node++)
                _zeroOutgoing[node] = [];
            _zeroCost = new bool[_arcs.Length];
            _fixedVertices = new bool[vertexCount];
            _visited = new int[vertexCount];
            _parentArc = new int[vertexCount];
            _queue = new int[vertexCount];

            var ships = new bool[input.Ships];
            var depotLoads = new int[input.DepotSlots.Length];
            var assigned = 0;
            foreach (var ship in optimum.ShipByLoad)
            {
                if (ship < 0)
                    continue;
                if (ships[ship])
                    throw new InvalidOperationException("An optimal seed must use each ship at most once.");
                ships[ship] = true;
                assigned++;
            }
            for (var ship = 0; ship < input.Ships; ship++)
                AddArc(Source, FirstShip + ship, 1, 0, ships[ship] ? 1 : 0);
            for (var load = 0; load < input.JobDepots.Length; load++)
            {
                var ship = optimum.ShipByLoad[load];
                var depot = input.JobDepots[load];
                var routeArcs = new int[input.Routes[load].Length];
                var i = 0;
                foreach (var route in input.Routes[load])
                    routeArcs[i++] = AddArc(FirstShip + route.Ship, _firstLoad + load, 1, -route.Value,
                        route.Ship == ship ? 1 : 0);
                Array.Sort(routeArcs, (left, right) => _arcs[left].From.CompareTo(_arcs[right].From));
                _routes[load] = routeArcs;
                var loaded = ship >= 0 ? 1 : 0;
                depotLoads[depot] += loaded;
                AddArc(_firstLoad + load, firstDepot + depot, 1, 0, loaded);
            }
            for (var depot = 0; depot < input.DepotSlots.Length; depot++)
                AddArc(firstDepot + depot, sink, input.DepotSlots[depot], 0, depotLoads[depot]);
            AddArc(Source, sink, input.Ships, 0, input.Ships - assigned);
        }

        private int AddArc(int from, int to, int capacity, long cost, int flow)
        {
            if (flow < 0 || flow > capacity)
                throw new InvalidOperationException("An optimal seed must fit the flow capacities.");
            var forward = _arcCount;
            _arcs[_arcCount++] = new(from, to, capacity - flow, cost);
            _arcs[_arcCount++] = new(to, from, flow, -cost);
            return forward;
        }

        /// <summary>
        /// Gets integral potentials from the current optimum and indexes arcs that can participate in equal-cost exchanges.
        /// </summary>
        public int PrepareZeroCostGraph()
        {
            var (prices, passes) = FindPrices();
            for (var i = 0; i < _arcs.Length; i++)
            {
                ref var arc = ref _arcs[i];
                if (arc.Cost + prices[arc.From] - prices[arc.To] != 0)
                    continue;
                // Include both directions of each tight arc. An exchange can make the reverse direction available.
                _zeroCost[i] = true;
                _zeroOutgoing[arc.From].Add(i);
            }
            return passes;
        }

        // Start with an implicit zero-cost source at every vertex, including currently disconnected components.
        private (long[] Prices, int Passes) FindPrices()
        {
            var prices = new long[_queue.Length];
            for (var pass = 1; pass <= prices.Length; pass++)
            {
                var changed = false;
                foreach (ref readonly var arc in _arcs.AsSpan())
                {
                    if (arc.Capacity == 0)
                        continue;
                    var distance = prices[arc.From] + arc.Cost;
                    if (distance >= prices[arc.To])
                        continue;
                    prices[arc.To] = distance;
                    changed = true;
                }
                if (!changed)
                    return (prices, pass);
            }
            throw new InvalidOperationException("An optimal seed cannot have a negative-cost residual cycle.");
        }

        /// <summary>Fixes the smallest feasible ship ID for this load among optima preserving previously fixed loads.</summary>
        public int FixLoad(int load)
        {
            var vertex = _firstLoad + load;
            var searched = false;
            var ship = -1;
            foreach (var candidate in _routes[load])
            {
                ref var arc = ref _arcs[candidate];
                if (arc.Capacity == 0)
                {
                    // The existing assignment is already feasible. All remaining candidates have higher IDs.
                    ship = arc.From - FirstShip;
                    break;
                }
                if (!_zeroCost[candidate] || _fixedVertices[arc.From])
                    continue;
                if (!searched)
                {
                    FindReturnPaths(vertex, arc.From);
                    searched = true;
                }
                if (_visited[arc.From] != _searchStamp)
                    continue;

                // A return path closes a zero-cost cycle. Its unit of flow changes this assignment without losing quality.
                for (var step = arc.From; step != vertex;)
                {
                    var pathArc = _parentArc[step];
                    PushFlow(pathArc);
                    step = _arcs[pathArc].From;
                }
                PushFlow(candidate);
                Exchanges++;
                ship = arc.From - FirstShip;
                break;
            }
            _fixedVertices[vertex] = true;
            // A ship fixed to an earlier load has no spare unit of flow for this or any later load.
            if (ship >= 0)
                _fixedVertices[FirstShip + ship] = true;
            return ship;
        }

        // Stop at the best candidate if reachable. Otherwise one complete search covers all the remaining candidates.
        private void FindReturnPaths(int start, int bestShip)
        {
            _searchStamp++;
            var head = 0;
            var tail = 0;
            _visited[start] = _searchStamp;
            _queue[tail++] = start;
            while (head < tail)
            {
                var from = _queue[head++];
                foreach (var edge in _zeroOutgoing[from])
                {
                    ref var arc = ref _arcs[edge];
                    if (arc.Capacity == 0 || _fixedVertices[arc.To] || _visited[arc.To] == _searchStamp)
                        continue;
                    _visited[arc.To] = _searchStamp;
                    _parentArc[arc.To] = edge;
                    if (arc.To == bestShip)
                        return;
                    _queue[tail++] = arc.To;
                }
            }
        }

        private void PushFlow(int arc)
        {
            _arcs[arc].Capacity--;
            _arcs[arc ^ 1].Capacity++;
        }

        private record struct Arc(int From, int To, int Capacity, long Cost);
    }
}

internal readonly record struct TieBreakResult(AllocationSolution Solution, int PricePasses, int Searches, int Exchanges);
