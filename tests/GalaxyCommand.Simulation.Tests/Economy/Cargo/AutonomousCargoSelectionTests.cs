using GalaxyCommand.Content;
using GalaxyCommand.Simulation;

namespace GalaxyCommand.Simulation.Tests;

public sealed class AutonomousCargoSelectionTests
{
    [Fact]
    public void PageRanksRecoverableWholeUnitsAfterRoundingTimeAndBreaksTiesByIdentity()
    {
        CargoObjectView[] covered = [Cargo(7, 10, 4), Cargo(1, 3, 3), Cargo(4, 9), Cargo(5, 1), Cargo(9, 1, 11)];
        var approach = new Dictionary<ulong, SimulationDuration>
        {
            [7] = new(9_001),
            [1] = new(19_001),
            [4] = new(9_000),
            [5] = SimulationDuration.Zero,
        };

        AutonomousCargoSelectionPage page = AutonomousCargoSelection.EvaluatePage(
            covered, 0, new(10), cargo => approach[cargo.EntityId.Value], Policy());

        Assert.Equal([(4UL, 8UL), (1UL, 6UL), (7UL, 6UL)],
            page.Candidates.Select(candidate => (candidate.Cargo.EntityId.Value, candidate.NetValue)));
        Assert.Null(page.NextOffset);
    }

    [Fact]
    public void PageResumesAtTheFirstUnscreenedCargoWhenTheCheapBudgetRunsOut()
    {
        CargoObjectView[] covered = Enumerable.Range(1, 32).Select(id => Cargo((ulong)id, 1, 10))
            .Append(Cargo(33, 5)).ToArray();

        AutonomousCargoSelectionPage first = AutonomousCargoSelection.EvaluatePage(
            covered, 0, new(5), _ => throw new InvalidOperationException("No fitting cargo in the first page."), Policy());
        AutonomousCargoSelectionPage second = AutonomousCargoSelection.EvaluatePage(
            covered, first.NextOffset ?? throw new InvalidOperationException("Search ended early."), new(5),
            _ => SimulationDuration.Zero, Policy());

        Assert.Equal(32, first.NextOffset);
        Assert.Empty(first.Candidates);
        Assert.Equal(new EntityId(33), Assert.Single(second.Candidates).Cargo.EntityId);
        Assert.Null(second.NextOffset);
    }

    [Fact]
    public void PageResumesAtTheFirstUnevaluatedCargoWhenTheFeasibilityBudgetRunsOut()
    {
        CargoObjectView[] covered = Enumerable.Range(1, 6).Select(id => Cargo((ulong)id, 5)).ToArray();
        var evaluated = new List<EntityId>();
        SimulationDuration? Evaluate(CargoObjectView cargo)
        {
            evaluated.Add(cargo.EntityId);
            return cargo.EntityId == new EntityId(1) ? null : SimulationDuration.Zero;
        }

        AutonomousCargoSelectionPage first = AutonomousCargoSelection.EvaluatePage(covered, 0, new(5), Evaluate, Policy());
        AutonomousCargoSelectionPage second = AutonomousCargoSelection.EvaluatePage(
            covered, first.NextOffset ?? throw new InvalidOperationException("Search ended early."), new(5), Evaluate, Policy());

        Assert.Equal(4, first.NextOffset);
        Assert.Equal([2UL, 3UL, 4UL], first.Candidates.Select(candidate => candidate.Cargo.EntityId.Value));
        Assert.Equal([5UL, 6UL], second.Candidates.Select(candidate => candidate.Cargo.EntityId.Value));
        Assert.Equal([1UL, 2UL, 3UL, 4UL, 5UL, 6UL], evaluated.Select(id => id.Value));
        Assert.Null(second.NextOffset);
    }

    [Fact]
    public void PageUsesWideTimeArithmeticAndExistingCollectionStorageCost()
    {
        AutonomousCargoSelectionPage wide = AutonomousCargoSelection.EvaluatePage(
            [Cargo(1, ulong.MaxValue)], 0, new(ulong.MaxValue), _ => new(ulong.MaxValue), Policy(ulong.MaxValue));
        UInt128 combinedTime = (UInt128)ulong.MaxValue * 2;
        ulong penalty = (ulong)((combinedTime + 9_999) / 10_000);
        Assert.Equal(ulong.MaxValue - penalty, Assert.Single(wide.Candidates).NetValue);

        AutonomousCargoSelectionPage partial = AutonomousCargoSelection.EvaluatePage(
            [Cargo(2, 100)], 0, new(4), _ => SimulationDuration.Zero, Policy(1_000, 20_000));
        Assert.Equal(2UL, Assert.Single(partial.Candidates).NetValue);
    }

    private static CargoObjectView Cargo(ulong id, ulong quantity, ulong unitStorage = 1) => new(
        new(id), GameSessionTestFixture.Position(0, 0), QualifiedContentKey.Create("test.cargo", "material", "metal"),
        PhysicalHoldingKind.Fungible, new(quantity), new(unitStorage), new(quantity * unitStorage), null, null);

    private static CargoDispositionPolicy Policy(ulong minimum = 1_000, ulong? maximum = null) => new(
        QualifiedContentKey.Create("test.cargo", "cargo-policy", "selection"), 1, 1, 1, 1,
        Enum.GetValues<CargoLossCause>().Select(cause =>
            new KeyValuePair<CargoLossCause, CargoRecoveryFraction>(cause, new(1, 1))),
        1, 0, new(1), new(minimum), new(maximum ?? minimum), new(100));
}
