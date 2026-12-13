# TreesearchLib freighter allocation benchmark

[Library evaluation](faction-planning-library-evaluation.md) · [TASK-134](../task-list.md#task-134) · [Benchmark source](../../benchmarks/experiments/treesearch-freighter-allocation/Program.cs)

TreesearchLib and direct C# produced the same plans and performed the same
search work when given matching search policies and node caps. Traversal
order affected how much of the allocation each policy could cover before
the cap. The native implementations took less time and allocated less
memory in the game-scale workloads.

## Allocation model

One proposal wave assigns compatible freighters to indivisible loads.
Each freighter and load can appear in at most one assignment, and each
trip consumes one slot at its loading depot. The [fixture generator](../../benchmarks/experiments/treesearch-freighter-allocation/AllocationProblem.cs)
filters routes by ship readiness, pickup distance, cargo type, capacity,
and delivery deadline. It retains up to eight or ten routes per load,
ordered by travel time and ship ID. The synthetic distance model uses
zones on a ring. The largest wave represents a concentrated freight
allocation within the game's ship and facility envelopes.

The objective maximizes priority-weighted cargo units, then minimizes
total travel time. A feasible partial plan can be returned at any point
because any remaining load can be left unassigned. The exact reference
solves the same shortlisted graph by [min-cost flow](../../benchmarks/experiments/treesearch-freighter-allocation/AllocationOracle.cs).
It runs outside the compared node budgets and is checked against exhaustive
enumeration on small fixtures. Its optimum applies to the supplied routes
and the one-slot-per-trip rule.

| Wave | Freighters | Loads | Depots | Loading slots | Shortlisted routes | Exact service / travel |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Regional | 96 | 128 | 24 | 148 | 997 | 7,273 / 956 |
| Depot bottleneck | 384 | 512 | 48 | 164 | 3,902 | 18,168 / 1,533 |
| Wide | 1,024 | 1,360 | 96 | 702 | 13,564 | 64,471 / 6,657 |

## Matching the search budget

Both implementations use immutable branch state, the same load and route
order, the same incumbent and optimistic bound, and a cap on emitted child
nodes. This counts skips and pruned children, excludes the root, and
reports route checks separately. The beam rank uses weighted service with
stable ties. Depth-first uses the same reverse visitation of siblings
before descending.

The experiment uses [TreesearchLib 1.3.0](https://www.nuget.org/packages/TreesearchLib/1.3.0).
Its sequential beam checks the library node limit between parent
expansions. A parent can yield additional children after the nominal
limit. The shared branch generator enforces the cap before yielding each
child. The harness also checks that the library's visit count matches the
generator's count. [Pinned beam source](https://github.com/heal-research/TreesearchLib/blob/decb2960aeeb1e7ec0b702902080f65ca4518aff/src/TreesearchLib/Heuristics.cs#L53-L76)

## Quality under budget

Service below is priority-weighted cargo units. All entries are shared
results from both implementations at the same algorithm settings.

| Child node cap | Regional beam 16 / depth-first | Depot bottleneck beam 16 / depth-first | Wide beam 16 / depth-first |
| ---: | ---: | ---: | ---: |
| 512 | 1,168 / 6,803 | 1,084 / 12,311 | 916 / 9,028 |
| 4,096 | 6,373 / 6,817 | 6,196 / 17,811 | 4,640 / 60,640 |
| 32,768 | 6,932 / 6,817 | 17,807 / 17,811 | 39,339 / 60,640 |
| 131,072 | 6,932 / 6,828 | 17,807 / 17,811 | 60,640 / 60,640 |

At the 4,096-node cap, the width-one beam found 6,803, 17,811, and 60,640
service on the three waves. On the wide wave it used 4,075 nodes and
assigned 641 loads, within 5.9% of the exact service optimum. Depth-first
matched its service and travel scores at 4,096 nodes. The width-16 beam had only reached
26 of 1,360 load positions by that point. At a higher cap it reached the
end and matched width one's scores. The widest beam improved
service on the regional wave, from 6,803 to 6,932.

The two-load compatibility case shows where keeping alternatives matters.
Width one sends the closer heavy-capable ship on the light load, scoring
24. Width 16 and depth-first both choose the other ship for the light load
and preserve the heavy-capable ship for the heavy load, scoring the exact
optimum of 45.

## Work and repeatability

Each implementation replayed its assignments against the same capacity
and route constraints. All 31 fixture and search settings matched on
assignments, score, visited nodes, route checks, and deepest load
position. Four concurrent lanes with independent search controls
matched serial runs. Three independent processes produced the same
ordered digest.

| Wide wave, shared node cap | Child nodes | Route checks | Direct C# median | TreesearchLib median | Direct / library allocated |
| --- | ---: | ---: | ---: | ---: | ---: |
| Width 1, 4,096 | 4,075 | 8,735 | 0.55–0.56 ms | 0.64–0.67 ms | 2.40 / 2.76 MB |
| Width 16, 4,096 | 4,096 | 3,899 | 0.36–0.39 ms | 0.50–0.54 ms | 2.50 / 2.78 MB |
| Depth-first, 4,096 | 4,096 | 8,741 | 0.38–0.43 ms | 0.62–0.65 ms | 2.00 / 2.28 MB |
| Width 16, 131,072 | 64,953 | 139,560 | 7.15–7.29 ms | 9.92–10.57 ms | 32.22 / 37.61 MB |
| Depth-first, 131,072 | 131,072 | 167,315 | 9.65–9.99 ms | 27.64–27.88 ms | 27.41 / 43.11 MB |

Times are ranges of nine-sample process medians from warm serial searches
on macOS arm64 and .NET 10. The measurement excludes building the route
shortlist, running the exact reference, and correctness replay. The
allocation figures are transient bytes per search, measured on the
calling thread.

## Recommendation

TreesearchLib is deferred for the initial planner.

Keep direct C# as the reference for bounded one-trip allocation. For this
model, narrow search or depth-first gives a usable incumbent under a tight
cap. TreesearchLib replaces frontier management, while Galaxy Command still
provides resource claims, bounds, ranking, stable ordering, and hard budget
enforcement. The tested library policies offered the same quality as their
native counterparts with additional runtime and allocation. The exact
reference also gives this restricted model a specialized solver option.

The evidence covers sequential beam and depth-first on one proposal wave.
It leaves multi-leg scheduling, competition between committed proposals,
other TreesearchLib algorithms, live simulation throughput, and .NET 8
desktop integration open.

## Reproduce

Run from the repository root with the .NET 10 SDK.

```sh
benchmark=benchmarks/experiments/treesearch-freighter-allocation/TreesearchFreighterAllocation.csproj
dotnet build "$benchmark" --configuration Release
DOTNET_TieredCompilation=0 dotnet run --project "$benchmark" --configuration Release --no-build
```

The expected plan and work digest is
`32806F39965BE544F6D8254CC64DA1B07E9C53B0FA2ABBB3541E8B14092757B8`.
