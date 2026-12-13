using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FluidHTN;
using FluidHTN.Compounds;
using FluidHTN.Contexts;
using FluidHTN.Debug;
using FluidHTN.Factory;
using static BenchmarkTiming;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is ["production"])
{
    ProductionBenchmark.Run();
    return;
}
if (args is ["production-regression"])
{
    ProductionBenchmark.Run(measure: false);
    return;
}
if (args is ["contention-scale"])
{
    ContentionScaleBenchmark.Run();
    return;
}
if (args is ["hierarchy-scale"])
{
    HierarchyScaleBenchmark.Run();
    return;
}
const int repetitions = 64;
var transcript = new StringBuilder();
foreach (var fixture in CreateFixtures())
{
    var candidates = EnumerateCandidates(fixture.Ships.Length).ToImmutableArray();
    var supplied = candidates.Take(fixture.Budget).ToImmutableArray();
    var best = Search(fixture, candidates, firstFit: false);
    var prefixBest = Search(fixture, supplied, firstFit: false);
    var first = Search(fixture, supplied, firstFit: true);
    var domain = BuildDomain(fixture, supplied);
    var actual = Decompose(domain);

    if (best.Candidate?.Id != fixture.ExpectedBest || first.Candidate?.Id != fixture.ExpectedFirst)
        throw new InvalidOperationException(
            $"{fixture.Name}: expected {fixture.ExpectedBest}/{fixture.ExpectedFirst}; " +
            $"found {best.Candidate?.Id}/{first.Candidate?.Id}.");
    CheckPlan(actual, first);

    var laneResults = new Result[4];
    Parallel.For(0, laneResults.Length, lane =>
    {
        var laneDomain = BuildDomain(fixture, supplied);
        for (var i = 0; i < repetitions; i++)
        {
            CheckPlan(Decompose(laneDomain), first);
            if (Search(fixture, candidates, firstFit: false) != best)
                throw new InvalidOperationException($"Reference result changed in {fixture.Name}.");
        }
        laneResults[lane] = Decompose(laneDomain);
    });
    for (var i = 0; i < repetitions; i++)
    {
        CheckPlan(Decompose(domain), first);
        if (Search(fixture, candidates, firstFit: false) != best)
            throw new InvalidOperationException($"Reference result changed in {fixture.Name}.");
    }

    var receipt = $"{fixture.Name}|{candidates.Length}|{supplied.Length}|" +
        $"{Describe(best)}|{Describe(prefixBest)}|{Describe(first)}|{Describe(actual)}|" +
        string.Join("|", laneResults.Select(Describe));
    transcript.Append(receipt).Append('\n');
    Console.WriteLine($"{fixture.Name}: {candidates.Length} candidates, {supplied.Length} exposed");
    Console.WriteLine($"  full optimum {Describe(best)}; prefix optimum {Describe(prefixBest)}");
    Console.WriteLine($"  first fit {Describe(first)}; HTN {Describe(actual)}");
    Measure("Candidates", () => EnumerateCandidates(fixture.Ships.Length).ToImmutableArray(), batchSize: 20);
    Measure("HTN setup", () => BuildDomain(fixture, supplied), batchSize: 20);
    Measure("Reference", () => Search(fixture, candidates, firstFit: false));
    Measure("First fit", () => Search(fixture, supplied, firstFit: true));
    Measure("Fluid HTN", () => Decompose(domain));
}
Console.WriteLine($"Digest: {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(transcript.ToString())))}");

static Fixture[] CreateFixtures()
{
    var two = ImmutableArray.Create(new Freighter(10, 3, 0), new Freighter(6, 6, 0));
    var late = Enumerable.Repeat(new Freighter(3, 4, 0), 32).ToArray();
    late[30] = new Freighter(6, 2, 0);
    late[31] = new Freighter(6, 2, 0);
    return
    [
        new("direct-best", two, 12, 8, null, null, ExpectedBest: "D1", ExpectedFirst: "D1"),
        new("split-required", [new(6, 2, 0), new(6, 4, 0)], 12, 8, null, null, "S1", "S1"),
        new("split-cheaper", two, 18, 8, null, null, "S1", "D1"),
        new("parallel-cheaper", [new(10, 4, 0), new(4, 1, 0)], 13, 8, null, null, "P2-1", "D1"),
        new("equal-cost-tie", [new(10, 2, 0), new(10, 2, 0)], 10, 8, null, null, "D1", "D1"),
        new("deadline-blocks-split", [new(6, 2, 3)], 12, 2, 9, null, null, null),
        new("large-late-capped", [.. late], 12, 128, 9, null, "P31-32", null),
        new("large-late-full", [.. late], 12, 1056, 9, null, "P31-32", "P31-32"),
        new("large-infeasible", [.. Enumerable.Repeat(new Freighter(5, 4, 0), 32)],
            12, 1056, null, null, null, null)
    ];
}

static IEnumerable<Candidate> EnumerateCandidates(int ships)
{
    for (var i = 0; i < ships; i++)
        yield return new($"D{i + 1}", i, i, Method.Direct);
    for (var i = 0; i < ships; i++)
        yield return new($"S{i + 1}", i, i, Method.Sequential);
    for (var patrol = 0; patrol < ships; patrol++)
        for (var industry = 0; industry < ships; industry++)
            if (patrol != industry)
                yield return new($"P{patrol + 1}-{industry + 1}", patrol, industry, Method.Parallel);
}

