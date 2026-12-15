# Galaxy Command

Galaxy Command is a working title for a 2D space simulation and command game. The player begins with one ship, issues orders through a map, and may remain an independent single-ship operator or expand into a fleet and industrial organization.

The central goal is a persistent, understandable galaxy in which ships, stations, production, trade, and faction actions have material causes. Minimal graphics keep the focus on the simulation rather than piloting or navigating a 3D environment.

## Documentation

- [Documentation index](docs/README.md): grouped designs, architecture, and validation evidence
- [Project task list](docs/task-list.md): current priorities and implementation status
- [Vision and principles](docs/direction/vision.md): the game's goals and boundaries

Development and verification instructions follow below.

## C# development

The active solution contains:

- `GalaxyCommand.Content`: the rendering- and simulation-independent content library
- `GalaxyCommand.Content.Validator`: the headless production content validator
- `GalaxyCommand.Simulation`: the rendering-independent simulation library
- `GalaxyCommand.Client`: rendering-framework-independent application behavior
- `GalaxyCommand.Godot`: the Godot rendering and input adapter
- `GalaxyCommand.Benchmarks`: deterministic benchmark configuration and runner

Dedicated test projects mirror the content, validator, simulation, client, and
benchmark projects.

Run the C# verification commands from this directory:

```sh
dotnet restore GalaxyCommand.slnx
dotnet build GalaxyCommand.slnx --no-restore
dotnet test GalaxyCommand.slnx --no-build --no-restore
```

The SDK version is pinned in `global.json`. Shared compiler settings enable
nullable-reference checking and treat warnings as errors.

## Headless content validation

Validate explicitly selected package directories through the same strict
adapters, dependency and reference resolution, canonicalization,
fingerprinting, and immutable catalog construction used by the content library:

```sh
dotnet run --project src/GalaxyCommand.Content.Validator -- \
  --package /path/to/package \
  --allow-kind material \
  --show-package-order \
  --show-keys \
  --show-fingerprints
```

Repeat `--package` and `--allow-kind` as needed. Use `--workers COUNT` to bound
parallel read-only package loading. Diagnostics use stable `GC-CONTENT-NNNN`
codes, and the command does not require Godot or create a game session.

## Deterministic benchmarks

The dedicated benchmark runner writes human-readable progress to stderr and a
machine-readable JSON report to stdout. Phase 1 is now a test-only acceptance
fixture, so every remaining benchmark requires the explicit full-suite option:

```sh
dotnet run --project benchmarks/GalaxyCommand.Benchmarks/GalaxyCommand.Benchmarks.csproj -- --suite full
```

List presets and their numeric defaults with `--list`. Run one heavy preset or
tune named integer parameters with visible overrides:

```sh
dotnet run --project benchmarks/GalaxyCommand.Benchmarks/GalaxyCommand.Benchmarks.csproj -- \
  --suite full \
  --preset spatial.one-crowded \
  --set shipCount=500 \
  --set activeShipCount=500 \
  --set measuredIterations=3
```

For repeatable custom settings, use a versioned scenario file:

```sh
dotnet run --project benchmarks/GalaxyCommand.Benchmarks/GalaxyCommand.Benchmarks.csproj -- \
  --suite full \
  --scenario-file benchmarks/scenarios/example.spatial-one-crowded.json
```

The caller-scoped proximity baseline measures linear and stationary ships at
one captured instant. Run its sparse preset or the dense scenario file in Release:

```sh
dotnet run -c Release --project benchmarks/GalaxyCommand.Benchmarks -- \
  --suite full --preset interaction.scoped-proximity

dotnet run -c Release --project benchmarks/GalaxyCommand.Benchmarks -- \
  --suite full --scenario-file benchmarks/scenarios/example.interaction-dense.json
```

The [initial proximity measurements](docs/validation/interaction-performance-baseline.md)
record the timed scope, machine details, and reference/prepared comparisons.
Add `--preset interaction.prepared-proximity` to the sparse command to compare
immutable per-view geometry and scope preparation with identical fixtures.

Benchmark-only spatial-index prototypes are compared in
[Spatial interaction index measurements](docs/validation/interaction-index-comparison.md).
Use `interaction.index-scan`, `interaction.index-grid`, and
`interaction.index-hierarchy` together with `--suite full` for matching
two-dimensional fixtures. The sibling `interaction.swept-scan`,
`interaction.swept-grid`, and `interaction.swept-hierarchy` presets compare
[long sweeps and analytic bounds](docs/validation/interaction-swept-index-comparison.md).
These prototype presets retain their experimental wrappers. Use
`interaction.runtime-scan`, `interaction.runtime-grid`, and
`interaction.runtime-hierarchy` for the matching fixtures through the public
instant-query API. [Public API measurements](docs/validation/interaction-runtime-index-measurements.md)
record preparation/query amortization and allocation. Runtime scan remains the
default; callers must explicitly select and tune an index. The sibling
`interaction.runtime-swept-scan`, `interaction.runtime-swept-grid`, and
`interaction.runtime-swept-hierarchy` presets exercise real movement captures
and next-boundary clipping. [Public swept measurements](docs/validation/interaction-runtime-swept-measurements.md)
record linear and mixed-maneuver comparisons. Use the matching
`interaction.batch-swept-*` presets with explicit `workerCount` and `batchSize`
overrides for [pure batch measurements](docs/validation/interaction-batch-measurements.md).
`interaction.session-serial` and `interaction.session-batched` exercise
[advancing-session throughput and invalidation churn](docs/validation/interaction-session-measurements.md)
with serial domain callbacks and effects.

