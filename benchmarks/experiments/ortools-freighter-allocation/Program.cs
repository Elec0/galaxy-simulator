using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Google.OrTools.Graph;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is ["tie-break"])
{
    RunTieBreak();
    return;
}

VerifySmallProblems();
var transcript = new StringBuilder();
foreach (var problem in AllocationProblem.CreateProblems())
{
    var input = FlowInput.Prepare(problem);
    var direct = SolveDirect(input);
    var ortools = SolveOrTools(input);
    var quality = VerifyEqualQuality(problem, direct, ortools);

    Parallel.For(0, 4, _ =>
    {
        CheckRepeat(direct, SolveDirect(input));
        CheckRepeat(ortools, SolveOrTools(input));
    });

    var reordered = Reorder(problem);
    var reorderedInput = FlowInput.Prepare(reordered);
    var reorderedDirect = SolveDirect(reorderedInput);
    var reorderedOrTools = SolveOrTools(reorderedInput);
    if (VerifyEqualQuality(reordered, reorderedDirect, reorderedOrTools) != quality)
        throw new InvalidOperationException($"Changing arc order altered the optimum for {problem.Name}.");

    var directPlan = CanonicalPlan(problem, direct);
    var ortoolsPlan = CanonicalPlan(problem, ortools);
    var reorderedDirectPlan = CanonicalPlan(reordered, reorderedDirect);
    var reorderedOrToolsPlan = CanonicalPlan(reordered, reorderedOrTools);
    var betweenSolvers = ChangedLoads(directPlan, ortoolsPlan);
    var directReordered = ChangedLoads(directPlan, reorderedDirectPlan);
    var ortoolsReordered = ChangedLoads(ortoolsPlan, reorderedOrToolsPlan);
    transcript.Append(problem.Name).Append('|').Append(quality.Service).Append('|').Append(quality.Travel)
        .Append('|').Append(PlanHash(directPlan)).Append('|').Append(PlanHash(ortoolsPlan))
        .Append('|').Append(PlanHash(reorderedDirectPlan)).Append('|')
        .Append(PlanHash(reorderedOrToolsPlan)).Append('\n');

    var timings = Measure(input, direct, ortools);
    Console.WriteLine($"{problem.Name}: {problem.Ships} ships, {problem.Loads.Length} loads, " +
        $"{input.Routes.Sum(routes => routes.Length)} shortlisted routes, " +
        $"exact service {quality.Service}, travel {quality.Travel}");
    Console.WriteLine($"  {direct.ShipByLoad.Count(ship => ship >= 0)} direct assignments, " +
        $"{ortools.ShipByLoad.Count(ship => ship >= 0)} OR-Tools assignments; " +
        $"{betweenSolvers} different load assignments");
    Console.WriteLine($"  Reversing load and route order changed {directReordered} direct and {ortoolsReordered} OR-Tools assignments");
    Console.WriteLine($"  Direct {timings.Direct:F6} ms, OR-Tools {timings.OrTools:F6} ms, " +
        $"{timings.Direct / timings.OrTools:F2}x ratio");
}
Console.WriteLine($"Digest: {Hash(transcript.ToString())}");

