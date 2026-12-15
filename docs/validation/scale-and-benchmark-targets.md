# Scale targets and benchmark architecture

[Documentation index](../README.md) · [Task list](../task-list.md) · [Concurrency and performance](../architecture/concurrency-and-performance.md) · [Simulation architecture](../architecture/simulation-architecture.md) · [Time and pacing](../application/time-and-pacing.md)

## Status

This document is the accepted `TASK-024` architecture. The project owner
accepted the initial scale envelope and informational simulation-speed goals.

Implementation now includes a dedicated headless runner, explicit smoke and
full-suite gating, versioned JSON scenario files, validated numeric overrides,
machine-readable results, fast configuration coverage in the normal unit-test
suite, and the four remaining initial single-thread scenario shapes. This
completes `TASK-024`.

The benchmark execution and enforcement policy is accepted:

- Normal unit-test runs contain only fast deterministic correctness coverage.
- Computationally heavy benchmark scenarios require explicit opt-in.
- Benchmark timing is informational and never an enforced correctness gate.
- No reference-hardware selection is required.

Accepting this architecture does not itself begin implementation of the
benchmark runner, concurrent runtime, scheduler, or spatial index.

## Purpose

Galaxy Command needs a concrete scale envelope before `TASK-009` divides the
Phase 1 runtime into independently batchable systems. Without target workloads,
ownership and batching boundaries would be based on guesses: a design that
works for many quiet systems might fail in one crowded system, while a design
optimized only for ship movement might make economic work unnecessarily
expensive.

`TASK-024` therefore establishes:

- The entity and activity counts the architecture should be able to represent
- The workload shapes that must be measured independently
- The simulation-throughput expectations used to judge those workloads
- A reproducible single-thread reference benchmark
- The measurements and deterministic evidence required before later
  concurrency work is accepted

These targets are engineering budgets, not promises that every maximum occurs
simultaneously. Mixed scenarios define the combinations that must run together.

## Terms and boundaries

### Scale envelope

A scale envelope is a capacity goal for one dimension, such as total ships or
retained facts. It guides identifier, storage, iteration, and allocation
choices. It does not require a benchmark to maximize every other dimension at
the same time.

### Benchmark shape

A benchmark shape is a fixed scenario intended to isolate one kind of work,
such as connector planning or economic matching. Shapes use deterministic
setup, seeds, commands, and simulated durations.

### Performance target

A performance target states how quickly a defined scenario should advance on
the machine that ran it. Under the accepted policy, timing is diagnostic rather
than an acceptance result and does not require designated reference hardware.

### Correctness target

A correctness target is invariant across machines and execution layouts. For
the same supported runtime, initial state, configuration, and command sequence,
the benchmark must produce the expected authoritative digest and counts.

## Accepted initial scale envelope

The accepted values are deliberately divided into a reference envelope and a
stress envelope. The reference envelope is the scale the normal architecture
should serve without special-case degradation. The stress envelope reveals
nonlinear behavior and capacity cliffs; it is not an initial release
requirement.

| Dimension | Reference envelope | Stress envelope | Why it is separate |
| --- | ---: | ---: | --- |
| Systems | 128 | 512 | Exercises broad ownership and many mostly quiet spaces |
| Directional transit connections | 512 | 4,096 | Exercises topology reads, route alternatives, and connector-event volume |
| Ships galaxy-wide | 10,000 | 50,000 | Exercises persistent actor, order, event, and snapshot storage |
| Active ships in one crowded system | 2,500 | 10,000 | Prevents a one-system-per-thread architecture |
| Facilities | 2,000 | 10,000 | Exercises production, construction, inventory, and logistics indexes |
| Factions | 16 | 64 | Bounds strategic owners without assuming one worker per faction |
| Active persistent scripts | 500 | 2,500 | Reserves future scheduling and checkpoint state without implementing scripts now |
| Pending scheduled events | 250,000 | 1,000,000 | Exercises agenda memory, ordering, and timestamp density |
| Retained semantic facts | 50,000 | 250,000 | Exercises bounded retention and lagging cursor reads |

The accepted `TASK-015` boundary defines an NPC as an autonomous ship, so the
ship counts above are also the initial NPC scale envelope. A future person or
crew model is separately deferred to `TASK-062` and must establish its own
scale targets before it changes this table.