static int? Cost(Fixture fixture, Candidate candidate)
{
    const int patrolLoad = 4, industryLoad = 6;
    const int patrolOutbound = 5, patrolRoundTrip = 8, industryOutbound = 7;
    var patrol = fixture.Ships[candidate.Patrol];
    var industry = fixture.Ships[candidate.Industry];
    var patrolTime = patrol.Ready + patrolOutbound;
    var industryTime = industry.Ready + industryOutbound;
    var minimumPatrolCapacity = patrolLoad;
    var cost = patrolRoundTrip * patrol.Rate + industryOutbound * industry.Rate;

    switch (candidate.Method)
    {
        case Method.Direct:
            minimumPatrolCapacity += industryLoad;
            industryTime = patrol.Ready + fixture.DirectDuration;
            cost = fixture.DirectDuration * patrol.Rate;
            break;
        case Method.Sequential:
            industryTime += patrolRoundTrip;
            break;
    }

    return patrol.Capacity >= minimumPatrolCapacity && industry.Capacity >= industryLoad
           && patrolTime <= (fixture.PatrolDeadline ?? 10)
           && industryTime <= (fixture.IndustryDeadline ?? 18)
        ? cost
        : null;
}

static Result Search(Fixture fixture, ImmutableArray<Candidate> candidates, bool firstFit)
{
    var result = new Result(null, null, 0, null);
    foreach (var candidate in candidates)
    {
        result = result with { Checks = result.Checks + 1 };
        if (Cost(fixture, candidate) is not { } cost)
            continue;
        if (result.Cost is null || cost < result.Cost)
            result = result with { Candidate = candidate, Cost = cost };
        if (firstFit)
            break;
    }
    return result;
}

static Domain<RevisionContext> BuildDomain(Fixture fixture, ImmutableArray<Candidate> supplied)
{
    var builder = new DomainBuilder<RevisionContext>("Logistics revision").Select("Alternatives");
    foreach (var candidate in supplied)
    {
        builder.Sequence(candidate.Id).Condition("Feasible", context =>
        {
            context.Checks++;
            var cost = Cost(fixture, candidate);
            if (cost is null)
                return false;
            context.Chosen = candidate;
            context.Cost = cost;
            return true;
        });
        foreach (var step in candidate.Steps)
            builder.Action(step).End();
        builder.End();
    }
    return builder.End().Build();
}

static Result Decompose(Domain<RevisionContext> domain)
{
    var context = new RevisionContext();
    context.Init();
    var status = domain.FindPlan(context, out var steps);
    return status == DecompositionStatus.Succeeded
        ? new(context.Chosen, context.Cost, context.Checks, steps)
        : new(null, null, context.Checks, null);
}

static void CheckPlan(Result actual, Result expected)
{
    if (actual.Candidate != expected.Candidate || actual.Cost != expected.Cost || actual.Checks != expected.Checks ||
        (actual.Steps is null) != (expected.Candidate is null) ||
        (actual.Steps is not null && !actual.Steps.Select(step => step.Name).SequenceEqual(expected.Candidate!.Steps)))
        throw new InvalidOperationException($"Expected {Describe(expected)}; found {Describe(actual)}.");
}

static string Describe(Result result)
{
    var steps = result.Steps?.Select(step => step.Name) ?? result.Candidate?.Steps;
    return steps is null
        ? $"none/{result.Checks} checks"
        : $"{string.Join("+", steps)}/{result.Cost} cost/{result.Checks} checks";
}

static class BenchmarkTiming
{
    public static void Measure<T>(string label, Func<T> run, int batchSize = 500)
    {
        for (var i = 0; i < batchSize; i++)
            run();
        var samples = new double[7];
        long bytes = 0;
        for (var sample = 0; sample < samples.Length; sample++)
        {
            var initialBytes = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < batchSize; i++)
                run();
            samples[sample] = Stopwatch.GetElapsedTime(start).TotalMilliseconds * 1000 / batchSize;
            bytes += GC.GetAllocatedBytesForCurrentThread() - initialBytes;
        }
        Array.Sort(samples);
        Console.WriteLine($"  {label,-15} {samples[3],9:F3} us/op, {bytes / (batchSize * samples.Length),7} B/op");
    }
}

enum Method { Direct, Sequential, Parallel }
readonly record struct Freighter(int Capacity, int Rate, int Ready);
sealed record Fixture(string Name, ImmutableArray<Freighter> Ships, int DirectDuration, int Budget,
    int? IndustryDeadline, int? PatrolDeadline, string ExpectedBest, string ExpectedFirst);
sealed record Candidate(string Id, int Patrol, int Industry, Method Method)
{
    public string[] Steps { get; } = Method == Method.Direct
        ? [$"{Id}:both"]
        : [$"{Id}:patrol", $"{Id}:industry"];
}
readonly record struct Result(Candidate Candidate, int? Cost, int Checks, Queue<ITask> Steps);

sealed class RevisionContext : BaseContext
{
    public int Checks { get; set; }
    public Candidate Chosen { get; set; }
    public int? Cost { get; set; }
    public override byte[] WorldState { get; } = new byte[1];
    public override IFactory Factory { get; protected set; } = new DefaultFactory();
    public override IPlannerState PlannerState { get; protected set; } = new DefaultPlannerState();
    public override List<string> MTRDebug { get; set; }
    public override List<string> LastMTRDebug { get; set; }
    public override bool DebugMTR => false;
    public override Queue<IBaseDecompositionLogEntry> DecompositionLog { get; set; }
    public override bool LogDecomposition => false;
}