// Check the selected assignments independently, then time canonicalization separately and as part of a native solve.
static void RunTieBreak()
{
    var smallCases = TieBreakOracle.CreateCases().ToArray();
    foreach (var problem in smallCases)
    {
        var expected = TieBreakOracle.Solve(problem);
        var input = FlowInput.Prepare(problem);
        CheckRepeat(expected, CanonicalAllocation.Select(problem, input, SolveOrTools(input)).Solution);
        CheckRepeat(expected, CanonicalAllocation.Select(problem, input, SolveDirect(input)).Solution);
    }
    Console.WriteLine($"{smallCases.Length} exhaustive small cases matched for both optimum seeds.");

    var transcript = new StringBuilder();
    foreach (var problem in AllocationProblem.CreateProblems())
    {
        var input = FlowInput.Prepare(problem);
        var optimum = SolveOrTools(input);
        var result = CanonicalAllocation.Select(problem, input, optimum);
        var quality = VerifyEqualQuality(problem, optimum, result.Solution);
        var direct = SolveDirect(input);
        CheckRepeat(result.Solution, CanonicalAllocation.Select(problem, input, direct).Solution);

        var reordered = Reorder(problem);
        var reorderedInput = FlowInput.Prepare(reordered);
        var reorderedResult = CanonicalAllocation.Select(reordered, reorderedInput, SolveOrTools(reorderedInput)).Solution;
        var canonical = CanonicalPlan(problem, result.Solution);
        if (Replay(reordered, reorderedResult) != quality ||
            !canonical.AsSpan().SequenceEqual(CanonicalPlan(reordered, reorderedResult)))
            throw new InvalidOperationException($"Canonical tie-break changed under graph reordering in {problem.Name}.");

        if (problem.Name == "regional")
            CheckRepeat(result.Solution, VerifyByResolvingPrefixes(problem, input, optimum.Value));

        Parallel.For(0, 4, _ => CheckRepeat(result.Solution,
            CanonicalAllocation.Select(problem, input, SolveOrTools(input)).Solution));
        var timings = MeasureTieBreak(problem, input, optimum, result.Solution);
        transcript.Append(problem.Name).Append('|').Append(result.Solution.Value)
            .Append('|').Append(PlanHash(canonical)).Append('\n');
        Console.WriteLine($"{problem.Name}: {problem.Ships} ships, {problem.Loads.Length} loads, " +
            $"service {quality.Service}, travel {quality.Travel}");
        Console.WriteLine($"  {ChangedLoads(CanonicalPlan(problem, optimum), canonical)} assignments changed; " +
            $"{result.PricePasses} potential passes, {result.Searches} path searches, {result.Exchanges} exchanges");
        Console.WriteLine($"  Raw {timings.Raw:F6} ms, tie-only {timings.Tie:F6} ms, " +
            $"full {timings.Full:F6} ms, paired delta {timings.PairedDelta:F6} ms");
    }
    Console.WriteLine($"Tie-break digest: {Hash(transcript.ToString())}");
}

// Independently force each prefix and solve its remaining subproblem instead of exchanging residual flow.
static AllocationSolution VerifyByResolvingPrefixes(AllocationProblem problem, FlowInput input, long optimum)
{
    var order = Enumerable.Range(0, problem.Loads.Length).OrderBy(load => problem.Loads[load].Id).ToArray();
    var ships = new bool[input.Ships];
    var slots = (int[])input.DepotSlots.Clone();
    var remaining = optimum;
    var assignments = new int[order.Length];
    for (var offset = 0; offset < order.Length; offset++)
    {
        var load = order[offset];
        var depot = input.JobDepots[load];
        var choices = input.Routes[load].OrderBy(route => route.Ship).Append((Ship: -1, Value: 0L));
        var suffixDepots = order.Skip(offset + 1).Select(job => input.JobDepots[job]).ToArray();
        var found = false;
        foreach (var (ship, value) in choices)
        {
            if (ship >= 0)
            {
                if (ships[ship] || slots[depot] == 0)
                    continue;
                ships[ship] = true;
                slots[depot]--;
            }
            var suffixRoutes = order.Skip(offset + 1)
                .Select(job => input.Routes[job].Where(route => !ships[route.Ship]).ToArray()).ToArray();
            var suffix = new FlowInput(input.Ships, slots, suffixDepots, suffixRoutes, suffixRoutes.Sum(routes => routes.Length));
            if (value + SolveOrTools(suffix).Value == remaining)
            {
                assignments[load] = ship;
                remaining -= value;
                found = true;
                break;
            }
            if (ship >= 0)
            {
                slots[depot]++;
                ships[ship] = false;
            }
        }
        if (!found)
            throw new InvalidOperationException("A feasible optimal prefix lost all completions.");
    }
    return new(optimum, assignments);
}

// Reverse only the input representation. Load and ship IDs continue to identify the same assignments.
static AllocationProblem Reorder(AllocationProblem problem) => problem with
{
    Loads = problem.Loads.Reverse()
        .Select(load => load with { Routes = load.Routes.Reverse().ToArray() }).ToArray()
};

static AllocationSolution SolveDirect(FlowInput input)
    => AllocationOracle.Solve(input.Ships, input.DepotSlots, input.JobDepots, input.Routes);

