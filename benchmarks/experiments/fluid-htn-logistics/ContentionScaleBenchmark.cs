using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using FluidHTN;
using FluidHTN.Compounds;
using FluidHTN.Contexts;
using FluidHTN.Debug;
using FluidHTN.Factory;

static class ContentionScaleBenchmark
{
    private const int FacilityCount = 3;
    private const int ModuleSize = 8;
    private enum Method { LocalCSharp, LocalHtn, RankedCSharp, GuardedCSharp, GuardedHtn }

    public static void Run()
    {
        Spec[] specs =
        [
            new("reference", 16, 8, 34, 18, 24, 4),
            new("stress-loose-calendar", 64, 24, 190, 25, 63, 4),
            new("stress-mixed-calendar", 64, 24, 144, 25, 63, 4),
            new("stress", 64, 24, 83, 25, 63, 4),
            new("stress-wide-state", 64, 24, 83, 25, 63, 64),
            new("stress-tight-calendar", 64, 24, 73, 32, 72, 4),
            new("burst", 256, 32, 114, 27, 83, 4),
            new("deep-tight", 64, 48, 146, 32, 136, 4)
        ];
        VerifyRanking();
        var transcript = new StringBuilder();
        foreach (var spec in specs)
        {
            var stages = CreateStages(spec.Depth);
            var requests = Enumerable.Range(0, spec.Requests).Select(i => CreateRequest(spec, i)).ToArray();
            Console.WriteLine($"{spec.Name}: {spec.Requests} requests, {spec.Depth} stages, " +
                $"{spec.BusyPercent}% reservation threshold, {spec.StateBytes} projected bytes");
            var evaluated = new Dictionary<Method, Proposal[]>();
            foreach (var method in Enum.GetValues<Method>())
            {
                var run = new Wave(stages, requests, spec.StateBytes, method);
                var serial = run.Execute(workers: 1);
                var parallel = run.Execute(workers: 4);
                if (Hash(serial) != Hash(parallel) || Hash(serial) != Hash(run.Execute(workers: 1)))
                    throw new InvalidOperationException($"Result changed with worker count or reuse in {spec.Name}/{method}.");
                for (var i = 0; i < serial.Length; i++)
                    Validate(stages, requests[i], serial[i]);
                var timing = Measure(run, workers: 1);
                var parallelTiming = Measure(run, workers: 4);
                evaluated.Add(method, serial);
                transcript.Append(spec.Name).Append('|').Append(method).Append('|').Append(Hash(serial)).Append('\n');
                Console.WriteLine($"  {method,-13} plans {serial.Count(p => p.Route is not null),3}; " +
                    $"checks {serial.Sum(p => p.Checks),7}; windows {serial.Sum(p => p.Windows),7}; " +
                    $"states {serial.Sum(p => p.States),6}; {timing.Median,8:F3} ms median, " +
                    $"{timing.Tail,8:F3} ms p95; {timing.Bytes,9} B/wave; " +
                    $"4 lanes {parallelTiming.Median:F3}/{parallelTiming.Tail:F3} ms");
            }
            var ranked = evaluated[Method.RankedCSharp];
            var local = evaluated[Method.LocalCSharp];
            var guarded = evaluated[Method.GuardedHtn];
            if (Hash(local) != Hash(evaluated[Method.LocalHtn]))
                throw new InvalidOperationException($"HTN differed from matching local choice in {spec.Name}.");
            if (Hash(guarded) != Hash(evaluated[Method.GuardedCSharp]))
                throw new InvalidOperationException($"HTN differed from matching guarded choice in {spec.Name}.");
            ReportQuality("local", local, ranked);
            ReportQuality("guarded", guarded, ranked);
        }
        Console.WriteLine($"Digest: {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(transcript.ToString())))}");
    }