Counts for factions and scripts are capacity budgets only until those models
exist. `TASK-024` must not introduce placeholder gameplay systems merely to
make every table row benchmarkable.

## Accepted informational throughput goals

Two distinct player-facing goals are accepted:

1. **Crowded real-time:** the reference crowded-system scenario sustains at
   least `1x` simulation speed without rendering.
2. **Representative acceleration:** the reference mixed-galaxy scenario
   sustains at least `30x` simulation speed without rendering.

These multipliers are product goals, not conclusions drawn from current
measurements. The mixed goal becomes applicable after its included gameplay
domains and activity proportions are defined; it does not become an automated
pass/fail threshold.

If the machine cannot sustain a selected speed, simulation time must advance
more slowly without changing results. The benchmark runner should report
achieved simulated-time-per-wall-time ratios, machine metadata, and scenario
sizes instead of reducing timing to pass or fail.

The stress envelope has no initial real-time requirement. Its purpose is to
finish deterministically, expose memory use, and reveal where work becomes
nonlinear.

## Benchmark matrix

The benchmark suite should grow by implemented domain rather than fabricate
future behavior.

| ID | Shape | Primary pressure | Initial availability |
| --- | --- | --- | --- |
| `spatial.many-quiet` | Many systems with modest independent ship populations | Broad iteration, scheduled movement, snapshots | Available with a benchmark fixture |
| `spatial.one-crowded` | Most active ships moving and receiving orders in one system | Dense owner workload and order churn | Available with a benchmark fixture |
| `interaction.scoped-proximity` | Explicit scoped queries over linear and stationary ships, with sparse and dense layouts | Range discovery, exact geometry, repeated allocation | Available with a benchmark fixture |
| `interaction.prepared-proximity` | Same fixtures with immutable geometry and scope prepared once per view | Preparation cost, exact scoped queries, allocation comparison | Available with matching reference digests |
| `interaction.index-scan`, `interaction.index-grid`, `interaction.index-hierarchy` | Matching two-dimensional lattice, cluster, and dense fixtures with caller scopes | Benchmark-only index construction, pruning, exact query cost, allocation, and structural sizes | Available with shared version 1 digests; instant caller selection implemented |
| `interaction.runtime-scan`, `interaction.runtime-grid`, `interaction.runtime-hierarchy` | Same two-dimensional fixtures through the public instant API | Whole preparation and query cost without prototype diagnostics | Available with matching version 1 digests and explicit experimental tuning |
| `interaction.swept-scan`, `interaction.swept-grid`, `interaction.swept-hierarchy` | Matching linear, quadratic, and whole-braking interval fixtures | Prepared conservative bounds, overflow and duplication, exact contact digests, query-volume amortization | Available with shared version 1 digests; runtime adoption pending |
| `interaction.runtime-swept-scan`, `interaction.runtime-swept-grid`, `interaction.runtime-swept-hierarchy` | Real linear and mixed maneuver captures clipped at next scheduled boundaries | Public preparation and exact contact cost, scoped queries, allocation | Available with matching version 1 contact digests and explicit tuning |
| `interaction.batch-swept-scan`, `interaction.batch-swept-grid`, `interaction.batch-swept-hierarchy` | Same real captures through public pure batches | Explicit worker-capacity scaling, private buffers, ordered digest and allocation | Available with matching version 1 digests; only pure forecasts can run on workers |
| `interaction.session-serial`, `interaction.session-batched` | Advancing analytic sessions with durable interests, replacements, updates, cancellations, and serial effects | Complete-session worker scaling, stale rejection, ordered contact digest, and allocation | Available with shared version 2 canonical digest and [controlled measurements](interaction-session-measurements.md) |
| `interaction.stationary-session-serial`, `interaction.stationary-session-batched` | The advancing-session workload using fixed target positions through TASK-095's shared extension | Stationary-interest timing, invalidation, serial/batched contact equivalence, and allocation | Available with [characterization measurements](interaction-session-measurements.md#task-095-fixed-position-extension); no pinned expected-digest baseline |
| `maneuver.repeated-replanning` | One ship alternates long-route goals after bounded time advances | Exact materialization, schedule invalidation, forced dropout, replacement facts | Available with a benchmark fixture |
| `maneuver.group-move-burst` | One fleet move activates multiple stock ships on independent formation routes | Atomic command admission, synchronous submission time, exact final stops | TASK-140 group-order baseline |
| `spatial.several-crowded` | Several systems with concentrated activity | Cross-owner batching without assuming one thread per system | Available with a benchmark fixture |
| `navigation.connector-volume` | Repeated deterministic multi-system plans and transits across a 1,000,000-millisecond window | Planner, analytic connector approaches, topology reads, and agenda volume | Available with a benchmark fixture |
| `facts.retention-and-read` | Sustained fact production with current and lagging cursors | Bounded storage, allocation, cursor gaps | Available with a benchmark fixture |
| `economy.logistics-volume` | Many facilities, inventories, offers, demands, and freighters | Matching, reservation, and retry work | Requires a scalable Phase 1 fixture and benefits from `TASK-009` boundaries |
| `mixed.reference` | Accepted reference combination of spatial, economic, faction, and script work | Player-facing whole-galaxy throughput | Added incrementally as those systems become authoritative |

