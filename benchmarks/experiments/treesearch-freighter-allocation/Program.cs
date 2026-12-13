using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TreesearchLib;
using Route = AllocationProblem.Route;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
VerifyExactOracle();
var transcript = new StringBuilder();
foreach (var problem in AllocationProblem.CreateProblems())
{
    var optimum = Exact(problem);
    if (problem.Name == "compatibility-trap" && optimum != 45 * AllocationProblem.ServiceScale - 12)
        throw new InvalidOperationException("The compatibility fixture changed.");
    Console.WriteLine($"{problem.Name}: {problem.Ships} ships, {problem.Loads.Length} loads, " +
        $"{problem.LoadingSlots.Length} depots, {problem.LoadingSlots.Sum()} slots, " +
        $"{problem.Loads.Sum(load => load.Routes.Length)} eligible shortlisted routes; " +
        $"exact service {Service(optimum)}, travel {Travel(optimum)}");
    var bound = new long[problem.Loads.Length + 1];
    for (var i = problem.Loads.Length - 1; i >= 0; i--)
        bound[i] = bound[i + 1] + (problem.Loads[i].Routes is [var first, ..] ? problem.Loads[i].Value(first) : 0);
    var settings = problem.Name == "compatibility-trap"
        ? new[] { new Setting(1, 100), new(16, 1), new(16, 100), new(0, 100) }
        : new[] { new Setting(1, 4096), new(16, 512), new(16, 4096), new(16, 32768), new(16, 131072),
            new(0, 512), new(0, 4096), new(0, 32768), new(0, 131072) };
    foreach (var setting in settings)
    {
        var direct = Direct(problem, bound, setting);
        var library = Library(problem, bound, setting);
        var receipt = VerifyPair(problem, optimum, setting.Limit, direct, library);
        var repeat = new string[4];
        Parallel.For(0, repeat.Length, lane =>
        {
            repeat[lane] = VerifyPair(problem, optimum, setting.Limit,
                Direct(problem, bound, setting), Library(problem, bound, setting));
        });
        if (repeat.Any(other => other != receipt))
            throw new InvalidOperationException($"Work or plan changed across lanes in {problem.Name}.");
        transcript.Append(problem.Name).Append('|').Append(setting.Name).Append('|').Append(setting.Limit)
            .Append('|').Append(receipt).Append('\n');

        var nativeTime = Measure(() => Direct(problem, bound, setting));
        var libraryTime = Measure(() => Library(problem, bound, setting));
        var gap = Service(optimum) - Service(direct.Best.Score);
        Console.WriteLine($"  {setting.Name,-7} budget {setting.Limit,6}: {direct.Visits,6} nodes, {direct.RouteTests,6} route tests, " +
            $"depth {direct.Depth,4}; {direct.Best.Assigned,4} assigned; service {Service(direct.Best.Score),6} " +
            $"(gap {gap,6}), travel {Travel(direct.Best.Score),5}; " +
            $"C# {nativeTime.Milliseconds,7:F3} ms / {nativeTime.Bytes,9} B; " +
            $"TSL {libraryTime.Milliseconds,7:F3} ms / {libraryTime.Bytes,9} B");
    }
}
Console.WriteLine($"Digest: {Hash(transcript.ToString())}");

static Result Direct(AllocationProblem problem, long[] bound, Setting setting)
{
    var work = new Budget(problem, bound, setting.Limit);
    var best = Node.Root(work);
    return setting.IsDepthFirst ? DirectDepthFirst(best, work) : DirectBeam(best, work, setting.Width);
}

static Result DirectBeam(Node best, Budget work, int width)
{
    List<Node> frontier = [best];
    var next = new List<Node>();
    while (frontier.Count > 0 && work.Visits < work.Limit)
    {
        foreach (var parent in frontier)
        {
            if (work.Visits >= work.Limit)
                break;
            foreach (var child in parent.GetBranches())
                if (Visit(child, ref best))
                    next.Add(child);
        }
        if (work.Visits >= work.Limit)
            break;
        frontier.Clear();
        frontier.AddRange(next.OrderBy(node => node.Rank).Take(width));
        next.Clear();
    }
    return Result.From(best, work);
}

