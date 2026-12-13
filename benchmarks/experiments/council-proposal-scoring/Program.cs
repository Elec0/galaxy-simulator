using System.Globalization;
using System.Security.Cryptography;
using System.Text;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Profile[] profiles =
[
    new("Military", Interest.Patrol, "patrol", effect => effect.Patrol, "reserve", effect => effect.Reserve, 3),
    new("Industry", Interest.Builds, "build delay avoided", effect => effect.Builds, "reserve", effect => effect.Reserve, 2),
    new("Logistics", Interest.Reserve, "reserve", effect => effect.Reserve, "patrol", effect => effect.Patrol, 2)
];

var transcript = new StringBuilder();
foreach (var dispute in CreateDisputes())
{
    transcript.AppendLine(dispute.Name);
    for (var i = 0; i < profiles.Length; i++)
    {
        var profile = profiles[i];
        var evidence = dispute.Proposals.Select(proposal => Evaluate(profile, proposal)).ToArray();
        var baseline = OrderBaseline(evidence);
        var utility = OrderUtility(evidence);
        Require(dispute.Direct[i], baseline, dispute.Name, profile.Name);
        Require(dispute.Utility[i], utility, dispute.Name, profile.Name);

        var reversed = evidence.Reverse().ToArray();
        if (!baseline.SequenceEqual(OrderBaseline(reversed)) || !utility.SequenceEqual(OrderUtility(reversed)))
            throw new InvalidOperationException($"Proposal order affected {dispute.Name}/{profile.Name}.");

        transcript.AppendLine("  " + profile.Name);
        foreach (var scored in evidence.OrderBy(score => score.Proposal.Id))
            transcript.AppendLine("    " + FormatScore(scored, utility.FirstOrDefault(), evidence));
        transcript.AppendLine("    Direct C# -> " + Explain(baseline, profile, weighted: false));
        transcript.AppendLine("    Rank + utility -> " + Explain(utility, profile, weighted: true));
    }
}

var supportCase = CreateDisputes().Single(dispute => dispute.Name == "Depot supports patrol");
transcript.AppendLine("Military's depot-support sensitivity, changing only the reserve weight");
foreach (var multiplier in new[] { 0, 1, 3 })
{
    var military = profiles[0] with { SupportWeight = multiplier };
    var scored = supportCase.Proposals.Select(proposal => Evaluate(military, proposal)).ToArray();
    var chosen = OrderUtility(scored);
    Require(multiplier == 0 ? 10 : 30, chosen, supportCase.Name, military.Name);
    transcript.AppendLine(CultureInfo.InvariantCulture,
        $"  reserve weight {multiplier} -> {Explain(chosen, military, weighted: true)}");
}
Console.Write(transcript);
// A stable line separator keeps the benchmark transcript hash independent of the host OS.
var digestInput = transcript.ToString().ReplaceLineEndings("\n");
Console.WriteLine($"Digest: {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(digestInput)))}");

static Dispute[] CreateDisputes()
{
    var patrol = new Proposal(10, "Patrol resupply", new(12, 0, 2), 5);
    var builds = new Proposal(20, "Shipyard delivery", new(0, 14, 0), 6, Interest.Builds);
    var depot = new Proposal(30, "Depot replenishment", new(3, 3, 10), 4);
    var patrolDepot = depot with { Effects = depot.Effects with { Patrol = 11 } };

    return
    [
        new("Routine dispute", [patrol, builds, depot], [10, 20, 30], [10, 20, 30]),
        new("Depot supports patrol", [patrol, builds, patrolDepot], [10, 20, 30], [30, 20, 30]),
        new("Essential patrol at risk", [patrol with { Protects = Interest.Patrol }, builds, patrolDepot],
            [10, 20, 30], [10, 20, 30]),
        new("Shipyard route closed", [patrol, builds with { Veto = "misses the build delivery deadline" }, depot],
            [10, 30, 30], [10, 30, 30]),
        new("Equal patrol and depot outcomes for Logistics",
            [patrol with { Effects = new(3, 0, 10), Transit = 4 }, builds, depot],
            [10, 20, 10], [10, 20, 10]),
        new("No route available",
            [patrol with { Veto = "has no departure capacity" }, builds with { Veto = "misses the build delivery deadline" },
                depot with { Veto = "cannot unload at the depot" }],
            [null, null, null], [null, null, null])
    ];
}