The former `baseline.phase-one` fixture is now a test-only whole-simulation
acceptance proof. Its three locations, four facilities, and initial two
freighters were too small to justify performance architecture, so it is no
longer part of the benchmark runner.

## Benchmark execution contract

Each scenario definition must contain:

- A stable scenario ID and schema version
- Explicit, named entity counts and simulated duration
- All configuration values and deterministic seeds
- A deterministic command or input schedule
- A declared fact-retention capacity
- The expected authoritative digest and semantic counts for the single-thread
  reference path

### Numerically tunable scenarios

Scenario scale and activity should be tunable through validated numeric
configuration rather than source edits. A scenario definition should group
parameters by purpose, including:

- Topology counts and connection density
- Entity and facility counts
- Active, idle, moving, and queued-work proportions
- Command, navigation-request, event, and fact production rates
- Simulated duration, warm-up duration, and measurement duration
- Fact-retention capacity and cursor-consumption lag
- Deterministic seed and iteration count

Each parameter requires a stable name, unit, valid range, and default. Counts
must use integer values; proportions and rates must state their denominator and
rounding rule. Invalid combinations fail validation with a specific diagnostic
instead of being silently clamped.

The runner should support:

1. Versioned named presets for canonical correctness and benchmark baselines.
2. A versioned scenario file for repeatable custom configurations.
3. Visible command-line overrides for convenient local exploration.

Command-line overrides take precedence over the selected scenario file, which
takes precedence over the preset defaults. The resolved configuration is
printed and included in JSON output so a result can be reproduced.

Changing a canonical preset changes its expected digest and requires an
intentional baseline review. An ad hoc override produces a non-canonical run:
it still enforces internal invariants, and repeated iterations with the same
resolved configuration must agree. It does not compare against a different
preset's committed digest.

Measurement and correctness are separate outputs:

```mermaid
flowchart LR
    definition["Versioned scenario definition"]
    setup["Deterministic setup and input schedule"]
    reference["Single-thread reference run"]
    evidence["Authoritative digests and counts"]
    metrics["Timing, allocation, and size metrics"]
    later["Later worker and batch variants"]

    definition --> setup --> reference
    reference --> evidence
    reference --> metrics
    setup --> later
    later --> evidence
    later --> metrics
```

The initial runner should be a dedicated headless executable rather than
benchmark logic embedded in unit tests or the Godot client. It should:

- Build and run in `Release`
- Require an explicit option such as `--suite full` before running heavy
  benchmark scenarios
- Warm the runtime before measured iterations
- Execute multiple measured iterations and report the median and range
- Record runtime, operating-system, architecture, processor-count, and memory
  metadata
- Emit both readable console output and machine-readable JSON
- Print and record the fully resolved numeric scenario configuration
- Avoid rendering, sleeps, network access, and wall-clock-dependent gameplay
- Return a failure when authoritative digests or counts disagree

A lightweight scenario runner is preferred initially because the important
unit is a deterministic simulation workload, not an isolated method call.
BenchmarkDotNet or another microbenchmark tool can be added later for measured
hot methods without becoming the scenario contract.

### Normal test and opt-in benchmark boundary