static Result DirectDepthFirst(Node best, Budget work)
{
    var pending = new Stack<Node>();
    var siblings = new List<Node>();
    pending.Push(best);
    while (work.Visits < work.Limit && pending.TryPop(out var parent))
    {
        siblings.AddRange(parent.GetBranches());
        for (var i = siblings.Count - 1; i >= 0; i--)
            if (Visit(siblings[i], ref best))
                pending.Push(siblings[i]);
        siblings.Clear();
    }
    return Result.From(best, work);
}

static bool Visit(Node child, ref Node best)
{
    var discard = child.UpperBound <= best.Score;
    if (child.Score > best.Score)
        best = child;
    return !discard;
}

static Result Library(AllocationProblem problem, long[] bound, Setting setting)
{
    var work = new Budget(problem, bound, setting.Limit);
    var root = Node.Root(work);
    var control = SearchControl<Node, Score>.Start(root).WithNodeLimit(setting.Limit);
    control.BestQuality = root.Quality;
    control.BestQualityState = root;
    if (setting.IsDepthFirst)
        Algorithms.DepthSearch(control, root, depth: 0, backtracks: 0, filterWidth: int.MaxValue,
            depthLimit: int.MaxValue, backtrackLimit: long.MaxValue);
    else
        control.BeamSearch(beamWidth: setting.Width, rank: node => node.Rank);
    if (control.VisitedNodes != work.Visits)
        throw new InvalidOperationException($"Expected {work.Visits} visits, saw {control.VisitedNodes}.");
    return Result.From(control.BestQualityState, work);
}

static string VerifyPair(AllocationProblem problem, long optimum, int cap, Result direct, Result library)
{
    var left = Verify(problem, optimum, cap, direct);
    var right = Verify(problem, optimum, cap, library);
    if (left != right)
        throw new InvalidOperationException($"Algorithms disagreed in {problem.Name}: {left} vs {right}.");
    return left;
}

static string Verify(AllocationProblem problem, long optimum, int cap, Result result)
{
    var loading = new int[problem.LoadingSlots.Length];
    var used = new bool[problem.Ships];
    var score = 0L;
    var assigned = 0;
    var receipt = new StringBuilder();
    for (var state = result.Best; state.Parent is not null; state = state.Parent)
    {
        if (state.Chosen is not { } route)
            continue;
        var load = problem.Loads[state.Depth - 1];
        if (used[route.Ship] || ++loading[load.Depot] > problem.LoadingSlots[load.Depot] || !load.Routes.Contains(route))
            throw new InvalidOperationException($"Invalid assignment in {problem.Name}.");
        used[route.Ship] = true;
        assigned++;
        score += load.Value(route);
        receipt.Append(load.Id).Append(':').Append(route.Ship).Append(',');
    }
    if (score != result.Best.Score || score > optimum || assigned != result.Best.Assigned || result.Visits > cap)
        throw new InvalidOperationException($"Invalid quality or budget in {problem.Name}.");
    return $"{score}|{assigned}|{result.Visits}|{result.RouteTests}|{result.Depth}|{Hash(receipt.ToString())}";
}

static void VerifyExactOracle()
{
    for (var seed = 0; seed < 20; seed++)
    {
        var problem = AllocationProblem.Small(seed);
        var loads = problem.Loads;
        var slots = (int[])problem.LoadingSlots.Clone();
        var expected = BruteForce(0, 0);
        if (Exact(problem) != expected)
            throw new InvalidOperationException($"Exact reference disagrees with brute force for seed {seed}.");

        long BruteForce(int depth, ulong ships)
        {
            if (depth == loads.Length)
                return 0;
            var best = BruteForce(depth + 1, ships);
            var load = loads[depth];
            if (slots[load.Depot] == 0)
                return best;
            slots[load.Depot]--;
            foreach (var route in load.Routes)
            {
                var ship = 1UL << route.Ship;
                if ((ships & ship) == 0)
                    best = Math.Max(best, load.Value(route) + BruteForce(depth + 1, ships | ship));
            }
            slots[load.Depot]++;
            return best;
        }
    }
}

static long Exact(AllocationProblem problem) => AllocationOracle.FindBest(problem.Ships, problem.LoadingSlots,
    problem.Loads.Select(load => load.Depot).ToArray(),
    problem.Loads.Select(load => load.Routes.Select(route => (route.Ship, load.Value(route))).ToArray()).ToArray());

