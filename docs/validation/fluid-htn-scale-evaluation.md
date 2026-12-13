# Fluid HTN scale evaluation

[Library evaluation](faction-planning-library-evaluation.md) · [TASK-134](../task-list.md#task-134) · [Scale targets](scale-and-benchmark-targets.md#accepted-informational-throughput-goals)

The evidence favors direct C# for the first faction production planner.
Fluid HTN represented reusable recipes clearly. It produced the same
plans as direct C# under the same policy, with materially higher cost at
large plan sizes. Where deadlines forced choices to account for later
stages, the shared look-ahead algorithm restored feasibility in both
implementations.

## Workloads and measurement

Two standalone experiments use deterministic, synthetic planning snapshots
at the project's reference and stress owner counts of 16 and 64. A
256-request burst tests the sensitivity to many simultaneous proposals.
The 16 and 64 values are capacity envelopes, and the burst is a
benchmark setting. The experiments run pure proposal evaluation over
committed reservations and resource limits. Galaxy-wide snapshot building,
competition between new proposals at commit, and whole-session throughput
remain outside these measurements.

Each result is replayed through the workload's feasibility rules or matched
step-for-step to a replayed result. The contention ranker is also checked
against exhaustive route enumeration in smaller cases. Each experiment
compares a serial result with results from four lanes, with a separate HTN
domain per lane. Three independent processes produced the same digest for
each experiment. Measurements below are ranges of warmed process medians
on macOS arm64 and .NET 10. The timing excludes fixture preparation,
domain construction, and correctness checks.

## Reused production hierarchy

The [hierarchy workload](../../benchmarks/experiments/fluid-htn-logistics/HierarchyScaleBenchmark.cs)
builds nested blueprint levels. Each material can come from stock, local
fabrication, or an external purchase. Fabrication consumes one of four
shared capacity pools. Child definitions are reused when several
components of one blueprint are needed. Both implementations use the
same order of alternatives and roll back resource use if a fabrication
branch fails. This compares the same deterministic recipe policy. A
global cost optimum is outside the workload's objective.

| Wave | Requests | Primitive checks per wave | C# median | Fluid HTN median | Fluid HTN with rollback array cache |
| --- | ---: | ---: | ---: | ---: | ---: |
| 4 blueprint levels, fanout 2 | 16 | 357 | 0.0035–0.0036 ms | 0.067–0.070 ms | 0.065–0.067 ms |
| 24 blueprint levels, fanout 1 | 64 | 1,215 | 0.0135–0.0137 ms | 0.387–0.410 ms | 0.385–0.414 ms |
| 9 blueprint levels, fanout 2 | 64 | 44,023 | 0.265–0.276 ms | 9.14–9.83 ms | 9.18–9.22 ms |
| 7 blueprint levels, fanout 3 | 64 | 102,384 | 0.603–0.614 ms | 19.06–19.55 ms | 18.56–19.29 ms |

All 208 requests matched on plan steps and check counts across the three
implementations. The widest wave emitted 32,134 steps, with up to 1,093
in one plan. In that wave, reusing Fluid HTN's rollback depth arrays reduced
allocation from 7.93 MB to 2.37 MB, compared with 2.13 MB for C#. The
cache's median runtime remained about 30 times the native time. This
tests one localized optimization with a lane-local cache, so other
changes to Fluid HTN could have different effects.

The HTN definition expresses one sourcing selector and fabrication
sequence per blueprint level and splices existing child domains. Native
C# uses the same blueprint inputs with generic child traversal and a
rollback journal. Adding another blueprint level or changing fanout
requires the same data edit in both. HTN supplies the compound-task and
rollback machinery, while the application still supplies claim
semantics, converts typed quantities into byte slots, and creates
independent domains per lane.

## Facility contention and deadlines

The [contention workload](../../benchmarks/experiments/fluid-htn-logistics/ContentionScaleBenchmark.cs)
proposes projects with 8 to 48 dependent stages. A stage chooses between
facilities with different costs and durations, or buys the part when
eligible. Every request checks the same preexisting facility reservations,
deadline, and funds regardless of language. Stages are serial within a
project. Each operation's earliest available start dominates a later start
in this model because operation cost is independent of start time and a
later stage may wait. That makes the exact C# reference a search over
stage and ready-time pairs, with an explicit bound of stages multiplied
by the number of possible ready times. It minimizes cost, then finish time.

The two local implementations take the first feasible option at each stage.
The two guarded implementations use the same memoized C# look-ahead to
check that the remaining stages can finish within budget. Guarded planning
still takes the first option that passes the check, which can cost more
than choosing the cheapest complete route.

| Wave | Feasible via exact C# | Local C# and HTN | Guarded C# and HTN | Guarded routes costlier than exact |
| --- | ---: | ---: | ---: | ---: |
| 16 requests, 8 stages | 15 | 8 | 15 | 5 |
| 64 requests, 24 stages, loose deadline | 60 | 60 | 60 | 0 |
| 64 requests, 24 stages, mixed deadline | 60 | 33 | 60 | 27 |
| 64 requests, 24 stages, short deadline | 60 | 0 | 60 | 60 |
| Same short deadline, 64-byte context | 60 | 0 | 60 | 60 |
| 64 requests, 24 stages, more reservations | 60 | 0 | 60 | 60 |
| 256 requests, 32 stages, burst | 242 | 0 | 242 | 242 |
| 64 requests, 48 stages | 60 | 0 | 60 | 60 |

For every wave, matched C# and HTN policies produced identical routes,
costs, finish times, primitive checks, facility window probes, and
look-ahead state counts. The mixed deadline recovered 27 feasible plans
with look-ahead. The burst recovered 242, at a combined premium of 6,580
synthetic cost units over the exact reference.

| Wave | Local C# / HTN, serial | Guarded C# / HTN, serial | Exact C#, serial |
| --- | ---: | ---: | ---: |
| 64 requests, loose deadline | 0.011–0.012 / 0.307–0.323 ms | 3.40–3.47 / 3.62–3.87 ms | 3.44–3.64 ms |
| 64 requests, mixed deadline | 0.010 / 0.258–0.293 ms | 2.12–2.21 / 2.44–2.48 ms | 2.22–2.39 ms |
| 256-request burst | 0.035–0.037 / 0.861–0.922 ms | 19.15–19.45 / 20.58–21.93 ms | 19.42–20.63 ms |

The burst's guarded policies each evaluated 959,483 options and 349,195
look-ahead states. With four lanes the burst medians were 9.79–10.18 ms
for guarded C# and 11.52–12.06 ms for guarded HTN. In the short-deadline
64-request wave, increasing only the HTN projection from 4 to 64 bytes
raised local HTN allocation from about 164 to 373 kB with identical plan
and work counts. The extra bytes isolate the implementation's state-width
cost. They do not model additional gameplay rules.

## Implication for adoption

Fluid HTN is deferred for the initial faction production planner. Revisit
it if a concrete dependency model proves materially harder to express and
maintain in direct C#.

The recipe experiment gives Fluid HTN a workload that benefits from actual
hierarchical reuse. The contention experiment gives it the same effective
look-ahead as native code. Neither produced an authoring or runtime
advantage sufficient to recommend adding the dependency for the first
production planner. Keep the recipe data reusable and preserve deterministic
work bounds in direct C#.

These are benchmarks of pinned Fluid HTN source in an isolated .NET 10
project. Arbitrary dependency graphs, simultaneous jobs within one
proposal, allocation across factions at commit, and .NET 8 desktop
packaging remain unverified.

## Reproduce

Build the experiment with the [pinned source instructions](faction-planning-library-evaluation.md#reproducing-the-benchmark),
then run the regression and both scale experiments.

```sh
for scenario in production-regression hierarchy-scale contention-scale; do
  DOTNET_TieredCompilation=0 dotnet run --project "$benchmark" --configuration Release --no-build -- "$scenario"
done
```

| Experiment | Expected digest |
| --- | --- |
| Production regression | `3CD02AA19991427D73394DFE330AED04D33846F61B81199AA92480B339EA41F2` |
| Reused hierarchy | `76FC7C16178971B73309ACC225E00CE8E50E545B2AD96421A89223B1D5A8A079` |
| Facility contention | `306C409A6D35DFA152DF789176663C11FD9D1888A51E1F468D81B48A145F0E23` |