The normal unit-test suite may reuse benchmark scenario builders only for
small, bounded correctness cases. Those tests should verify deterministic
ordering, digests, invariants, and failure behavior without using the reference
or stress scale envelopes.

Full benchmark shapes do not run through `dotnet test` by default. They run
through the dedicated benchmark executable only when a developer, scheduled
workflow, or manually dispatched CI job supplies the explicit full-suite
option. A benchmark process must not infer permission to run heavy scenarios
from `Release` configuration alone.

The exact CLI spelling remains an implementation detail, but the opt-in must be
visible in commands and automation. Environment-only activation is discouraged
because inherited process state can trigger expensive work unexpectedly.

## Required measurements

Every measured scenario records:

- Simulated milliseconds advanced
- Wall-clock duration and achieved simulation-speed multiplier
- Events, commands, facts, navigation plans, and domain evaluations processed
- Total allocated bytes and garbage-collection counts by generation
- Peak managed-memory estimate when the runtime can expose one consistently
- Agenda size, retained-fact count, and major domain collection sizes
- Per-domain and per-phase wall time after `TASK-009` introduces those
  boundaries
- Authoritative state, event, command, and fact digests applicable to the
  scenario

Metrics must be labeled unavailable rather than synthesized when the current
runtime does not expose them. Instrumentation must not alter authoritative
ordering or become required gameplay state.

## Baselines and regression policy

Correctness baselines are committed with each scenario. Fast correctness cases
run with the normal unit-test suite. Heavy scenario correctness runs only when
the benchmark suite is explicitly selected, but digest or invariant
disagreement still fails that selected run.

All timing is informational:

- Pull requests may report before-and-after measurements for affected scenarios
- Scheduled or manually dispatched benchmark jobs retain timing history
- Results include enough machine and runtime metadata to make comparisons
  understandable
- CI may enforce scenario completion, digests, semantic counts, and invariants
- CI must not fail because a benchmark missed a wall-clock duration,
  throughput, simulation-speed, allocation, or memory-usage goal

Timing trends can motivate investigation but cannot by themselves accept or
reject a change.

## Relationship to TASK-009 and later concurrency

`TASK-024` precedes the `TASK-009` implementation. Its benchmark shapes tell
`TASK-009` which owners need batch boundaries and which measurements those
boundaries must expose.

`TASK-009` should preserve the single-thread benchmark results while separating
stable reads, evaluation, effect buffers, deterministic merge, and commit. It
must not add parallel execution.

The initial ownership pass should be able to expose at least these stable work
units without assigning any of them permanently to a thread:

| Owner | Stable evaluation unit | Buffered output |
| --- | --- | --- |
| Production | Ordered facility range | Reservations, consumption, output, and completion-event proposals |
| Construction | Ordered construction-facility range | Reservations, state transitions, materialization, and completion-event proposals |
| Logistics | Ordered demand, supply, or freighter candidate range | Match, reservation, assignment, and movement proposals |
| Actor orders | Ordered actor range within a system or spatial partition | Order transitions, movement requests, and fact proposals |

This table defines architectural seams, not one general simulation-system
interface. `TASK-009` implemented the current effect payloads, ownership,
deterministic-wave, measurement, and acceptance-runtime migration contract
described in
[Runtime orchestration and domain ownership](../architecture/runtime-orchestration.md).

Later worker-count and batch-layout variants reuse the same scenario
definitions. They are accepted only when they produce the single-thread
authoritative digests and counts. Performance comparisons that change gameplay
results are invalid.

## Delivery sequence and completion

The delivery sequence is:

1. Add the headless benchmark runner and versioned scenario-definition
   contract, with fast correctness coverage in normal tests and explicit
   opt-in for heavy scenarios.
2. Capture `spatial.many-quiet`, `spatial.one-crowded`,
   `maneuver.repeated-replanning`, `navigation.connector-volume`, and
   `facts.retention-and-read` single-thread baselines. Keep the small Phase 1
   economy scenario in the normal whole-simulation acceptance suite instead.
3. Record the first measurements and identify nonlinear behavior without
   changing architecture to hide it.
4. Begin `TASK-009` using the accepted shapes and measurements.
5. Add economic volume and mixed benchmarks as scalable fixtures and
   authoritative gameplay domains become available.