static long Service(long score) => (score + AllocationProblem.ServiceScale - 1) / AllocationProblem.ServiceScale;
static long Travel(long score) => Service(score) * AllocationProblem.ServiceScale - score;
static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

static (double Milliseconds, long Bytes) Measure(Func<Result> run)
{
    const int warmups = 3;
    const int samples = 9;
    for (var i = 0; i < warmups; i++)
        run();
    var timings = new double[samples];
    long bytes = 0;
    for (var i = 0; i < timings.Length; i++)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        run();
        timings[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        bytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
    }
    Array.Sort(timings);
    return (timings[samples / 2], bytes / samples);
}

internal readonly record struct Result(Node Best, int Visits, int RouteTests, int Depth)
{
    public static Result From(Node best, Budget work) => new(best, work.Visits, work.RouteTests, work.Deepest);
}

internal readonly record struct Setting(int Width, int Limit)
{
    public bool IsDepthFirst => Width == 0;
    public string Name => IsDepthFirst ? "DFS" : $"beam-{Width}";
}

internal readonly record struct Score(long Value) : IQuality<Score>
{
    public bool IsBetter(Score other) => Value > other.Value;
    public int CompareTo(Score other) => other.Value.CompareTo(Value);
}

internal sealed class Budget(AllocationProblem problem, long[] remaining, int limit)
{
    public AllocationProblem Problem { get; } = problem;
    public long[] Remaining { get; } = remaining;
    public int Limit { get; } = limit;
    public int Visits { get; set; }
    public int RouteTests { get; set; }
    public int Deepest { get; set; }
}

internal sealed class Node : IState<Node, Score>
{
    private readonly Budget _work;
    private readonly ulong[] _usedShips;
    private readonly int[] _usedSlots;
    public long Score { get; }
    public int Assigned { get; }
    public int Depth { get; }
    public Node? Parent { get; }
    public Route? Chosen { get; }
    public long UpperBound => Score + _work.Remaining[Depth];
    public float Rank => -(float)((Score + AllocationProblem.ServiceScale - 1) / AllocationProblem.ServiceScale);
    public bool IsTerminal => Depth == _work.Problem.Loads.Length;
    public Score Bound => new(UpperBound);
    public Score? Quality => new Score(Score);

    private Node(Budget work, ulong[] usedShips, int[] usedSlots, long score,
        int assigned = 0, Node? parent = null, Route? chosen = null)
    {
        _work = work;
        _usedShips = usedShips;
        _usedSlots = usedSlots;
        Score = score;
        Assigned = assigned;
        Parent = parent;
        Chosen = chosen;
        Depth = parent is null ? 0 : parent.Depth + 1;
    }

    public static Node Root(Budget work) => new(work,
        new ulong[(work.Problem.Ships + 63) / 64], new int[work.Problem.LoadingSlots.Length], 0);

    public object Clone() => this;

    public IEnumerable<Node> GetBranches()
    {
        if (IsTerminal || _work.Visits >= _work.Limit)
            yield break;
        var load = _work.Problem.Loads[Depth];
        if (_usedSlots[load.Depot] < _work.Problem.LoadingSlots[load.Depot])
        {
            foreach (var route in load.Routes)
            {
                if (_work.Visits >= _work.Limit)
                    yield break;
                _work.RouteTests++;
                var word = route.Ship / 64;
                var bit = 1UL << (route.Ship % 64);
                if ((_usedShips[word] & bit) != 0)
                    continue;
                var ships = (ulong[])_usedShips.Clone();
                ships[word] |= bit;
                var slots = (int[])_usedSlots.Clone();
                slots[load.Depot]++;
                CountBranch();
                yield return new(_work, ships, slots, Score + load.Value(route), Assigned + 1, this, route);
            }
        }
        if (_work.Visits < _work.Limit)
        {
            CountBranch();
            yield return new(_work, _usedShips, _usedSlots, Score, Assigned, this);
        }
    }

    private void CountBranch()
    {
        _work.Visits++;
        _work.Deepest = Math.Max(_work.Deepest, Depth + 1);
    }
}