static AllocationSolution SolveOrTools(FlowInput input)
{
    const int source = 0;
    const int firstShip = source + 1;
    var firstLoad = firstShip + input.Ships;
    var firstDepot = firstLoad + input.JobDepots.Length;
    var sink = firstDepot + input.DepotSlots.Length;
    using var solver = new MinCostFlow();
    var assignArcs = new List<(int Arc, int Load, int Ship)>(input.RouteCount);

    for (var ship = 0; ship < input.Ships; ship++)
        solver.AddArcWithCapacityAndUnitCost(source, firstShip + ship, 1, 0);
    for (var load = 0; load < input.JobDepots.Length; load++)
    {
        foreach (var route in input.Routes[load])
        {
            var arc = solver.AddArcWithCapacityAndUnitCost(firstShip + route.Ship, firstLoad + load, 1, -route.Value);
            assignArcs.Add((arc, load, route.Ship));
        }
        solver.AddArcWithCapacityAndUnitCost(firstLoad + load, firstDepot + input.JobDepots[load], 1, 0);
    }
    for (var depot = 0; depot < input.DepotSlots.Length; depot++)
        solver.AddArcWithCapacityAndUnitCost(firstDepot + depot, sink, input.DepotSlots[depot], 0);

    // Supply that takes the zero-cost bypass represents idle ships.
    solver.AddArcWithCapacityAndUnitCost(source, sink, input.Ships, 0);
    solver.SetNodeSupply(source, input.Ships);
    solver.SetNodeSupply(sink, -input.Ships);
    var status = solver.Solve();
    if (status != MinCostFlow.Status.OPTIMAL)
        throw new InvalidOperationException($"OR-Tools returned {status}.");

    var shipByLoad = new int[input.JobDepots.Length];
    Array.Fill(shipByLoad, -1);
    foreach (var (arc, load, ship) in assignArcs)
        if (solver.Flow(arc) != 0)
            shipByLoad[load] = ship;
    return new(-solver.OptimalCost(), shipByLoad);
}

static void VerifySmallProblems()
{
    for (var seed = 0; seed < 20; seed++)
    {
        var problem = AllocationProblem.Small(seed);
        var input = FlowInput.Prepare(problem);
        var direct = SolveDirect(input);
        var ortools = SolveOrTools(input);
        VerifyEqualQuality(problem, direct, ortools);
        if (direct.Value != Exhaustive(0, 0, (int[])input.DepotSlots.Clone()))
            throw new InvalidOperationException($"Exact solvers disagreed with exhaustive search for seed {seed}.");

        long Exhaustive(int depth, ulong used, int[] slots)
        {
            if (depth == input.Routes.Length)
                return 0;
            var best = Exhaustive(depth + 1, used, slots);
            var depot = input.JobDepots[depth];
            if (slots[depot] == 0)
                return best;
            slots[depot]--;
            foreach (var route in input.Routes[depth])
            {
                var ship = 1UL << route.Ship;
                if ((used & ship) == 0)
                    best = Math.Max(best, route.Value + Exhaustive(depth + 1, used | ship, slots));
            }
            slots[depot]++;
            return best;
        }
    }
}

static (long Service, long Travel) VerifyEqualQuality(AllocationProblem problem,
    AllocationSolution direct, AllocationSolution ortools)
{
    var expected = Replay(problem, direct);
    var actual = Replay(problem, ortools);
    if (expected != actual || direct.Value != ortools.Value)
        throw new InvalidOperationException($"Exact objectives differed in {problem.Name}: {expected} vs {actual}.");
    return expected;
}

static (long Service, long Travel) Replay(AllocationProblem problem, AllocationSolution solution)
{
    if (solution.ShipByLoad.Length != problem.Loads.Length)
        throw new InvalidOperationException("Assignment count does not match the load list.");
    var used = new bool[problem.Ships];
    var slots = new int[problem.LoadingSlots.Length];
    long service = 0;
    long travel = 0;
    for (var i = 0; i < solution.ShipByLoad.Length; i++)
    {
        var ship = solution.ShipByLoad[i];
        if (ship == -1)
            continue;
        var load = problem.Loads[i];
        if (ship < 0 || ship >= used.Length || used[ship] || ++slots[load.Depot] > problem.LoadingSlots[load.Depot])
            throw new InvalidOperationException($"Capacity or ship constraint failed for load {load.Id}.");
        var route = load.Routes.Single(route => route.Ship == ship);
        used[ship] = true;
        service += load.Service;
        travel += route.Travel;
    }
    if (service * AllocationProblem.ServiceScale - travel != solution.Value)
        throw new InvalidOperationException("Decoded plan does not match the solver objective.");
    return (service, travel);
}

static void CheckRepeat(AllocationSolution expected, AllocationSolution actual)
{
    if (expected.Value != actual.Value || !expected.ShipByLoad.AsSpan().SequenceEqual(actual.ShipByLoad))
        throw new InvalidOperationException("Plan changed with the same ordered input.");
}