The architecture and initial implementation are complete. Later worker-count
comparisons use this contract when concurrent execution exists; they remain in
the orchestration and long-running performance work rather than reopening
`TASK-024`.

## Accepted decisions

1. **Execution gating:** normal unit tests contain only fast deterministic
   correctness cases; heavy benchmarks require an explicit runner option.
2. **Enforcement:** deterministic correctness may fail tests or selected
   benchmark runs; timing and throughput remain informational.
3. **Hardware:** no reference machine is selected or required. Results record
   machine metadata so humans can interpret comparisons.
4. **Initial implementation:** use a dedicated deterministic scenario runner
   with versioned presets, validated numeric configuration, visible overrides,
   and JSON output; defer microbenchmark tooling until a measured hotspot
   requires it.
5. **Future domains:** treat faction and script counts as capacity budgets,
   adding their benchmark work only when their authoritative models exist.
6. **Scale envelope:** use the reference and stress counts defined above as the
   initial engineering budgets.
7. **Simulation speed goals:** use `1x` crowded real-time and `30x`
   representative acceleration as informational goals, never automated timing
   gates.

## Deferred choices

The following remain outside `TASK-024`:

- Worker-pool and scheduler implementation
- Worker-count defaults
- Batch sizes and spatial partition dimensions
- Spatial-index selection
- Event-agenda sharding
- ECS or other broad storage replacement
- Reduced-detail simulation for inactive systems
- Final pause and speed-selection behavior
- Final save serialization for benchmark scenarios

Those decisions require benchmark evidence or later gameplay contracts.

## TASK-104 connector-navigation investigation

Before the baseline correction, the canonical version 2
`navigation.connector-volume` run failed at commit `034244b`: it produces `88e79d6112f53750` against registered expectation
`673c9af7f54a80e4`. The fixture sends 1,000 ships from system 1 through a
31-connection chain to system 32, then advances to 1,000,000 milliseconds.
The fixed 100-millisecond estimator participates in planning; connector
approaches execute through the analytic maneuver runtime.

