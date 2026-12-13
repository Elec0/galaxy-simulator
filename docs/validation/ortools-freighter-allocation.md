# OR-Tools freighter allocation benchmark

[Library evaluation](faction-planning-library-evaluation.md) · [TASK-134](../task-list.md#task-134) · [Benchmark source](../../benchmarks/experiments/ortools-freighter-allocation/Program.cs)

OR-Tools and the direct C# reference found the same optimum on all four
shared allocation workloads. OR-Tools finished the largest workload in
about 12 ms. The C# reference took about 174 ms. Each solver repeated its
assignments for the same ordered graph, and the two solvers could select
different equally optimal assignments.

## Matching the problem

The benchmark uses the [same fixtures and route shortlist](treesearch-freighter-allocation.md#allocation-model)
as the TreesearchLib experiment, with the same ship, load, and depot
limits. The objective maximizes priority-weighted cargo units and then
minimizes total travel. Both solvers search for the exact optimum without
a node or wall-clock cutoff.

The existing [C# reference](../../benchmarks/experiments/treesearch-freighter-allocation/AllocationOracle.cs)
augments only when another assignment improves the objective. Its
benchmark entry point reads assignments from the final residual graph.
[OR-Tools 9.15.6755](https://www.nuget.org/packages/Google.OrTools/9.15.6755)
uses its C# min-cost flow wrapper. A zero-cost source-to-sink arc lets
unused ship supply bypass the assignment graph. Both models can leave a
load unassigned and expose the selected ship for each load. See
[OR-Tools minimum-cost flow](https://developers.google.com/optimization/flow/mincostflow).

## Quality and repeatability

| Workload | Assigned, either solver | Exact service | Travel | Loads with different ship assignments |
| --- | ---: | ---: | ---: | ---: |
| Compatibility trap | 2 | 45 | 12 | 0 |
| Regional, 96 freighters | 87 | 7,273 | 956 | 20 |
| Depot bottleneck, 384 freighters | 164 | 18,168 | 1,533 | 87 |
| Wide, 1,024 freighters | 679 | 64,471 | 6,657 | 324 |

The replay checks route eligibility, ship reuse, depot capacity, and both
parts of the objective. On small instances, both solvers also match
exhaustive enumeration. Each solver's assignment digests match across
warm serial runs, four concurrent lanes with independent solvers, and
three independent processes on the same host.

Reversing load and route insertion order preserves the objective on all
four fixtures. It changes 139 direct and 316 OR-Tools load assignments in
the wide case. The changed count includes any load with a different
assigned ship or a different assigned status, after mapping back to
the original load IDs. These measurements used each solver's own tie
selection.

## Accepted tie-break

First maximize priority-weighted cargo and then minimize total travel.
With both optimum totals fixed, consider loads in ascending stable
load-ID order. For each load, consider eligible freighters in ascending
stable ship-ID order, followed by leaving the load unassigned. Fix the
first choice that still permits the entire plan to reach both optimum
totals with the earlier choices fixed. This defines one assignment for
any equivalent input graph.

The rule applies to the whole plan. For example, a lower-ID ship can
serve the current load while still being the only ship that can serve a
later load. If using it now would reduce service or increase total
travel, the rule skips it for the current load. An already accepted
commitment affects feasibility through the input constraints.

The original solver comparison below excludes this rule. The
[tie-break benchmark](#tie-break-benchmark) measures its cost separately.

[TASK-135](../task-list.md#task-135) owns desktop verification. On Windows
and macOS, replay the same fixture inputs using the pinned solver and
.NET 8. Verify feasibility, both optimum totals, and the ordered
load-to-ship assignment digest, including unassigned loads. Vary input
insertion order, process, and worker count. Repeat the checks through
the Godot exports to verify native library loading and on dependency
upgrades to detect changes to the result.

## Runtime

The timed section builds the solver graph from the prepared shortlist,
finds an optimum, and extracts assignments. It excludes package and
process startup, route discovery, and correctness replay. Each process
measures 11 warm samples with alternating solver order. The platform is
macOS arm64 with .NET 10.0.10.

| Workload | Direct C# median | OR-Tools median | Runtime comparison |
| --- | ---: | ---: | ---: |
| Compatibility trap | 0.4–0.6 µs | 2.0–2.7 µs | C# about 5× faster |
| Regional | 1.86–1.94 ms | 0.64–0.69 ms | OR-Tools 2.74–2.89× faster |
| Depot bottleneck | 14.68–15.02 ms | 3.31–3.41 ms | OR-Tools 4.33–4.44× faster |
| Wide | 173.66–174.48 ms | 11.71–11.85 ms | OR-Tools 14.65–14.88× faster |

The ranges are medians from three independent processes. The solver
wrapper's fixed overhead matters most on the two-load trap.

## Tie-break benchmark

The [benchmark implementation](../../benchmarks/experiments/ortools-freighter-allocation/CanonicalAllocation.cs)
constructs a residual graph from an existing optimum. It fixes each load
by finding a zero reduced-cost exchange that moves it to the lowest
available ship while preserving earlier choices. The difference between
two optima decomposes into residual cycles with zero reduced cost, so a
return path identifies exactly when a lower ship ID can preserve the
optimum. This needs one initial optimum and no additional OR-Tools solves
in the timed tie-break. [Minimum-cost flow optimality](https://courses.csail.mit.edu/6.854/21/Notes/n10-mincostflow.html)

The [exhaustive reference](../../benchmarks/experiments/ortools-freighter-allocation/TieBreakOracle.cs)
matched the full assignment from either an OR-Tools or a C# optimum on
391 small cases. Those include ship swaps, a three-ship exchange, depot
contention, and equal optima with different numbers of assigned ships.
An independent reference that fixes one load at a time and re-solves the
remaining graph also matched the 96-ship result.

All four shared workloads preserved both original optimum totals. They
returned the same canonical assignments from both solver seeds and after
reversing load and route order. Four concurrent lanes and three independent
processes matched the canonical plan digest. The 1,024-ship wave changed
328 load assignments from the raw OR-Tools optimum. Its tie-break used
23 potential passes, 925 path searches, and 183 exchanges.

The timing compares raw OR-Tools, the tie-break alone on a prepared
optimum, and the full solve with the tie-break. Each process interleaves
21 warm samples on macOS arm64 with .NET 10. The paired overhead is the
median of the differences between consecutive full and raw measurements.
The original OR-Tools comparison and this benchmark were measured in
separate runs. Use the raw timings from this run to assess overhead.

| Workload | Raw OR-Tools median | Tie-break alone median | Full solve median |
| --- | ---: | ---: | ---: |
| Compatibility trap, 2 ships | 4.4–4.6 µs | 0.7 µs | 5.2–5.6 µs |
| Regional, 96 ships | 1.43–1.91 ms | 0.177–0.189 ms | 1.69–2.28 ms |
| Depot bottleneck, 384 ships | 7.57–9.30 ms | 1.00–1.37 ms | 8.58–10.57 ms |
| Wide, 1,024 ships | 31.54–32.17 ms | 4.81–5.70 ms | 36.86–37.40 ms |

The ranges are medians across the three processes. For the wide wave the
paired overhead was 4.37–5.56 ms, approximately 14–18% of the raw solve.

## Adoption status

OR-Tools is the leading candidate for exact one-trip allocation at game
scale. Keep the C# implementation as a reference for quality and
repeatability. The accepted tie-break has a standalone implementation
and benchmark.
The experiment exercised the native OR-Tools package in a standalone
project. .NET 8 and Godot desktop exports, live simulation throughput,
multi-leg scheduling, and cross-platform assignment identity remain
unverified. Cross-platform replay and Godot export checks are low-priority
follow-up work under [TASK-135](../task-list.md#task-135), pending access to
a Windows test machine.

## Reproduce

Run from the repository root with the .NET 10 SDK.

```sh
benchmark=benchmarks/experiments/ortools-freighter-allocation/OrToolsFreighterAllocation.csproj
dotnet build "$benchmark" --configuration Release
DOTNET_TieredCompilation=0 dotnet run --project "$benchmark" --configuration Release --no-build
DOTNET_TieredCompilation=0 dotnet run --project "$benchmark" --configuration Release --no-build -- tie-break
```

The expected objective and assignment digest is
`2CCA84BB1BC8AA0F978F6F01596EE5B5C1134BA6E2B204FCA4B461E6F95AFE8E`.
The canonical tie-break mode has digest
`09B7C5DB33867EF90D925B02006D1C04F684AA6BA06C2B1C46AC396522EF4B7F`.