// Both policies start with the same protection rank and explicit effect values. The utility weights belong to the fixture.
static Score Evaluate(Profile profile, Proposal proposal)
{
    var rank = proposal.Protects == profile.Interest ? 1 : 0;
    var primary = profile.Primary(proposal.Effects);
    var support = profile.Support(proposal.Effects);
    return new(proposal, rank, primary, support, 4 * primary, profile.SupportWeight * support, 10 - proposal.Transit);
}

static Score[] OrderBaseline(IEnumerable<Score> scores) => scores
    .Where(score => score.Proposal.Veto is null)
    .OrderByDescending(score => score.Rank)
    .ThenByDescending(score => score.Primary)
    .ThenByDescending(score => score.Support)
    .ThenBy(score => score.Proposal.Transit)
    .ThenBy(score => score.Proposal.Id)
    .ToArray();

static Score[] OrderUtility(IEnumerable<Score> scores) => scores
    .Where(score => score.Proposal.Veto is null)
    .OrderByDescending(score => score.Rank)
    .ThenByDescending(score => score.Utility)
    .ThenBy(score => score.Proposal.Id)
    .ToArray();

// The percentages illustrate weighted choice within the highest rank using only this experiment's scores.
static string FormatScore(Score score, Score? winner, Score[] evidence)
{
    var proposal = score.Proposal;
    if (proposal.Veto is { } veto)
        return $"{proposal.Name}: veto because it {veto}.";
    var poolWeight = evidence.Where(option => option.Proposal.Veto is null && option.Rank == winner?.Rank)
        .Sum(option => option.Utility);
    var probability = score.Rank == winner?.Rank && poolWeight > 0 ? (double)score.Utility / poolWeight : 0;
    return $"{proposal.Name}: rank {score.Rank}, direct ({score.Primary}, {score.Support}, {proposal.Transit} h transit), " +
        $"utility {score.PrimaryPoints}+{score.SupportPoints}+{score.TransitPoints}={score.Utility}, " +
        $"illustrative weighted share {probability:P1}.";
}

// Report the first rule that separated the winner from the next eligible proposal.
static string Explain(Score[] ordered, Profile profile, bool weighted)
{
    if (ordered.Length == 0)
        return "No recommendation because all proposals are ineligible.";
    var winner = ordered[0];
    if (ordered.Length == 1)
        return $"{winner.Proposal.Name} because it is the only eligible proposal.";
    var next = ordered[1];
    var reason = (weighted, winner, next) switch
    {
        (_, var a, var b) when a.Rank != b.Rank =>
            $"it meets {profile.Name}'s protected objective at rank {a.Rank} versus {b.Rank}",
        (true, var a, var b) when a.Utility != b.Utility =>
            $"its utility is {a.Utility} versus {b.Utility} ({a.PrimaryPoints} {profile.PrimaryName}, " +
            $"{a.SupportPoints} {profile.SupportName}, {a.TransitPoints} transit points)",
        (false, var a, var b) when a.Primary != b.Primary =>
            $"its {profile.PrimaryName} effect is {a.Primary} hours versus {b.Primary}",
        (false, var a, var b) when a.Support != b.Support =>
            $"its {profile.SupportName} effect is {a.Support} hours versus {b.Support}",
        (false, var a, var b) when a.Proposal.Transit != b.Proposal.Transit =>
            $"its transit is {a.Proposal.Transit} hours versus {b.Proposal.Transit}",
        _ => $"stable ID {winner.Proposal.Id} precedes {next.Proposal.Id} after equal scores"
    };
    return $"{winner.Proposal.Name} over {next.Proposal.Name} because {reason}.";
}

static void Require(int? expected, Score[] result, string dispute, string profile)
{
    if (result.FirstOrDefault()?.Proposal.Id != expected)
        throw new InvalidOperationException($"Unexpected recommendation in {dispute}/{profile}.");
}

internal enum Interest { None, Patrol, Builds, Reserve }
internal readonly record struct Effects(int Patrol, int Builds, int Reserve);
internal sealed record Proposal(int Id, string Name, Effects Effects, int Transit,
    Interest Protects = Interest.None, string? Veto = null);
internal sealed record Dispute(string Name, Proposal[] Proposals, int?[] Direct, int?[] Utility);
internal sealed record Profile(string Name, Interest Interest, string PrimaryName, Func<Effects, int> Primary,
    string SupportName, Func<Effects, int> Support, int SupportWeight);
internal sealed record Score(Proposal Proposal, int Rank, int Primary, int Support, int PrimaryPoints,
    int SupportPoints, int TransitPoints)
{
    public int Utility => PrimaryPoints + SupportPoints + TransitPoints;
}
