# Faction planning library evaluation

[Documentation index](../README.md) · [TASK-134](../task-list.md#task-134) · [Planning architecture](../systems/autonomous-ship-work-selection.md#planning-architecture)

The evaluation asks whether a library can generate or improve a faction
planner's proposal while Galaxy Command owns the council decision, the
one-round limit, and authoritative commit. It also considers tools that
could help assess plans offline. The candidates address different problems
and should be compared against a reference for the job they would perform.

## Candidate status

| Candidate | Evaluation role | Finding or question |
| --- | --- | --- |
| [Fluid HTN](https://github.com/ptrefall/fluid-hierarchical-task-network) | Generate an ordered plan from authored alternatives. | Deferred for the initial planner. The [scale results](fluid-htn-scale-evaluation.md#implication-for-adoption) record the decision and when to revisit it. |
| [TreesearchLib](https://github.com/heal-research/TreesearchLib#algorithms) | Search alternative allocations during a targeted revision. | Deferred for now. The [freighter allocation benchmark](treesearch-freighter-allocation.md) found identical quality and search work with matched C# policies, with lower runtime in C#. |
| [OR-Tools](https://developers.google.com/optimization/) | Compare constrained allocations across multiple ships and deliveries. | Leading candidate for one-trip allocation. The [freighter allocation benchmark](ortools-freighter-allocation.md) found equal optimum quality and lower runtime at scale. The [tie-break benchmark](ortools-freighter-allocation.md#tie-break-benchmark) measures canonical assignment overhead. Desktop verification is deferred to [TASK-135](../task-list.md#task-135). |
| [Gaia](https://github.com/TommyMalone/Gaia#design-choices) | Study proposal filtering and scoring. | Deferred. Use direct C# for proposal scoring after the [freighter dispute evaluation](gaia-council-scoring.md). |
| [SimSharp](https://github.com/heal-research/SimSharp) | Test how plans hold up against queues, delays, and capacity contention in an offline experiment. | Deferred. Use the existing simulation for freight testing after the [freight disruption experiment](simsharp-freight-disruption.md). |
| [OpenRA](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/mods/ra/rules/ai.yaml) | Architecture reference for specialized planners. | The [source review](openra-planner-organization.md) identifies narrow requests, shared read views, and work scheduling patterns for the council to consider. |

## Fluid HTN Logistics revision benchmark

The [standalone benchmark](../../benchmarks/experiments/fluid-htn-logistics/Program.cs)
models one request to serve two commitments. The planner reads an immutable
freighter snapshot with capacity, readiness, and operating cost. Each
alternative must deliver four units to patrol and six to industry before
their deadlines. The authored methods are one direct delivery covering both
stops, two sequential deliveries using the same freighter, and two parallel
deliveries using different freighters. Cost is busy minutes multiplied by
the assigned freighters' operating rates. The fixture treats the two
dispatch steps of a parallel plan as independent trips.

The deterministic reference examines the same alternatives and minimizes
cost, using the declared candidate order for ties. Native first-fit uses
that order and stops at the first feasible alternative. Fluid HTN expresses
the same order as a selector of guarded sequences and returns dispatch
steps through `Domain.FindPlan`. Both first-fit paths use the same
candidate checks as the reference. The 128-candidate case applies the limit
before constructing the HTN domain and also evaluates the best result
within that prefix. Candidate generation still enumerates the whole fixture
and is measured separately.

| Case | Fluid HTN and native first-fit | Full reference | Candidate checks, first-fit / reference |
| --- | --- | --- | ---: |
| Direct is cheapest | Direct, cost 36 | Direct, cost 36 | 1 / 6 |
| Direct cannot carry both loads | Sequential split, cost 30 | Sequential split, cost 30 | 3 / 6 |
| Sequential split is cheaper | Direct, cost 54 | Sequential split, cost 45 | 1 / 6 |
| Parallel split is cheaper | Direct, cost 52 | Parallel split, cost 36 | 1 / 6 |
| Equal-cost freighters | First direct option, cost 20 | First direct option, cost 20 | 1 / 6 |
| A deadline rules out the split | No feasible plan | No feasible plan | 2 / 2 |
| 32 freighters, early cutoff | No plan in the first 128 candidates | Parallel split, cost 30 | 128 / 1,056 |
| 32 freighters, full candidate set | Parallel split, cost 30 | Parallel split, cost 30 | 1,025 / 1,056 |
| 32 freighters, infeasible | No feasible plan | No feasible plan | 1,056 / 1,056 |

Fluid HTN matched native first-fit's steps, cost, and candidate-check count
in every fixture. Method ordering accounted for the 20% and 44% cost gaps
in the two cheaper-split cases. The best plan in the capped case appeared
at candidate 1,025, so even exhaustive ranking of the 128 supplied
candidates could find no plan. Callers need to distinguish a limited
search with no result from a fully checked infeasible request.

The ordered results and candidate-check counts matched across repeated
serial runs, four concurrent lanes with a separate domain and fresh
contexts in each lane, and three independent processes. The digest excludes
timing and allocation. The pinned Fluid HTN selector and sequence reuse
mutable queues, so the concurrent runs used separate domains.

On macOS arm64 with .NET 10.0.10, the uncapped late-feasible case took about
20–21 µs for warm Fluid HTN decomposition, 2.2–2.3 µs for native first-fit,
and 2.2–2.3 µs for the full reference. Timing is the median of seven
warmed batches per process. The warm HTN call allocated 600 bytes. Both
native searches allocated zero bytes after candidates were built.
Constructing the HTN domain for 1,056 candidates took about 0.37 ms and
allocated about 770 KiB beyond the shared candidate list. The synthetic
checks are cheap, so these measurements characterize this model's overhead
and do not estimate total simulation time.

For this workload, direct C# can perform the same first-fit search or rank
the options with less runtime and allocation. The benchmark leaves open
whether Fluid HTN reduces the work of authoring genuinely hierarchical
plans with dependent steps. The benchmark compiled pinned upstream source
in an isolated project. Live simulation commits and .NET 8 desktop
packaging remain unverified.

### Reproducing the benchmark

From the repository root with the .NET 10 SDK, use
[Fluid HTN revision `c2b9fb7`](https://github.com/ptrefall/fluid-hierarchical-task-network/tree/c2b9fb718021404b48f91aa4c6a53e8746627f9e).

```sh
fluid_checkout=$(mktemp -d)
git clone https://github.com/ptrefall/fluid-hierarchical-task-network.git "$fluid_checkout"
git -C "$fluid_checkout" checkout --detach c2b9fb718021404b48f91aa4c6a53e8746627f9e
benchmark=benchmarks/experiments/fluid-htn-logistics/FluidHtnLogistics.csproj
dotnet build "$benchmark" --configuration Release "-p:FluidHtnSource=$fluid_checkout"
DOTNET_TieredCompilation=0 dotnet run --project "$benchmark" --configuration Release --no-build
```

The reference results are encoded in the fixtures. The expected output
digest is `7713DAEACFFC0A9D4E8E73527876A726B009DDEF9CB6F5DF42DC442809B3AF16`.

## Fluid HTN dependent-production benchmark

The [production fixture](../../benchmarks/experiments/fluid-htn-logistics/ProductionBenchmark.cs)
requests one kit. Its hull consumes a plate, its controls consume another
plate and a circuit, and integration consumes both completed components.
Materials can come from stock, fabrication, or purchase. A fixture variant
adds recycling as a source of plates. Fabrication and assembly contend for
one facility with committed reservations. Every candidate uses the same
immutable stock and calendar, recipe rules, and earliest-fit slot search.
The fixture fixes the component order and models one job at a time.

The nested HTN uses named kit, hull, and controls sequences and chooses each
material source locally. The expanded HTN supplies complete routes to a
single selector. Direct C# searches the same ordered stages and revisits
an earlier material choice if a later stage fails. Its first-feasible
variant follows the same route order as expanded HTN. Its ranked variant
checks all feasible routes within the fixture, minimizing cost and then
completion time with declared order as the tie-break. Every emitted plan
is replayed through the shared recipe and slot checks.

### Plan quality and work

| Fixture | Nested HTN | Expanded HTN and C# first-feasible | C# ranked |
| --- | --- | --- | --- |
| Stock available | Cost 0, finish 7 | Same | Same |
| Fabricate dependent materials | Cost 3, finish 15 | Same | Same |
| Late capacity conflict | No plan returned | Buy the second plate, cost 5, finish 7 | Same |
| Recycling disabled | Infeasible | Infeasible | Infeasible |
| Recycling enabled | Recycle the second plate, cost 0, finish 7 | Same | Same |
| Recycled plate is cheaper and faster | Fabricate the second plate, cost 1, finish 8 | Same | Recycle, cost 0, finish 7 |
| Assembly capacity unavailable | Infeasible | Infeasible | Infeasible |

In the late conflict, fabricating the second plate is locally feasible
but leaves insufficient facility time to integrate the kit. The pinned
Fluid HTN selector accepts the locally successful branch. When integration
then fails, the parent sequence rolls back and fails without reopening
that branch. Presenting complete routes lets Fluid HTN try the route that
buys a plate. It then returns the same ordered steps as C# first-feasible
in all seven fixtures.

| Late conflict, warm planning | Primitive checks | Facility window probes | Median time | Allocated per call |
| --- | ---: | ---: | ---: | ---: |
| C# first-feasible | 15 | 8 | 0.125–0.130 µs | 120 B |
| C# ranked | 48 | 27 | 0.333–0.351 µs | 120 B |
| Nested HTN, no plan returned | 7 | 4 | 1.38–1.41 µs | 1,616 B |
| Expanded HTN | 31 | 16 | 4.27–4.31 µs | 2,128 B |

Times are ranges of process medians on macOS arm64 with .NET 10.0.10.
Each median uses seven warmed batches and excludes model setup and
correctness replay. The counts show work in the shared rules. Expanded
HTN revisits prefixes across routes. C# reuses the projected prefix when
trying the next choice. Ordered plans, costs, finish slots, primitive
checks, and facility probes matched across repeated serial runs, four
concurrent lanes with separate HTN domains, and three independent processes.

### Authoring comparison

Nested HTN makes the component hierarchy explicit and supplies sequence,
selection, and rollback mechanics. C# describes six ordered stages and
uses one reusable depth-first search with value-state projections. Both
use the same recipe rules and plate sourcing list. Adding recycling
required one recipe and one list entry in either implementation, and both
plate users picked it up. Fluid HTN also needs an adapter between typed
production state and byte slots for speculative effects.

The nested model has 12 primitive branch placements, or 14 with recycling.
The expanded model generates 27 or 48 complete routes respectively,
containing 162 or 288 primitive placements. The author does not write each
route, but this equivalent-feasibility version needs the route generator
and its larger runtime model. In this fixture the hierarchy improves how
the goal reads while direct C# covers the tested fallback and cost
requirements with fewer mechanics to maintain.

This is a synthetic ordered production workload. The experiment does not
measure arbitrary dependency graphs, concurrent job scheduling, live
simulation integration, or .NET 8 packaging.

### Reproducing the production benchmark

Build the pinned checkout using the Logistics instructions above, then run:

```sh
DOTNET_TieredCompilation=0 dotnet run --project "$benchmark" --configuration Release --no-build -- production
```

The expected output digest is
`3CD02AA19991427D73394DFE330AED04D33846F61B81199AA92480B339EA41F2`.

Use `production-regression` in place of `production` to run the small
correctness fixture without timing. The command fails if the expected
plan or work digest changes.

The [Fluid HTN scale evaluation](fluid-htn-scale-evaluation.md) compares
larger hierarchical production and facility contention workloads.
