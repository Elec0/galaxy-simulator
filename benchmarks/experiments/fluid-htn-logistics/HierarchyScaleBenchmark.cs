using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using FluidHTN;
using FluidHTN.Compounds;
using FluidHTN.Contexts;
using FluidHTN.Debug;
using FluidHTN.Factory;
using FluidHTN.PrimitiveTasks;
using static BenchmarkTiming;

static class HierarchyScaleBenchmark
{
    private const int FacilityCount = 4;

    public static void Run()
    {
        Shape[] shapes =
        [
            new("regional", 4, 2, 16),
            new("deep-chain", 24, 1, 64),
            new("binary-production", 9, 2, 64),
            new("wide-production", 7, 3, 64)
        ];
        var transcript = new StringBuilder();
        foreach (var shape in shapes)
        {
            var requests = Enumerable.Range(0, shape.Requests).Select(index => CreateRequest(shape, index)).ToArray();
            var domain = BuildDomain(shape);
            var depthCache = new DepthArrayCache(requests[0].Balances.Length * 2);
            var expected = requests.Select(request => SolveNative(shape, request)).ToArray();
            var references = new StringBuilder();
            for (var i = 0; i < requests.Length; i++)
            {
                Verify(shape, requests[i], expected[i]);
                Check(expected[i], SolveHtn(domain, requests[i]));
                Check(expected[i], SolveHtn(domain, requests[i], depthCache));
                Check(expected[i], SolveNative(shape, requests[i]));
                AppendPlan(references, expected[i]);
            }

            var laneDigests = new string[4];
            Parallel.For(0, laneDigests.Length, lane =>
            {
                var laneDomain = BuildDomain(shape);
                var laneCache = new DepthArrayCache(requests[0].Balances.Length * 2);
                var results = new StringBuilder();
                for (var i = 0; i < requests.Length; i++)
                {
                    var actual = SolveHtn(laneDomain, requests[i]);
                    Check(expected[i], actual);
                    Check(expected[i], SolveHtn(laneDomain, requests[i], laneCache));
                    AppendPlan(results, actual);
                }
                laneDigests[lane] = Digest(results);
            });

            var digest = Digest(references);
            if (laneDigests.Any(laneDigest => laneDigest != digest))
                throw new InvalidOperationException($"Concurrent domain results changed for {shape.Name}.");
            transcript.Append(shape.Name).Append('|').Append(digest).Append('\n');

            var feasible = expected.Where(result => result.Plan is not null).ToArray();
            var steps = feasible.SelectMany(result => result.Plan).ToArray();
            var equivalentCapacity = steps.Where(step => step.Method == Method.Make)
                .Sum(step => MakeCapacity(step.Blueprint));
            Console.WriteLine($"{shape.Name}: {shape.Blueprints} blueprint levels, fanout {shape.Fanout}, {shape.Requests} requests");
            Console.WriteLine($"  {feasible.Length} feasible, {steps.Length} emitted steps, longest {feasible.Max(result => result.Plan.Length)}, " +
                $"{expected.Sum(result => result.Checks)} primitive checks, {equivalentCapacity} capacity, " +
                $"{steps.Where(step => step.Method == Method.Buy).Sum(step => BuyCost(step.Blueprint))} purchase cost");
            Console.WriteLine($"  Work and plan digest {digest}");
            Measure("HTN setup", () => BuildDomain(shape), batchSize: 20);
            Measure("C# batch", () => RunBatch(shape, requests, domain: null), batchSize: 20);
            Measure("HTN batch", () => RunBatch(shape, requests, domain), batchSize: 20);
            Measure("HTN pooled", () => RunBatch(shape, requests, domain, depthCache), batchSize: 20);
        }
        Console.WriteLine($"Digest: {Digest(transcript)}");
    }

    private static Request CreateRequest(Shape shape, int index)
    {
        var balances = new ushort[shape.Blueprints + FacilityCount + 1];
        var kind = index % 4;
        for (var level = 0; level < shape.Blueprints - 1; level++)
        {
            if (kind != 0 && (index + level * 11) % 7 == 0)
                balances[level] = (ushort)(1 + (index + level) % 3);
        }
        for (var cell = 0; cell < FacilityCount; cell++)
        {
            balances[shape.Blueprints + cell] = kind switch
            {
                0 or 1 => 5000,
                2 => (ushort)(4 + (index + cell * 13) % 11),
                _ => (ushort)(1 + (index + cell) % 3)
            };
        }
        balances[^1] = kind == 2 ? (ushort)500 : (ushort)0;
        return new([.. balances]);
    }