Historical source snapshots isolate the divergence to `e11b43b` ("Fix ships
always keeping heading instead of turning to accelerate"). The expectation
was introduced with version 2 in `82c48fc`. Snapshot `8746d69` still produces
that expected digest in a full canonical run; the intervening changes between it and `e11b43b`'s parent
are documentation only. A full canonical run at `e11b43b` reproduces the
current failure after its warmup and five matching measured iterations.

| Source snapshot | Digest | Events | Committed facts | Retained facts |
| --- | --- | --- | --- | --- |
| `82c48fc` | `673c9af7f54a80e4` | 94,674 | 126,998 | 100,000 |
| `8746d69` | `673c9af7f54a80e4` | 94,674 | 126,998 | 100,000 |
| `e11b43b` | `88e79d6112f53750` | 94,696 | 126,998 | 100,000 |

Temporary diagnostic instrumentation in historical copies separated the
existing digest into its four input sections:

| Section | `8746d69` | `e11b43b` |
| --- | --- | --- |
| Snapshot | `bd1461d32f0d429e` | `bd1461d32f0d429e` |
| Commands | `fb24c557f9ba9958` | `fb24c557f9ba9958` |
| Events | `03a155bf0812ce12` | `2bdaf929710d8cc2` |
| Retained facts | `4a3f360b173fb765` | `af593a6df6cd3da1` |

All 1,000 ships are at positions in system 32 in both historical diagnostic
runs. Both runs record 31,000 connector emergence events. Ships 151 through 161
each gain two maneuver phase-boundary events, accounting for all 22 additional
events. They begin at x=150 through x=160 with the first connector at x=100.
The changed planner requires a course turn for off-heading moves of at least
50 meters and can select a turn followed by precision translation. For example,
ship 151's first approach previously completed at 14,142 milliseconds; afterward
it completes at 14,494 milliseconds, following boundaries at 4,000 and 4,954
milliseconds. Subsequent event creation sequences and fact timing/order change.

The evidence supports a stale benchmark expectation following the intentional
maneuver change. It does not establish complete equivalence of simulation
state: the snapshot digest includes positions, selected motion fields, control,
and selected order fields, but omits some authoritative fields. Event hashing
includes scheduling metadata and event type names; fact hashing includes
sequence, timestamp, cause type, and fact type, rather than full payloads.
Matching final snapshot hashes therefore do not prove matching headings or
matching full fact payloads. The retained fact window also omits the earliest
26,998 committed facts.

The owner accepted the investigation and authorized the hash correction. The
registered expectation and configuration assertion now use
`88e79d6112f53750`. The fixture remains version 2 because its parameters and
digest coverage have not changed; this corrects its stale expectation for the
existing maneuver behavior. Navigation implementation remains unchanged.
The corrected canonical run records the accepted digest and 94,696 events
across five measured iterations.

Reproduction uses `dotnet run -c Release --project
benchmarks/GalaxyCommand.Benchmarks -- --suite full --preset
navigation.connector-volume`. Historical diagnostic runs override only
`warmupIterations=0` and `measuredIterations=1`; these runs are explicitly
noncanonical and retain every simulation parameter. Temporary instrumentation
and historical source copies live outside the repository and are not benchmark
timing evidence.

## Dialogue checkpoint baseline

`TASK-065` adds explicit dialogue authority to the complete session checkpoint.
The owner approved advancing the three station presets to version 4 because
their benchmark digests include every checkpoint member. Gameplay workloads,
event counts, and the full-state digest algorithm remain unchanged.

The [checkpoint-shape diagnostic](../../benchmarks/results/task-065-station-checkpoint-shape-diagnostic.json)
runs each canonical workload once and independently recomputes its aggregate.
A temporary diagnostic copy of the digest omits only the new `Dialogue` member
and reproduces every pinned version 3 hash exactly. This isolates the baseline
change to the added authority section. Production hashing includes dialogue;
the projection is diagnostic evidence, not an alternative gate. These runs
qualify correctness rather than timing or performance.

| Preset | Version 3 | Version 4 |
| --- | --- | --- |
| `station.many-quiet-sites` | `473b941512819524` | `e21d7b29856a7fdc` |
| `station.one-crowded` | `d8b8c6bb58344b57` | `20d3c733a3ad8d39` |
| `station.partial-deliveries` | `eda509aa3c8ef73a` | `f9bc7472872ca386` |

## Moving-course replacement baseline

TASK-123 changes moving replacements to rotate immediately while braking along
their existing velocity vector. Maneuver behavior version 2 and save schema 3
retain that composite instruction and its selected continuation. The affected
presets advance their versions deliberately; fixture parameters and digest
coverage remain unchanged.

The [prior-source diagnostic](../../benchmarks/results/task-123-prior-maneuver-baseline.json)
uses source `bccb9037d4e094827e3df6e6f9a07d118388d4ad`, overriding only
warmup and measured iteration counts. Its digests reproduce the committed
expectations. The [current canonical report](../../benchmarks/results/task-123-moving-course-turn.json)
retains default parameters and matching repeated measured iterations. This is
correctness evidence; overlapping local validation makes its timing unsuitable
for a performance comparison.
The [diagnostic delta review](../../benchmarks/results/task-123-baseline-delta-review.json)
retains event/fact breakdowns and the station metadata-normalization comparison.

| Preset | Prior digest | Current version | Current digest |
| --- | --- | --- | --- |
| `maneuver.repeated-replanning` | `603601f07a12a8c1` | 2 | `cbe8c9c70d163ed4` |
| `interaction.session-serial`, `interaction.session-batched` | `1079ca5a77a8341f` | 2 | `84ffd9ae5f2cf9b3` |
| `navigation.connector-volume` | `88e79d6112f53750` | 2, unchanged | `88e79d6112f53750` |
| `station.many-quiet-sites` | `285568c294f5e9db` | 3 | `473b941512819524` |
| `station.one-crowded` | `b56940d4752279bc` | 3 | `d8b8c6bb58344b57` |
| `station.partial-deliveries` | `8d0fba9b6bf6c88b` | 3 | `eda509aa3c8ef73a` |

Repeated replanning increases applied events from 53 to 146. All 93 additions
are maneuver phase boundaries: 49 at phase index 0, 35 at index 1, and nine at
index 2. Committed and retained facts increase from 500 to 517, entirely from
nine additional cruise entries and eight additional cruise dropouts. Command,
order-transition, motion-start, and motion-end counts remain unchanged. The
reduced four-command regression retains 20 facts and increases from four to
six phase-boundary events. These changes follow the selected turn/brake and
subsequent cruise schedules rather than a change to command volume.

Session serial and batched presets retain identical digests and counts across
execution layouts. Their changed motion is substantive: at 6,000 milliseconds,
ship 1 changes from x=59, velocity 9,092 mm/s, heading 0 to x=44, velocity
5,000 mm/s, heading 135 degrees in the moving-course composite. Eight event
records and 40 fact payloads differ despite unchanged totals. The interaction
digest does not include runtime-policy metadata.

Navigation retains its existing digest and counts. Station presets retain every
semantic count while their full checkpoint digests change. Temporary diagnostic
normalization of only each ship capability's maneuver behavior version from 2
to 1 reproduces all three prior complete station digests exactly, leaving
events untouched. Those station deltas are solely compatibility metadata.

Reproduce the canonical comparison with:

```sh
dotnet run -c Release --project benchmarks/GalaxyCommand.Benchmarks -- \
  --suite full --preset maneuver.repeated-replanning \
  --preset interaction.session-serial --preset interaction.session-batched \
  --preset navigation.connector-volume --preset station.many-quiet-sites \
  --preset station.one-crowded --preset station.partial-deliveries
```

## Fleet order burst responsiveness

[TASK-140](../task-list.md#task-140) measures the time a fleet order occupies a
single application update. In the synchronous baseline, Godot drained the
ordered input queue before advancing or presenting the session. Submitting a
group move ran every member route in one update, and submitting a burst of
independent moves ran every command in that update. Opening the session menu
could also trigger the drain.

In the TASK-139 mixed Release workload, 960 independent move commands took
8.03 seconds to submit at one simulation timestamp, with a 17.31 ms p95 per
command. A separate stock-ship probe sent one real group move to an off-axis
destination about 25 km away. It took 0.81 to 0.84 seconds for 64 ships and
3.15 to 3.24 seconds for 240 ships. The 240-ship group and individually issued
formation destinations settled at the same positions. These are synchronous
submission measurements, without rendering or active interaction domains.
The default 64-ship preset measures synchronous submission in the
`groupMoveSubmission` domain. It used about 0.82 seconds and allocated about
75 MiB per group submission in a warmed Release run.

A limit between commands cannot split the group submission. Measure the
longest uninterrupted application update separately from the total time to
finish the burst. Verify the command result, route samples and facts, the
all-or-nothing group admission, and save/leave behavior when work is pending.

Run the group baseline from the repository root.

```sh
dotnet run -c Release --project benchmarks/GalaxyCommand.Benchmarks -- \
  --suite full --preset maneuver.group-move-burst
```

In a Release comparison of staged and synchronous group moves, the 64-ship
case split about 0.84 seconds of synchronous work into preparation calls with
a p95 near 15 ms and an atomic commit below 1 ms. The 240-ship case had a
preparation p95 of about 19 to 22 ms and a commit of 1 to 4 ms. A single
preparation call reached 135 ms in one run. Each comparison matched sampled
motion and the complete fact stream. These measurements isolate session
calls and do not include Godot presentation. The native integration test
covers held time, responsive map and menus, atomic visibility, and deferred
save and leave dialogs.

The independent-move regression uses the same eight-ship Godot preview. It
queues one replacement and eight appends in a single frame. The prior path
accepted all nine before the next rendered frame and advanced the simulation
clock. With one planning step per frame, the clock stays held across the
burst. The map can inspect the committed prefix, the menu can open during
the hold, and the replacement followed by its append preserves the waypoint.
Run both native cases from the repository root after building the Godot project.

```sh
dotnet build src/GalaxyCommand.Godot
python3 tests/GalaxyCommand.Godot.Integration/RunOrderPlanningIntegration.py
```

### Group route workers

The Release session probe submits one off-axis formation move about 25 km
away for 64 or 240 stock ships. It compares owner-thread preparation with
background solves at several worker counts. The background path uses up to
eight preflight or capture operations per owner call and four solves per
worker batch. Serial preparation uses one operation per owner call. Every
comparison checks the admitted command, ship motion at seven simulation
timestamps, and the full fact stream against direct submission.

At 64 ships, median completion time was 2.39 s on the owner thread, 2.33 s
with one background worker, 0.74 s with four, and 0.69 s with ten. The
longest owner preparation call dropped from 77 ms to 0.15 ms or less in the
background runs. One 240-ship comparison took 10.16 s on
the owner thread, 9.78 s with one background worker, 2.88 s with four, and
2.54 s with ten. The longest owner preparation call fell from 99 ms to
under 0.3 ms across the three background modes. Commit on the owner took
2.5 to 5.0 ms. Ten workers used about 9.2 seconds of process CPU in 2.54
seconds of wall time. The measurements exclude Godot rendering and the waits
between rendered frames before capture and commit. They cover local motion
planning without cross-system navigation.

### Independent move workers

A Release session probe queued one replacement per ship, then a fly-through
append per ship in reverse ship order at the same simulation timestamp. The
append batch captured after the replacement batch committed. The probe checked
the command sequence and results, seven motion samples, the full fact stream,
and a fly-through waypoint on the replacement for every ship.

For 24 ships and 48 commands, the median completion time over two repetitions
was 1.33 s with direct submissions, 1.20 s with one background worker, 0.58 s
with four, and 0.45 s with ten. The longest direct submission took 96 ms of
wall time. In background runs, the longest owner preparation call was under
0.20 ms and the longest ordered commit per batch was 1.30 ms. These measurements
cover session work and exclude Godot rendering and frame scheduling.

In one 64-ship comparison (128 commands), time fell from 4.95 s for direct
submission to 1.32 s with ten workers. Across that comparison's background
modes, the longest owner preparation call was 0.29 ms and the longest ordered
commit per batch was 1.93 ms.

### Individual route solves

A warmed .NET 10 arm64 Release probe called the production radial stop and
waypoint planners directly with six warmup passes and 30 measured calls per
fixture. It checked the final position and full stop after each call. The
stock ship uses the 10 t, 10 m/s², 300 m/s setup. The loaded fixture uses the
same engine and drag curve at 40 t. Off-axis departures start at a 45-degree
heading. The reversal begins at 270 m/s with the target behind the ship, and
the waypoint cases start from rest with legs about 25 km long.

| Route | Median owner-thread CPU | p95 owner-thread CPU |
| --- | ---: | ---: |
| Stock 25 km off-axis | 30 ms | 36 ms |
| Stock 25 km reversal | 48 ms | 56 ms |
| Loaded 25 km off-axis | 79 ms | 94 ms |
| Stock 1,000 km off-axis | 14 ms | 18 ms |
| Right-angle fly-through | 43 ms | 52 ms |
| Fly-through reversal | 90 ms | 100 ms |
| Three right-angle corners | 88 ms | 99 ms |

The CPU time covers one solve and excludes time descheduled by the host. An
individual solve can still occupy several frames' worth of CPU time at 60
FPS, even when the client budgets one per update. Wall time varied under host
load, so these figures do not explain the earlier 135 ms wall-time outlier.

The longest work came from searching acceleration, braking, and dropout
timing near transitions. A counting run recorded about 27,000 trial braking
and dropout samples for the stock 25 km off-axis route, 79,000 at 40 t, and
108,000 for a fly-through reversal. The 1,000 km stock route took about 8,500
trial samples because the planner can cover much of it at steady speed. Route
length alone is a poor predictor of planning cost. The counts include trials
the planner discards.

## Station runtime workload

The live station presets cover quiet sites, one crowded system and partial
material delivery, with exact checkpoint continuation and host worker/batch
invariance. The optional grouped-loss fixture also covers storage/base
destruction, recoverable fields and collection. See
[Station runtime performance and determinism](station-runtime-performance.md)
for the proof boundary, event-gate optimization and measured tradeoffs.

TASK-139 advances the station presets to version 5. The moving observers now
start their survey at the module-work boundary, and their acceleration scales
with their authored survey speed. This keeps the moving coverage exercise
aligned with station work when active routes use radial thrust and drag.

| Preset | Version 5 digest |
| --- | --- |
| `station.many-quiet-sites` | `712586965ac719ac` |
| `station.one-crowded` | `8f2e3a014ce3e37a` |
| `station.partial-deliveries` | `6cff00b45e6bc654` |