Timing, allocation, and memory results are informational. Canonical digests,
repeated-run agreement, semantic counts, and simulation invariants are enforced.
The accepted benchmark contract and scale envelopes are documented in
[Scale targets and benchmark architecture](docs/validation/scale-and-benchmark-targets.md).

## Godot graphics client

The graphics client is a Godot 4.7.1 .NET project under
`src/GalaxyCommand.Godot`. It references the rendering-independent simulation
library and uses the clean `GameSession` runtime. From Home, choose **New Game**
to start a validated scenario or **Load Game** to open a named save from
`user://saves`. The development build also lists the Development Visual
Preview when its package is available. Once a session is active, the client
advances automatically, renders authoritative system-local ship motion, and
submits move or cancel commands through the same session boundary used by
headless tests.

In an active session, **Save Game** creates a named local save or confirms a
replacement. A blank name uses the capture timestamp. **Leave Game** pauses
the session and offers saving, discarding, or canceling. Cancel leaves the
session paused until you resume it.

Use **Autosave Settings** on Home to enable autosaves and set their real-time
interval and retention. **Continue from Last Save** opens the most recently
committed manual save or autosave.

The first launch offers accessibility setup. Open **Accessibility Settings**
from Home or from the **Game Menu** during play. Visual changes preview
immediately. Keep contrast, brightness, and scale changes within 15 seconds
to save them. The **Controls** screen edits keyboard and controller shortcuts.
Escape or the controller Menu button opens the Game Menu during play.

Left-click a ship to select and focus it. Shift-left-click ships to add or
remove them from the local selection. Left-clicking empty space issues no order.
Right-click in a system to issue or replace movement for the selected ships;
Shift-right-click appends a destination for the focused ship. The existing
cancel button cancels the current orders of a selected group, or the focused
ship's current order for a single selection. The status panel shows the active
controller, queue length, current destination, order state and reason, motion
state, and bounded recent-fact feed status.

Use **Map records** to navigate systems and inspect visible ships, stations,
deployables, connectors, and cargo with the keyboard. The map and inspector
follow the focused record. Retained observations distinguish last-seen state
from confirmed absence.

Install the .NET edition of Godot, then open
`src/GalaxyCommand.Godot/project.godot` in the editor. From this directory, the
client can also be built and run with:

```sh
/Applications/Godot_mono.app/Contents/MacOS/Godot \
  --headless --path src/GalaxyCommand.Godot --build-solutions --quit
/Applications/Godot_mono.app/Contents/MacOS/Godot \
  --path src/GalaxyCommand.Godot
```

The test-only Phase 1 acceptance scenario runs through mining, transport,
refining, component manufacturing, and construction of a persistent freighter.
It checks material and logistics totals, facility-state timing, current
shortages, structured records, and deterministic event and final-state
fingerprints.

### Godot tests

Run the smoke suite for a quick check that Godot reaches Home, starts a game,
and accepts a basic move. Run it from the repository root after importing and
building the client. The runner uses a scratch project and test profile.

```sh
python3 tests/GalaxyCommand.Godot.Smoke/RunSmoke.py
```

Use `--godot /path/to/Godot` if the executable is outside your `PATH`.

The [Godot integration suite](tests/GalaxyCommand.Godot.Integration) covers
detailed regressions in order handling, save and restore, accessibility, and
other client behavior. For example, the order-planning runner checks held
simulation time, atomic group orders, and ordered replace-then-append behavior.

```sh
python3 tests/GalaxyCommand.Godot.Integration/RunOrderPlanningIntegration.py
```

For individual integration scripts, use a copy of the built project and a
scratch Godot user directory. Enable `application/config/use_custom_user_dir`
and give `application/config/custom_user_dir_name` a unique name in the copy.
See each script's header for any additional arguments or fixtures. The map input
regression runs against the copied preview.

```sh
/Applications/Godot_mono.app/Contents/MacOS/Godot \
  --path /path/to/scratch/GalaxyCommand.Godot \
  --script "$PWD/tests/GalaxyCommand.Godot.Integration/MapInputBindings.gd"
```

The dialogue integration runner loads temporary conversation fixtures through the
production package path, exercises the native dock and pacing/locale handoffs,
and captures viewport images for visual review.

```sh
python3 tests/GalaxyCommand.Godot.Integration/RunDialogueIntegration.py
```

It overlays only the copied development package in build output and restores
those bytes afterward. Authored built-in and preview content remain unchanged.
Use `--no-build` with an already imported and built Godot project, or `--output`
to retain the native log and screenshots in a selected directory.