    private static int RunBatch(Shape shape, Request[] requests, Domain<HierarchyContext> domain,
        IFactory factory = null)
    {
        var total = 0;
        foreach (var request in requests)
        {
            var result = domain is null ? SolveNative(shape, request) : SolveHtn(domain, request, factory);
            total += result.Checks + (result.Plan?.Length ?? 0);
        }
        return total;
    }

    private static Result SolveNative(Shape shape, Request request)
    {
        var balances = request.Balances.ToArray();
        var plan = new List<ProductionStep>();
        var journal = new List<Change>();
        var checks = 0;
        var found = Produce(shape.Blueprints - 1);
        return new(found ? plan.ToArray() : null, checks);

        bool Produce(int blueprint)
        {
            if (Apply(new(blueprint, Method.Stock)))
                return true;
            var checkpoint = plan.Count;
            if (ProduceChildren(blueprint) && Apply(new(blueprint, Method.Make)))
                return true;
            for (var index = journal.Count - 1; index >= checkpoint; index--)
            {
                var entry = journal[index];
                balances[entry.Slot] = entry.Balance;
            }
            journal.RemoveRange(checkpoint, journal.Count - checkpoint);
            plan.RemoveRange(checkpoint, plan.Count - checkpoint);
            return Apply(new(blueprint, Method.Buy));
        }

        bool ProduceChildren(int blueprint)
        {
            if (blueprint == 0)
                return true;
            for (var child = 0; child < shape.Fanout; child++)
                if (!Produce(blueprint - 1))
                    return false;
            return true;
        }

        bool Apply(ProductionStep step)
        {
            checks++;
            var (slot, required) = Claim(shape, step);
            if (balances[slot] < required)
                return false;
            journal.Add(new(slot, balances[slot]));
            balances[slot] -= required;
            plan.Add(step);
            return true;
        }
    }

    private static Domain<HierarchyContext> BuildDomain(Shape shape)
    {
        Domain<HierarchyContext> child = null;
        for (var level = 0; level < shape.Blueprints; level++)
        {
            var builder = new DomainBuilder<HierarchyContext>($"Blueprint {level}").Select("Source");
            AddStep(builder, shape, new(level, Method.Stock));
            builder.Sequence("Fabricate");
            if (child is not null)
                for (var copy = 0; copy < shape.Fanout; copy++)
                    builder.Splice(child);
            AddStep(builder, shape, new(level, Method.Make));
            builder.End();
            AddStep(builder, shape, new(level, Method.Buy));
            child = builder.End().Build();
        }
        return child;
    }

    private static void AddStep(DomainBuilder<HierarchyContext> builder, Shape shape, ProductionStep step)
    {
        var (slot, required) = Claim(shape, step);
        builder.PrimitiveTask<BlueprintTask>($"{step.Blueprint}:{step.Method}");
        ((BlueprintTask)builder.Pointer).Step = step;
        builder.Condition("Available", context => context.CanClaim(slot, required))
            .Effect("Reserve projected resource", EffectType.PlanOnly,
                (context, effect) => context.Claim(slot, required, effect))
            .End();
    }

    private static Result SolveHtn(Domain<HierarchyContext> domain, Request request, IFactory factory = null)
    {
        var context = new HierarchyContext(request, factory);
        var status = domain.FindPlan(context, out var tasks);
        if (status != DecompositionStatus.Succeeded)
            return new(null, context.Checks);
        var plan = new ProductionStep[tasks.Count];
        var index = 0;
        foreach (var task in tasks)
            plan[index++] = ((BlueprintTask)task).Step;
        return new(plan, context.Checks);
    }

    private static void Verify(Shape shape, Request request, Result result)
    {
        if (result.Plan is null)
            return;
        var balances = request.Balances.ToArray();
        var produced = new int[shape.Blueprints];
        foreach (var step in result.Plan)
        {
            var (slot, required) = Claim(shape, step);
            if (balances[slot] < required)
                throw new InvalidOperationException($"Plan exceeded projected balance in {shape.Name}.");
            balances[slot] -= required;
            if (step.Method == Method.Make && step.Blueprint > 0)
            {
                var material = step.Blueprint - 1;
                if (produced[material] < shape.Fanout)
                    throw new InvalidOperationException($"Plan fabricated without dependencies in {shape.Name}.");
                produced[material] -= shape.Fanout;
            }
            produced[step.Blueprint]++;
        }
        if (produced[^1] != 1 || produced[..^1].Any(count => count != 0))
            throw new InvalidOperationException($"Plan emitted surplus or missing components in {shape.Name}.");
    }