static int ChangedLoads(int[] first, int[] second) => first.Zip(second).Count(pair => pair.First != pair.Second);

static int[] CanonicalPlan(AllocationProblem problem, AllocationSolution solution)
    => Enumerable.Range(0, problem.Loads.Length).OrderBy(load => problem.Loads[load].Id)
        .Select(load => solution.ShipByLoad[load]).ToArray();

static string PlanHash(int[] plan) => Hash(string.Join(',', plan));
static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

static (double Direct, double OrTools) Measure(FlowInput input, AllocationSolution direct, AllocationSolution ortools)
{
    const int sampleCount = 11;
    for (var i = 0; i < 2; i++)
    {
        CheckRepeat(direct, SolveDirect(input));
        CheckRepeat(ortools, SolveOrTools(input));
    }
    var directSamples = new double[sampleCount];
    var ortoolsSamples = new double[sampleCount];
    Func<AllocationSolution> solveDirect = () => SolveDirect(input);
    Func<AllocationSolution> solveOrTools = () => SolveOrTools(input);
    for (var i = 0; i < sampleCount; i++)
    {
        if (i % 2 == 0)
        {
            directSamples[i] = Sample(solveDirect, direct);
            ortoolsSamples[i] = Sample(solveOrTools, ortools);
        }
        else
        {
            ortoolsSamples[i] = Sample(solveOrTools, ortools);
            directSamples[i] = Sample(solveDirect, direct);
        }
    }
    Array.Sort(directSamples);
    Array.Sort(ortoolsSamples);
    return (directSamples[sampleCount / 2], ortoolsSamples[sampleCount / 2]);
}

// Keep the original solve and the full canonical solve interleaved to reduce drift from timing order.
static (double Raw, double Tie, double Full, double PairedDelta) MeasureTieBreak(AllocationProblem problem, FlowInput input,
    AllocationSolution optimum, AllocationSolution expected)
{
    const int sampleCount = 21;
    Func<AllocationSolution> raw = () => SolveOrTools(input);
    Func<AllocationSolution> tie = () => CanonicalAllocation.Select(problem, input, optimum).Solution;
    Func<AllocationSolution> full = () => CanonicalAllocation.Select(problem, input, SolveOrTools(input)).Solution;
    var rawSamples = new double[sampleCount];
    var tieSamples = new double[sampleCount];
    var fullSamples = new double[sampleCount];
    var deltas = new double[sampleCount];
    for (var warmup = 0; warmup < 3; warmup++)
    {
        CheckRepeat(optimum, raw());
        CheckRepeat(expected, tie());
        CheckRepeat(expected, full());
    }
    for (var sample = 0; sample < sampleCount; sample++)
    {
        if (sample % 2 == 0)
        {
            rawSamples[sample] = Sample(raw, optimum);
            fullSamples[sample] = Sample(full, expected);
        }
        else
        {
            fullSamples[sample] = Sample(full, expected);
            rawSamples[sample] = Sample(raw, optimum);
        }
        tieSamples[sample] = Sample(tie, expected);
        deltas[sample] = fullSamples[sample] - rawSamples[sample];
    }
    Array.Sort(rawSamples);
    Array.Sort(tieSamples);
    Array.Sort(fullSamples);
    Array.Sort(deltas);
    return (rawSamples[sampleCount / 2], tieSamples[sampleCount / 2], fullSamples[sampleCount / 2],
        deltas[sampleCount / 2]);
}

// Replay equality outside the measured section so failures cannot silently become timing samples.
static double Sample(Func<AllocationSolution> solve, AllocationSolution expected)
{
    var start = Stopwatch.GetTimestamp();
    var result = solve();
    var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    CheckRepeat(expected, result);
    return elapsed;
}

internal sealed record FlowInput(int Ships, int[] DepotSlots, int[] JobDepots, (int Ship, long Value)[][] Routes,
    int RouteCount)
{
    public static FlowInput Prepare(AllocationProblem problem)
    {
        var routes = problem.Loads.Select(load => load.Routes.Select(route => (route.Ship, load.Value(route))).ToArray())
            .ToArray();
        return new(problem.Ships, problem.LoadingSlots, problem.Loads.Select(load => load.Depot).ToArray(), routes,
            routes.Sum(loadRoutes => loadRoutes.Length));
    }
}