    private static (double Median, double Tail, long Bytes) Measure(Wave wave, int workers)
    {
        const int batches = 21;
        for (var i = 0; i < 3; i++)
            wave.Execute(workers);
        var elapsed = new double[batches];
        long bytes = 0;
        for (var i = 0; i < batches; i++)
        {
            var allocation = workers == 1 ? GC.GetAllocatedBytesForCurrentThread() : 0;
            var start = Stopwatch.GetTimestamp();
            wave.Execute(workers);
            elapsed[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (workers == 1)
                bytes += GC.GetAllocatedBytesForCurrentThread() - allocation;
        }
        Array.Sort(elapsed);
        return (elapsed[batches / 2], elapsed[(int)Math.Ceiling(batches * 0.95) - 1], bytes / batches);
    }

    private static void ReportQuality(string label, Proposal[] choices, Proposal[] ranked)
    {
        var missed = 0;
        var higherCost = 0;
        var excessCost = 0;
        var noEarlier = 0;
        for (var i = 0; i < choices.Length; i++)
        {
            var choice = choices[i];
            var best = ranked[i];
            if (choice.Route is null)
            {
                if (best.Route is not null)
                    missed++;
                continue;
            }
            if (best.Route is null || (choice.Cost, choice.Finish).CompareTo((best.Cost, best.Finish)) < 0)
                throw new InvalidOperationException("A choice beat the exact reference.");
            var difference = choice.Cost - best.Cost;
            if (difference > 0)
                higherCost++;
            if (choice.Finish > best.Finish)
                noEarlier++;
            excessCost += difference;
        }
        if (label == "guarded" && missed != 0)
            throw new InvalidOperationException("The guarded planner lost an exact feasible route.");
        Console.WriteLine($"  {label}: missed {missed}, costlier {higherCost}, " +
            $"total excess cost {excessCost}, later {noEarlier}");
    }

    private static Operation[][] CreateStages(int depth)
    {
        var stages = new Operation[depth][];
        for (var stage = 0; stage < depth; stage++)
        {
            var local = new Operation(stage % FacilityCount, 3 + (stage % 4 == 2 ? 1 : 0), 1);
            var remote = new Operation((stage + 1) % FacilityCount, 2, 3);
            stages[stage] = stage < depth - 3 && stage % 5 != 4
                ? [local, remote, new(-1, 1, 5)]
                : [local, remote];
        }
        return stages;
    }

    private static Request CreateRequest(Spec spec, int index)
    {
        var deadline = spec.Deadline + index % 9 - 4;
        var budget = spec.Budget + index % 11 - 5;
        var prefix = new int[FacilityCount][];
        for (var facility = 0; facility < FacilityCount; facility++)
        {
            var busy = new int[deadline + 1];
            for (var tick = 0; tick < deadline; tick++)
            {
                var seed = unchecked((uint)(1 + index * 131 + facility * 389 + tick * 911));
                seed = unchecked((seed ^ (seed >> 16)) * 0x7feb352dU);
                seed = unchecked((seed ^ (seed >> 15)) * 0x846ca68bU);
                var reserved = index % 19 == 5 || (seed ^ (seed >> 16)) % 100 < spec.BusyPercent;
                busy[tick + 1] = busy[tick] + (reserved ? 1 : 0);
            }
            prefix[facility] = busy;
        }
        return new(deadline, budget, prefix);
    }

    private static bool TryOperation(Request request, Operation operation, int clock, Work work, out int finish)
    {
        work.Checks++;
        var latest = request.Deadline - operation.Duration;
        if (operation.Facility < 0)
        {
            finish = clock + operation.Duration;
            return clock <= latest;
        }
        var calendar = request.Reservations[operation.Facility];
        for (var start = clock; start <= latest; start++)
        {
            work.Windows++;
            var end = start + operation.Duration;
            if (calendar[end] == calendar[start])
            {
                finish = end;
                return true;
            }
        }
        finish = 0;
        return false;
    }

    private static Proposal Local(Operation[][] stages, Request request, bool guarded)
    {
        var work = new Work();
        var suffix = guarded ? new SuffixSearch(stages, request, work) : null;
        var route = new byte[stages.Length];
        var clock = 0;
        var cost = 0;
        for (var stage = 0; stage < stages.Length; stage++)
        {
            var chosen = false;
            for (var option = 0; option < stages[stage].Length; option++)
            {
                var operation = stages[stage][option];
                if (!TryChoice(request, operation, stage, clock, cost, work, suffix, out var finish))
                    continue;
                route[stage] = (byte)option;
                clock = finish;
                cost += operation.Cost;
                chosen = true;
                break;
            }
            if (!chosen)
                return new(null, 0, 0, work.Checks, work.Windows, work.States);
        }
        return new(route, clock, cost, work.Checks, work.Windows, work.States);
    }

    private static bool TryChoice(Request request, Operation operation, int stage, int clock, int priorCost,
        Work work, SuffixSearch suffix, out int finish)
    {
        var cost = priorCost + operation.Cost;
        if (!TryOperation(request, operation, clock, work, out finish) || cost > request.Budget)
            return false;
        if (suffix is null)
            return true;
        var remaining = suffix.Best(stage + 1, finish);
        return remaining.Found && cost + remaining.Cost <= request.Budget;
    }

    private static Proposal Rank(Operation[][] stages, Request request)
    {
        var work = new Work();
        var solver = new SuffixSearch(stages, request, work);
        var best = solver.Best(0, 0);
        if (!best.Found || best.Cost > request.Budget)
            return new(null, 0, 0, work.Checks, work.Windows, work.States);
        var route = new byte[stages.Length];
        var clock = 0;
        for (var stage = 0; stage < stages.Length; stage++)
        {
            var suffix = solver.Best(stage, clock);
            route[stage] = suffix.Option;
            clock = suffix.Next;
        }
        return new(route, best.Finish, best.Cost, work.Checks, work.Windows, work.States);
    }

    private static Domain<PlanningContext> BuildHierarchy(Operation[][] stages)
    {
        var builder = new DomainBuilder<PlanningContext>("Production wave").Sequence("Deliver project");
        for (var start = 0; start < stages.Length; start += ModuleSize)
        {
            builder.Sequence("Complete production module");
            for (var stage = start; stage < Math.Min(start + ModuleSize, stages.Length); stage++)
            {
                var capturedStage = stage;
                builder.Select("Choose material or facility");
                for (var option = 0; option < stages[stage].Length; option++)
                {
                    var capturedOption = option;
                    builder.Action(option.ToString())
                        .Condition("Check capacity, funds and optional suffix", c => c.Prepare(capturedStage, capturedOption))
                        .Effect("Advance speculative plan", EffectType.PlanOnly, (c, e) => c.Apply(e))
                        .End();
                }
                builder.End();
            }
            builder.End();
        }
        return builder.End().Build();
    }

    private static Proposal Decompose(Operation[][] stages, Request request, int width,
        bool guarded, Domain<PlanningContext> domain)
    {
        var context = new PlanningContext(stages, request, width, guarded);
        var status = domain.FindPlan(context, out var plan);
        var route = status == DecompositionStatus.Succeeded
            ? plan.Select(step => (byte)(step.Name[0] - '0')).ToArray()
            : null;
        return new(route, route is null ? 0 : context.Finish, route is null ? 0 : context.Cost,
            context.Work.Checks, context.Work.Windows, context.Work.States);
    }

    private static void Validate(Operation[][] stages, Request request, Proposal proposal)
    {
        if (proposal.Route is null)
            return;
        var clock = 0;
        var cost = 0;
        var work = new Work();
        if (proposal.Route.Length != stages.Length)
            throw new InvalidOperationException("Incomplete production route.");
        for (var step = 0; step < stages.Length; step++)
        {
            var operation = stages[step][proposal.Route[step]];
            if (!TryOperation(request, operation, clock, work, out var finish))
                throw new InvalidOperationException("Proposed a blocked stage.");
            clock = finish;
            cost += operation.Cost;
        }
        if (clock != proposal.Finish || cost != proposal.Cost || cost > request.Budget)
            throw new InvalidOperationException("Incorrect production result.");
    }

    private static void VerifyRanking()
    {
        var spec = new Spec("Ranking oracle", 16, 6, 18, 25, 19, 4);
        var stages = CreateStages(spec.Depth);
        for (var i = 0; i < spec.Requests; i++)
        {
            var request = CreateRequest(spec, i);
            var actual = Rank(stages, request);
            var work = new Work();
            var best = (Cost: int.MaxValue, Finish: int.MaxValue);
            var path = new byte[stages.Length];
            byte[] expected = null;
            Visit(0, 0, 0);
            if ((actual.Route is null) != (expected is null) ||
                expected is not null && (best != (actual.Cost, actual.Finish) || !expected.SequenceEqual(actual.Route)))
                throw new InvalidOperationException("Ranked search diverged from exhaustive route enumeration.");

            void Visit(int stage, int clock, int cost)
            {
                if (stage == stages.Length)
                {
                    if (cost <= request.Budget && (cost, clock).CompareTo(best) < 0)
                    {
                        expected = (byte[])path.Clone();
                        best = (cost, clock);
                    }
                    return;
                }
                for (var choice = 0; choice < stages[stage].Length; choice++)
                {
                    var operation = stages[stage][choice];
                    if (!TryOperation(request, operation, clock, work, out var finish))
                        continue;
                    path[stage] = (byte)choice;
                    Visit(stage + 1, finish, cost + operation.Cost);
                }
            }
        }
    }

    private static string Hash(Proposal[] proposals)
    {
        var receipt = new StringBuilder();
        foreach (var p in proposals)
            receipt.Append(p.Route is null ? "-" : Convert.ToHexString(p.Route)).Append('|')
                .Append(p.Finish).Append('|').Append(p.Cost).Append('|').Append(p.Checks)
                .Append('|').Append(p.Windows).Append('|').Append(p.States).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(receipt.ToString())));
    }

    private sealed record Spec(string Name, int Requests, int Depth, int Deadline,
        int BusyPercent, int Budget, int StateBytes);
    private sealed record Request(int Deadline, int Budget, int[][] Reservations);
    private readonly record struct Operation(int Facility, int Duration, int Cost);
    private readonly record struct Proposal(byte[] Route, int Finish, int Cost, int Checks, int Windows, int States);
    private readonly record struct Suffix(bool Found, int Cost, int Finish, byte Option, int Next);

    private sealed class Work
    {
        public int Checks { get; set; }
        public int Windows { get; set; }
        public int States { get; set; }
    }

    private sealed class SuffixSearch(Operation[][] stages, Request request, Work work)
    {
        private readonly Suffix?[,] _cache = new Suffix?[stages.Length, request.Deadline + 1];

        public Suffix Best(int stage, int clock)
        {
            if (stage == stages.Length)
                return new(true, 0, clock, 0, clock);
            if (_cache[stage, clock] is { } existing)
                return existing;
            work.States++;
            Suffix best = default;
            for (var index = 0; index < stages[stage].Length; index++)
            {
                var operation = stages[stage][index];
                if (!TryOperation(request, operation, clock, work, out var finish))
                    continue;
                var later = Best(stage + 1, finish);
                var cost = operation.Cost + later.Cost;
                if (later.Found && (!best.Found || (cost, later.Finish).CompareTo((best.Cost, best.Finish)) < 0))
                    best = new(true, cost, later.Finish, (byte)index, finish);
            }
            _cache[stage, clock] = best;
            return best;
        }
    }

    private sealed class Wave(Operation[][] stages, Request[] requests, int width, Method method)
    {
        private readonly Domain<PlanningContext>[] _domains = method is Method.LocalHtn or Method.GuardedHtn
            ? Enumerable.Range(0, 4).Select(_ => BuildHierarchy(stages)).ToArray()
            : [];

        public Proposal[] Execute(int workers)
        {
            var results = new Proposal[requests.Length];
            if (workers == 1)
                Process(0);
            else
                Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, Process);
            return results;

            void Process(int lane)
            {
                for (var index = lane; index < requests.Length; index += workers)
                    results[index] = method switch
                    {
                        Method.LocalCSharp => Local(stages, requests[index], guarded: false),
                        Method.GuardedCSharp => Local(stages, requests[index], guarded: true),
                        Method.RankedCSharp => Rank(stages, requests[index]),
                        _ => Decompose(stages, requests[index], width, method == Method.GuardedHtn, _domains[lane])
                    };
            }
        }
    }

    private sealed class PlanningContext : BaseContext
    {
        private readonly Operation[][] _stages;
        private readonly Request _request;
        private readonly SuffixSearch _suffix;

        public PlanningContext(Operation[][] stages, Request request, int width, bool guarded)
        {
            _stages = stages;
            _request = request;
            WorldState = new byte[width];
            _suffix = guarded ? new SuffixSearch(stages, request, Work) : null;
            Init();
        }

        public Work Work { get; } = new();
        public int Finish { get; private set; }
        public int Cost { get; private set; }
        public override byte[] WorldState { get; }
        public override IFactory Factory { get; protected set; } = new DefaultFactory();
        public override IPlannerState PlannerState { get; protected set; } = new DefaultPlannerState();
        public override List<string> MTRDebug { get; set; }
        public override List<string> LastMTRDebug { get; set; }
        public override bool DebugMTR => false;
        public override Queue<IBaseDecompositionLogEntry> DecompositionLog { get; set; }
        public override bool LogDecomposition => false;

        public bool Prepare(int stage, int option)
        {
            var operation = _stages[stage][option];
            var clock = Read(0);
            var cost = Read(2);
            if (!TryChoice(_request, operation, stage, clock, cost, Work, _suffix, out var finish))
                return false;
            Finish = finish;
            Cost = cost + operation.Cost;
            return true;
        }

        public void Apply(EffectType effect)
        {
            Write(0, Finish, effect);
            Write(2, Cost, effect);
        }

        private int Read(int slot) => GetState(slot) | GetState(slot + 1) << 8;

        private void Write(int slot, int value, EffectType effect)
        {
            SetState(slot, (byte)(value & 0xff), setAsDirty: false, e: effect);
            SetState(slot + 1, (byte)(value >> 8), setAsDirty: false, e: effect);
        }
    }
}