    private static (int Slot, ushort Required) Claim(Shape shape, ProductionStep step) => step.Method switch
    {
        Method.Stock => (step.Blueprint, 1),
        Method.Make => (shape.Blueprints + step.Blueprint % FacilityCount, MakeCapacity(step.Blueprint)),
        Method.Buy => (shape.Blueprints + FacilityCount, BuyCost(step.Blueprint)),
        _ => throw new ArgumentOutOfRangeException(nameof(step))
    };

    private static ushort MakeCapacity(int blueprint) => (ushort)(1 + blueprint % 3);
    private static ushort BuyCost(int blueprint) => (ushort)(3 + blueprint * 2);

    private static void Check(Result expected, Result actual)
    {
        if (expected.Checks != actual.Checks || (expected.Plan is null) != (actual.Plan is null)
            || (expected.Plan is not null && !expected.Plan.AsSpan().SequenceEqual(actual.Plan)))
            throw new InvalidOperationException(
                $"Plan or primitive check count differs: {expected.Plan?.Length}/{expected.Checks} " +
                $"vs {actual.Plan?.Length}/{actual.Checks}.");
    }

    private static void AppendPlan(StringBuilder output, Result result)
    {
        output.Append(result.Checks).Append('|');
        if (result.Plan is not null)
            foreach (var step in result.Plan)
                output.Append(step.Blueprint).Append(':').Append(step.Method).Append(',');
        output.Append('\n');
    }

    private static string Digest(StringBuilder transcript)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(transcript.ToString())));

    private sealed record Shape(string Name, int Blueprints, int Fanout, int Requests);
    private sealed record Request(ImmutableArray<ushort> Balances);
    private enum Method { Stock, Make, Buy }
    private readonly record struct ProductionStep(int Blueprint, Method Method);
    private readonly record struct Change(int Slot, ushort Balance);
    private readonly record struct Result(ProductionStep[] Plan, int Checks);

    private sealed class BlueprintTask : PrimitiveTask
    {
        public ProductionStep Step { get; set; }
    }

    private sealed class HierarchyContext : BaseContext
    {
        public HierarchyContext(Request request, IFactory factory)
        {
            Factory = factory ?? new DefaultFactory();
            WorldState = new byte[request.Balances.Length * 2];
            Init();
            for (var slot = 0; slot < request.Balances.Length; slot++)
                Write(slot, request.Balances[slot], EffectType.PlanOnly);
        }

        public int Checks { get; private set; }
        public override byte[] WorldState { get; }
        public override IFactory Factory { get; protected set; }
        public override IPlannerState PlannerState { get; protected set; } = new DefaultPlannerState();
        public override List<string> MTRDebug { get; set; }
        public override List<string> LastMTRDebug { get; set; }
        public override bool DebugMTR => false;
        public override Queue<IBaseDecompositionLogEntry> DecompositionLog { get; set; }
        public override bool LogDecomposition => false;

        public bool CanClaim(int slot, ushort required)
        {
            Checks++;
            return Read(slot) >= required;
        }

        public void Claim(int slot, ushort required, EffectType effect)
            => Write(slot, (ushort)(Read(slot) - required), effect);

        private ushort Read(int slot) => (ushort)(GetState(slot * 2) | GetState(slot * 2 + 1) << 8);

        private void Write(int slot, ushort value, EffectType effect)
        {
            var low = (byte)value;
            var high = (byte)(value >> 8);
            if (GetState(slot * 2) != low)
                SetState(slot * 2, low, setAsDirty: false, e: effect);
            if (GetState(slot * 2 + 1) != high)
                SetState(slot * 2 + 1, high, setAsDirty: false, e: effect);
        }
    }

    private sealed class DepthArrayCache(int size) : IFactory
    {
        private readonly DefaultFactory _fallback = new();
        private readonly Stack<int[]> _depths = new();

        // Fluid HTN fills every depth entry and uses the array length as the rollback bound.
        public T[] CreateArray<T>(int length) => typeof(T) == typeof(int) && length == size
            && _depths.TryPop(out var depths) ? (T[])(object)depths : _fallback.CreateArray<T>(length);

        public bool FreeArray<T>(ref T[] array)
        {
            if (array is not int[] depths || depths.Length != size)
                return _fallback.FreeArray(ref array);
            _depths.Push(depths);
            array = null;
            return true;
        }

        public List<T> CreateList<T>() => _fallback.CreateList<T>();
        public bool FreeList<T>(ref List<T> list) => _fallback.FreeList(ref list);
        public Queue<T> CreateQueue<T>() => _fallback.CreateQueue<T>();
        public bool FreeQueue<T>(ref Queue<T> queue) => _fallback.FreeQueue(ref queue);
        public T Create<T>() where T : new() => _fallback.Create<T>();
        public bool Free<T>(ref T value) => _fallback.Free(ref value);
    }
}
