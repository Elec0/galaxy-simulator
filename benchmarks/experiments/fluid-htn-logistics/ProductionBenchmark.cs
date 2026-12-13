using System.Security.Cryptography;
using System.Text;
using FluidHTN;
using FluidHTN.Compounds;
using FluidHTN.Contexts;
using FluidHTN.Debug;
using FluidHTN.Factory;
using static BenchmarkTiming;

static class ProductionBenchmark
{
    private static readonly Step[] PlateSources = [Step.TakePlate, Step.MakePlate, Step.BuyPlate];
    private static readonly Step[] CircuitSources = [Step.TakeCircuit, Step.MakeCircuit, Step.BuyCircuit];

    public static void Run(bool measure = true)
    {
        const int repetitions = 64;
        var transcript = new StringBuilder();
        foreach (var fixture in CreateFixtures())
        {
            var definition = new Definition(fixture.Recycling);
            var native = Search(fixture, definition, rank: false);
            var best = Search(fixture, definition, rank: true);
            var nested = BuildNested(definition);
            var expanded = BuildExpanded(definition);
            var nestedResult = Decompose(fixture, nested);
            var expandedResult = Decompose(fixture, expanded);
            if (ScoreOf(best) != fixture.ExpectedBest || ScoreOf(nestedResult) != fixture.ExpectedNested ||
                PlanOf(native) != PlanOf(expandedResult))
                throw new InvalidOperationException(
                    $"{fixture.Name}: expected {fixture.ExpectedBest}/{fixture.ExpectedNested}; " +
                    $"best {Describe(best)}; native {Describe(native)}; nested {Describe(nestedResult)}; " +
                    $"expanded {Describe(expandedResult)}.");

            foreach (var result in new[] { native, best, nestedResult, expandedResult })
                VerifyPlan(fixture, result);

            var receipt = Receipt(native, best, nestedResult, expandedResult);
            for (var i = 0; i < repetitions; i++)
                CheckRepeat(fixture, definition, nested, expanded, receipt);
            var lanes = new string[4];
            Parallel.For(0, lanes.Length, lane =>
            {
                var laneNested = BuildNested(definition);
                var laneExpanded = BuildExpanded(definition);
                for (var i = 0; i < repetitions; i++)
                    lanes[lane] = CheckRepeat(fixture, definition, laneNested, laneExpanded, receipt);
            });
            transcript.Append(fixture.Name).Append('|').Append(receipt).Append('|')
                .AppendJoin('|', lanes).Append('\n');

            Console.WriteLine(fixture.Name);
            Console.WriteLine($"  C# first        {Describe(native)}");
            Console.WriteLine($"  C# ranked       {Describe(best)}");
            Console.WriteLine($"  HTN nested      {Describe(nestedResult)}");
            Console.WriteLine($"  HTN expanded    {Describe(expandedResult)}");
            if (measure)
            {
                Measure("Nested setup", () => BuildNested(definition), batchSize: 20);
                Measure("Expanded setup", () => BuildExpanded(definition), batchSize: 20);
                Measure("C# first", () => Search(fixture, definition, rank: false));
                Measure("C# ranked", () => Search(fixture, definition, rank: true));
                Measure("HTN nested", () => Decompose(fixture, nested));
                Measure("HTN expanded", () => Decompose(fixture, expanded));
            }
        }
        const string expected = "3CD02AA19991427D73394DFE330AED04D33846F61B81199AA92480B339EA41F2";
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(transcript.ToString())));
        if (digest != expected)
            throw new InvalidOperationException($"Dependent production regression changed. Expected {expected}, saw {digest}.");
        Console.WriteLine($"Digest: {digest}");
    }

    private static Fixture[] CreateFixtures()
    {
        var salvage = new Stock(Ore: 0, Plates: 1, Circuits: 1, Salvage: 1);
        return
        [
            new("stock-on-hand", new(Ore: 3, Plates: 2, Circuits: 1, Market: 3),
                10, 0b11, false, new(0, 7), new(0, 7)),
            new("make-dependent-materials", new(Ore: 3), 18, 0b11000, false, new(3, 15), new(3, 15)),
            new("late-capacity-conflict", new(Ore: 1, Plates: 1, Circuits: 1, Market: 1),
                8, 1u << 5, false, new(5, 7), null),
            new("recycling-disabled", salvage, 8, 0, false, null, null),
            new("recycling-enabled", salvage, 8, 0, true, new(0, 7), new(0, 7)),
            new("cheaper-recycled-plate", salvage with { Ore = 1, Market = 1 },
                10, 0, true, new(0, 7), new(1, 8)),
            new("assembly-capacity-unavailable", new(Plates: 2, Circuits: 1), 5, 0b1, false, null, null)
        ];
    }

    private static Result Search(Fixture fixture, Definition definition, bool rank)
    {
        var work = new Work();
        var path = new Step[definition.Stages.Length];
        Step[] bestPlan = null;
        State best = default;
        Visit(0, new(fixture.Stock, 0, 0));
        return new(bestPlan, best, work.Checks, work.Windows);

        bool Visit(int stage, State state)
        {
            if (stage == definition.Stages.Length)
            {
                if (bestPlan is null || (state.Cost, state.Clock).CompareTo((best.Cost, best.Clock)) < 0)
                {
                    best = state;
                    bestPlan = (Step[])path.Clone();
                }
                return !rank;
            }
            foreach (var step in definition.Stages[stage])
            {
                if (!TryStep(fixture, step, state, work, out var next))
                    continue;
                path[stage] = step;
                if (Visit(stage + 1, next))
                    return true;
            }
            return false;
        }
    }

    private static Domain<ProductionContext> BuildNested(Definition definition)
    {
        var builder = new DomainBuilder<ProductionContext>("Nested production");
        builder.Sequence("Build kit").Sequence("Build hull");
        AddSource(builder, "Source hull plate", definition.Plates);
        AddStep(builder, Step.AssembleHull);
        builder.End().Sequence("Build controls");
        AddSource(builder, "Source controls plate", definition.Plates);
        AddSource(builder, "Source controls circuit", CircuitSources);
        AddStep(builder, Step.AssembleControls);
        builder.End();
        AddStep(builder, Step.IntegrateKit);
        return builder.End().Build();
    }

    private static void AddSource(DomainBuilder<ProductionContext> builder, string name, Step[] options)
    {
        builder.Select(name);
        foreach (var step in options)
            AddStep(builder, step);
        builder.End();
    }

    private static Domain<ProductionContext> BuildExpanded(Definition definition)
    {
        var builder = new DomainBuilder<ProductionContext>("Expanded production").Select("Complete routes");
        var path = new Step[definition.Stages.Length];
        AddRoutes(0);
        return builder.End().Build();

        void AddRoutes(int stage)
        {
            if (stage == definition.Stages.Length)
            {
                builder.Sequence("Build kit by route");
                foreach (var step in path)
                    AddStep(builder, step);
                builder.End();
                return;
            }
            foreach (var step in definition.Stages[stage])
            {
                path[stage] = step;
                AddRoutes(stage + 1);
            }
        }
    }

    private static void AddStep(DomainBuilder<ProductionContext> builder, Step step)
    {
        builder.Action(step.ToString())
            .Condition("Can perform step", context => context.Prepare(step))
            .Effect("Apply projected state", EffectType.PlanOnly, (context, effect) => context.Apply(effect))
            .End();
    }

    private static Result Decompose(Fixture fixture, Domain<ProductionContext> domain)
    {
        var context = new ProductionContext(fixture);
        var status = domain.FindPlan(context, out var steps);
        return status == DecompositionStatus.Succeeded
            ? new(steps.Select(task => Enum.Parse<Step>(task.Name)).ToArray(),
                context.LastApplied, context.Work.Checks, context.Work.Windows)
            : new(null, default, context.Work.Checks, context.Work.Windows);
    }

    private static bool TryStep(Fixture fixture, Step step, State state, Work work, out State next)
    {
        work.Checks++;
        var stock = state.Stock;
        Stock? projected = step switch
        {
            Step.TakePlate when stock.Plates > 0 => stock,
            Step.TakeCircuit when stock.Circuits > 0 => stock,
            Step.MakePlate when stock.Ore > 0 => stock with { Ore = stock.Ore - 1, Plates = stock.Plates + 1 },
            Step.MakeCircuit when stock.Ore > 0 => stock with { Ore = stock.Ore - 1, Circuits = stock.Circuits + 1 },
            Step.BuyPlate when stock.Market > 0 => stock with { Market = stock.Market - 1, Plates = stock.Plates + 1 },
            Step.BuyCircuit when stock.Market > 0 => stock with { Market = stock.Market - 1, Circuits = stock.Circuits + 1 },
            Step.RecyclePlate when stock.Salvage > 0 => stock with { Salvage = stock.Salvage - 1, Plates = stock.Plates + 1 },
            Step.AssembleHull when stock.Plates > 0 => stock with { Plates = stock.Plates - 1, Hulls = stock.Hulls + 1 },
            Step.AssembleControls when stock.Plates > 0 && stock.Circuits > 0 => stock with
            {
                Plates = stock.Plates - 1, Circuits = stock.Circuits - 1, Controls = stock.Controls + 1
            },
            Step.IntegrateKit when stock.Hulls > 0 && stock.Controls > 0 => stock with
            {
                Hulls = stock.Hulls - 1, Controls = stock.Controls - 1, Kits = stock.Kits + 1
            },
            _ => null
        };
        next = default;
        if (projected is null)
            return false;

        var (duration, cost, facility) = step switch
        {
            Step.TakePlate or Step.TakeCircuit => (0, 0, false),
            Step.BuyPlate or Step.BuyCircuit => (1, 5, false),
            Step.MakePlate => (3, 1, true),
            Step.MakeCircuit => (2, 1, true),
            Step.IntegrateKit => (1, 0, true),
            _ => (2, 0, true)
        };
        for (var start = state.Clock; start + duration <= fixture.Deadline; start++)
        {
            if (facility)
            {
                work.Windows++;
                var slots = ((1u << duration) - 1) << start;
                if ((fixture.Reserved & slots) != 0)
                    continue;
            }
            next = new(projected.Value, start + duration, state.Cost + cost);
            return true;
        }
        return false;
    }

    private static void VerifyPlan(Fixture fixture, Result result)
    {
        if (result.Steps is null)
            return;
        var state = new State(fixture.Stock, 0, 0);
        var work = new Work();
        foreach (var step in result.Steps)
        {
            if (!TryStep(fixture, step, state, work, out var next))
                throw new InvalidOperationException($"Invalid emitted step {step} in {fixture.Name}.");
            state = next;
        }
        if (state != result.State || state.Stock.Kits != 1)
            throw new InvalidOperationException($"Invalid final state in {fixture.Name}.");
    }

    private static string CheckRepeat(Fixture fixture, Definition definition,
        Domain<ProductionContext> nested, Domain<ProductionContext> expanded, string expected)
    {
        var actual = Receipt(Search(fixture, definition, rank: false), Search(fixture, definition, rank: true),
            Decompose(fixture, nested), Decompose(fixture, expanded));
        if (actual != expected)
            throw new InvalidOperationException($"Result changed in {fixture.Name}.");
        return actual;
    }

    private static Score? ScoreOf(Result result) => result.Steps is null
        ? null
        : new(result.State.Cost, result.State.Clock);
    private static string PlanOf(Result result) => result.Steps is null
        ? "none"
        : $"{string.Join('+', result.Steps)}/{result.State.Cost} cost/{result.State.Clock} finish";
    private static string Describe(Result result) => $"{PlanOf(result)}/{result.Checks} checks/{result.Windows} windows";
    private static string Receipt(params Result[] results) => string.Join('|', results.Select(Describe));

    private enum Step
    {
        TakePlate, MakePlate, BuyPlate, RecyclePlate,
        TakeCircuit, MakeCircuit, BuyCircuit, AssembleHull, AssembleControls, IntegrateKit
    }

    private sealed class Definition
    {
        public Definition(bool recycling)
        {
            Plates = recycling ? [.. PlateSources, Step.RecyclePlate] : PlateSources;
            Stages =
                [Plates, [Step.AssembleHull], Plates, CircuitSources, [Step.AssembleControls], [Step.IntegrateKit]];
        }

        public Step[] Plates { get; }
        public Step[][] Stages { get; }
    }

    private sealed record Fixture(string Name, Stock Stock, int Deadline, uint Reserved, bool Recycling,
        Score? ExpectedBest, Score? ExpectedNested);
    private readonly record struct Score(int Cost, int Finish);
    private readonly record struct Stock(
        int Ore = 0, int Plates = 0, int Circuits = 0, int Salvage = 0, int Market = 0,
        int Hulls = 0, int Controls = 0, int Kits = 0);
    private readonly record struct State(Stock Stock, int Clock, int Cost);
    private readonly record struct Result(Step[] Steps, State State, int Checks, int Windows);
    private sealed class Work
    {
        public int Checks { get; set; }
        public int Windows { get; set; }
    }

    private sealed class ProductionContext : BaseContext
    {
        private readonly Fixture _fixture;
        private State _prepared;

        public ProductionContext(Fixture fixture)
        {
            _fixture = fixture;
            Init();
            ApplyState(new(fixture.Stock, 0, 0), EffectType.PlanOnly);
        }

        public Work Work { get; } = new();
        public State LastApplied { get; private set; }
        public override byte[] WorldState { get; } = new byte[10];
        public override IFactory Factory { get; protected set; } = new DefaultFactory();
        public override IPlannerState PlannerState { get; protected set; } = new DefaultPlannerState();
        public override List<string> MTRDebug { get; set; }
        public override List<string> LastMTRDebug { get; set; }
        public override bool DebugMTR => false;
        public override Queue<IBaseDecompositionLogEntry> DecompositionLog { get; set; }
        public override bool LogDecomposition => false;

        public bool Prepare(Step step)
        {
            var state = new State(new(GetState(0), GetState(1), GetState(2), GetState(3),
                GetState(4), GetState(5), GetState(6), GetState(7)), GetState(8), GetState(9));
            return TryStep(_fixture, step, state, Work, out _prepared);
        }

        public void Apply(EffectType effect)
        {
            ApplyState(_prepared, effect);
            LastApplied = _prepared;
        }

        private void ApplyState(State state, EffectType effect)
        {
            var stock = state.Stock;
            ReadOnlySpan<int> values =
                [stock.Ore, stock.Plates, stock.Circuits, stock.Salvage, stock.Market,
                    stock.Hulls, stock.Controls, stock.Kits, state.Clock, state.Cost];
            for (var slot = 0; slot < values.Length; slot++)
                if (GetState(slot) != values[slot])
                    SetState(slot, checked((byte)values[slot]), setAsDirty: false, e: effect);
        }
    }
}
