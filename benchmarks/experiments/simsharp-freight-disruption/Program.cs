using System.Globalization;
using System.Security.Cryptography;
using System.Text;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
ScenarioCheck[] checks =
[
    new(new("No disruption", null, null, null),
        new([new(1, 30, 30, 40), new(2, 30, 30, 40)], 8, 0, 0, 0, 0), 0),
    new(new("Staged recovery", 20, 50, 90),
        new([new(1, 30, 50, 60), new(2, 30, 90, 100)], 8, 0, 0, 0, 2), 80),
    new(new("First release only", 20, 50, null),
        new([new(1, 30, 50, 60), new(2, 30, null, null)], 4, 4, 4, 0, 2), 100),
    new(new("Space stays blocked", 20, null, null),
        new([new(1, 30, null, null), new(2, 30, null, null)], 0, 8, 8, 0, 2), 160),
    new(new("Mid-unload snapshot", 20, 50, 90, Through: 55),
        new([new(1, 30, 50, null), new(2, 30, null, null)], 0, 4, 8, 4, 2), 45)
];
var transcript = new StringBuilder();
foreach (var check in checks)
{
    var native = NativeFreight.Run(check.Scenario);
    var simulated = SimSharpFreight.Run(check.Scenario);
    var expected = Describe(check.Expected);
    if (Describe(native) != expected || Describe(simulated.Freight) != expected)
        throw new InvalidOperationException(
            $"{check.Scenario.Name}: expected {expected}; native {Describe(native)}; SimSharp {Describe(simulated.Freight)}.");

    var nativeQueueArea = native.Shipments.Sum(ship => (ship.BeginUnload ?? check.Scenario.Through) - ship.Arrival);
    if (nativeQueueArea != check.QueueArea || Math.Abs(simulated.QueueArea - check.QueueArea) > 0.001)
        throw new InvalidOperationException($"{check.Scenario.Name}: wrong time-weighted wait.");
    transcript.AppendLine(CultureInfo.InvariantCulture,
        $"{check.Scenario.Name}: {expected}; waiting area {nativeQueueArea} ship-ms.");
}

var staged = checks.Single(check => check.Scenario.Name == "Staged recovery").Scenario;
var reversed = SimSharpFreight.Run(staged, reverseStarts: true);
if (reversed.Freight.Shipments[0].BeginUnload != 90 || reversed.Freight.Shipments[1].BeginUnload != 50)
    throw new InvalidOperationException("Expected simultaneous SimSharp arrivals to queue in process start order.");
transcript.AppendLine("Reversed SimSharp process starts: " + Describe(reversed.Freight));
Console.Write(transcript);
var digest = SHA256.HashData(Encoding.UTF8.GetBytes(transcript.ToString().ReplaceLineEndings("\n")));
Console.WriteLine($"Digest: {Convert.ToHexString(digest)}");

static string Describe(FreightResult result)
{
    var shipments = string.Join(", ", result.Shipments.Select(ship =>
        $"#{ship.Ship} arrival {ship.Arrival}, unload {ship.BeginUnload?.ToString(CultureInfo.InvariantCulture) ?? "-"}, " +
        $"complete {ship.Completion?.ToString(CultureInfo.InvariantCulture) ?? "-"}"));
    return $"{shipments}; delivered {result.Delivered}, cargo aboard {result.CargoAboard}, " +
        $"blocking units {result.BlockingUnits}, reserved space {result.ReservedCapacity}, peak waiting {result.PeakWaiting}";
}

internal sealed record ScenarioCheck(FreightScenario Scenario, FreightResult Expected, int QueueArea);
