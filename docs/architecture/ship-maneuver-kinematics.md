# Ship thrust, maneuver kinematics, and short moves

[Documentation index](../README.md) · [Task list](../task-list.md) · [Authoritative system-local coordinate scale](system-local-coordinate-scale.md) · [Navigation and spatial architecture](navigation-architecture.md) · [Moving-ship interactions](moving-ship-interactions.md)

## Decision status

**Decision status:** Confirmed by the project owner.

`TASK-089` is a completed design task. This document establishes the ship
maneuver contract. It does not itself authorize implementation changes to
ship definitions, content schemas, movement, checkpoints, saves, or
presentation.

`TASK-139` updates the motion model for live manual flight and newly selected
local autopilot routes. The shared thrust-and-drag section records that model.

## Purpose and boundary

Completed `TASK-087` established the physical scale and the high-level motion
model, but it deliberately left ship-specific maneuver behavior to this task.
`TASK-089` defines how an authored ship design becomes authoritative movement
capability and how that capability governs turning, thrust, braking,
destination approach, zero-distance heading changes, and very short moves.

This task must define:

- the authored and derived capability values associated with a ship design;
- the relationship among mass, thrust, acceleration, deceleration, maximum
  sub-cruise speed, and turn rate;
- the directional limits of primary and precision thrust;
- deterministic turning and translation profiles;
- the boundary between scheduled maneuver segments and fine-grained movement;
- integration with moving spool, cruise entry, and cruise dropout;
- interruption, replanning, destination arrival, facts, snapshots,
  checkpoints, and saves; and
- stable evaluation and commit rules that do not depend on worker count or
  completion order.

This task does not define ship geometry, collision response, or avoidance
policy owned by `TASK-072`; combat policy owned by `TASK-046`; docking access,
berths, or attachment owned by `TASK-051`; or equipment installation and
capability-contribution rules owned by `TASK-068`.

## Inputs from TASK-087

This design builds on the following constraints from completed `TASK-087`:

- One authoritative system-local coordinate unit is one meter, positions use
  integer meters, and ordinary range uses Euclidean distance.
- Ships have distinct cruise and maneuver speeds. The initial defaults are 1
  kilometer per simulated second for cruise, 300 meters per simulated second
  for maximum sub-cruise speed, and 10 simulated seconds for moving spool,
  subject to ship-specific capability design here.
- Ordinary cruise remains an analytic scheduled segment. Only ships involved
  in an active interaction enter bounded fine-grained movement.
- A ship aligns to its outbound course and then spools while moving straight
  at maneuver speed. A committed course change or attack hit resets the spool.
- Cruise is selected only when the complete spool-and-cruise plan arrives
  sooner than the applicable sub-cruise plan.
- Planned destination-approach dropout is instantaneous. At that boundary, the
  ship retains its current heading and begins sub-cruise movement at its
  maximum sub-cruise speed. An unplanned interaction dropout instead retains
  cruise velocity and brakes toward maximum sub-cruise speed at twice the
  effective primary-acceleration magnitude.
- A zero-distance move may change heading without translating the ship.
- Existing coordinate-envelope, checked-arithmetic, and rounding ownership
  remain in force.

## Design direction

These choices form the design baseline.

### Authored ship capability

Ship mass, thrust, acceleration, deceleration, maximum sub-cruise speed, turn
rate, and other ship-specific movement properties are defined or derived, as
appropriate, from authored ship content. The ship-definition content schema
will expose the fields needed to establish those properties. Runtime policy
must not invent hidden per-design movement values or derive them from display
names, entity identifiers, scenario order, or presentation assets.

Content authors directly specify player-comprehensible acceleration and turn
limits. Maximum speeds are also authored caps. Other values may be derived from
authored inputs where this design explicitly defines the calculation. The
resolved content catalog should publish a validated, immutable base capability
definition. A live ship's effective capability may later include
installed-equipment contributions through the boundary owned by `TASK-068`.

Cargo does not contribute to maneuver mass. A ship therefore has the same
maneuver mass with an empty or full cargo bay. Fuel is not modeled, and damage
does not change mass. Equipment may change mass. Greater effective mass causes
the ship to change velocity more slowly. Equipment may eventually modify any
maneuver capability, so this design must not close the capability-composition
boundary around a fixed subset of properties.

### Primary and precision thrust

A ship's primary drive is at its rear and provides its principal acceleration
along the ship's forward heading. Ships also retain minimal translational
thrust in every direction. This precision thrust allows short movements such
as docking approaches without requiring a complete rotation merely to produce
a small lateral or backward displacement.

Content authors provide one base acceleration value rather than separate
forward, reverse, and lateral acceleration values. Directional acceleration
limits are derived from that value through deterministic policy. The exact
derivation ratios remain to be selected.

Heading remains authoritative for all-direction precision thrust. Navigation
orders use deterministic authoritative planning, and
[manual flight](../direction/player-experience.md#manual-flight) uses the same
ship capabilities for player-directed motion.

### Simplified kinematics and passive drag

The game uses simplified space kinematics rather than inertial motion that
continues unchanged until an opposing force is applied. When no thrust is
applied, passive drag decelerates a moving ship. The default passive
deceleration rate is related to the ship's maneuver mass, while authored ship
content may supply a custom deceleration rate. The exact mass relationship and
override rule remain to be defined.

Acceleration and braking use deterministic piecewise-constant thrust profiles.
A ship may apply its rear primary thrust while turning. Turn rate is a directly
authored limit rather than a value derived from rotational thrust, mass, or
moment of inertia. Speed does not alter the available turn rate. Rotation
changes heading but does not rotate or otherwise change the current velocity
vector. Only thrust, passive drag, or another explicit gameplay effect changes
velocity.

### Maneuver planning policy

The planner abstracts the objective used to select among valid maneuvers.
Fastest arrival and shortest path are both supported policy choices. Neither
objective is embedded into the movement order or hard-coded as the only valid
planner. The initial default and the authority that selects a policy remain to
be decided.

### Heading and arrival

Authoritative heading is expressed in degrees on a 0-to-360-degree circle. A
new ship with no authored or scenario-provided heading starts at 0 degrees.
Precision thrust may translate a ship while preserving its heading, and a
maneuver order may request a final heading.

Arrival evaluates bounded velocity and heading tolerances rather than requiring
exact equality. An intermediate location in a queued route does not
automatically require the ship to reach 0 meters per second before beginning
the next segment. A terminal destination normally ends at or near zero
velocity.

Arrival uses these initial constants:

- `ArrivalPositionToleranceMeters = 1`
- `ArrivalSpeedToleranceMetersPerSecond = 1`
- `ArrivalHeadingToleranceDegrees = 1`

These values align with the one-meter coordinate scale, permit deterministic
integer-friendly checks, and are small relative to the initial ship-size
anchors. Heading tolerance applies only when the order requests a final
heading. Docking may define a separate capture envelope under `TASK-051`.

### Braking model

Braking uses the following model:

1. Plan terminal braking as another piecewise-constant maneuver phase. Compute
   the latest safe braking point from current velocity, target terminal
   velocity, effective directional deceleration, turn time, and the applicable
   arrival tolerance. For a constant active braking phase aligned against the
   velocity vector, use the ordinary stopping-distance relation
   `distance = (currentSpeed^2 - targetSpeed^2) / (2 * deceleration)`. Compose
   any turn or precision-thrust phases separately rather than hiding them in
   that calculation.
2. Apply commanded acceleration opposite the velocity vector during active
   braking. The chosen maneuver policy may rotate to use primary thrust or use
   weaker precision thrust while preserving or approaching the requested final
   heading.
3. Apply passive drag during no-thrust phases, but do not add it to active
   braking acceleration. This keeps the simplified model explainable and
   avoids counting two deceleration systems at once.
4. When every terminal-arrival tolerance is satisfied, commit velocity to
   exactly zero so passive drag cannot leave an indefinitely shrinking drift.
5. Plan destination-approach dropout early enough to fit the complete turn and
   braking maneuver after dropout. An unplanned interaction dropout retains
   cruise velocity and immediately begins a dedicated braking phase toward
   maximum sub-cruise speed at twice the effective primary-acceleration
   magnitude. It never removes velocity instantaneously. After reaching the
   sub-cruise cap, ordinary maneuver planning owns any remaining braking.

### Approved braking change

[TASK-139](../task-list.md#task-139) changes ordinary sub-cruise braking for
both manual flight and automatic maneuvers. Add the ship's effective passive
deceleration once to the applicable braking thrust. From the same motion
state, commanding a brake must slow the affected velocity at least as quickly
as coasting. Automatic planners use the combined rate to plan the approach
and execute the brake. A selected maneuver restored from a save retains its
stored rate.

A full stop brakes along the complete velocity vector. Throttle reduction
brakes only the velocity component along the ship's nose and ends the brake
at the target speed. If the target crosses zero, thrust in the new direction
starts when that component reaches zero. Forced cruise dropout retains its
dedicated rate.

Applying thrust on one axis does not remove passive drag from drift on an
uncommanded axis. For example, a ship drifting forward still slows along its
nose while strafing. Deliberate forward thrust can sustain or increase its
forward speed. These rules apply to the affected components of the same
velocity, regardless of whether a manual input or an automatic maneuver
requests the thrust.

### Proposed thrust and drag model

Ordinary flight uses speed-dependent drag opposite the velocity vector.
Deceleration for a moving ship is `d0 + k * speed²`, with drag
zero at rest. The low-speed rate `d0` must be below the weakest propulsion
that should move the ship, including reverse and strafe. Under steady forward
thrust, ordinary top speed emerges where thrust balances drag. Choose
`k` for the stock ship's desired equilibrium and keep it independent of
engine thrust so upgrades can raise that speed. Braking adds thrust to the
same drag that acts during coasting and lateral maneuvers.

Cruise uses a separate drive that raises forward thrust against the same
radial drag, yielding a higher equilibrium. The ordinary-flight entry gate
uses an attainable fraction of ordinary forward equilibrium. Course steering,
the selected thrust ramp, and drag-only manual dropout follow the Flight
Range baseline below. Interaction-forced dropout remains a separate case.

Manual flight and active local autopilot use the same deterministic motion
model. The planner compares complete ordinary-flight and cruise arrival times,
including alignment, the thrust ramp, dropout, and final braking. Short legs
can brake before reaching cruise entry speed. Long legs can hold speed with
enough thrust to offset drag. For a fly-through corner, long inbound legs can
use an ordinary or cruise approach before entering the local turn. The corner
planner reserves thrust for drag compensation while changing the velocity.
The ship crosses the waypoint with nonzero velocity aimed along the outgoing
leg. Consecutive compatible map moves use one selected trajectory, with an
order boundary at each waypoint. The selected route retains its precise motion
and observable boundaries through save and load.

The numbered decision register records the earlier cap-based model, which
still applies to those selected motion plans when restored from a save.

#### Cruise thrust ramp

The TASK-139 playtest selected a four-second ease-in as the default for the
Godot Flight Range. The cruise drive engages at the ship's current speed and
eases from ordinary forward thrust to 20 times that thrust over four seconds.
Radial drag acts throughout, so the buildup changes how the ship accelerates
while the balance of peak thrust and drag determines its eventual cruise speed.
The half-second ramp remains available for comparison in the prototype.

The selected Flight Range baseline arms at full ordinary forward thrust and
engages cruise at the 90% maneuver threshold once alignment is ready, without
a separate spool delay. Cruise steers the course with a turn-rate multiplier
of maneuver threshold divided by current speed, capped at one. Dropping out
removes cruise thrust and lets ordinary drag slow the ship to the maneuver
threshold. In manual flight, **C** arms cruise, cancels arming, or starts
dropout. The existing throttle target is suspended during cruise. In throttle
mode, **X** clears the target and queues a full stop once drag has slowed the
ship through dropout. The automatic route uses the same thrust ramp and
drag-only slowdown before final braking.

#### System span and routine travel

Keep a **600–1,000 km outer span** for a populated system as the working scale.
Place routine destinations **5–50 km apart**, so the distance across the
entire system and the distance of an ordinary trip serve different pacing
goals. The outer span follows the existing [system-scale anchors](system-local-coordinate-scale.md#meaning-and-player-mental-model).

With the Flight Range trial settings, estimated straight stop-to-stop cruise
trips take about **49–82 simulated seconds at 5 km** and **2:20–4:08 at 50 km**
across the agile ship and freighter profiles. Those estimates include entry,
the thrust ramp, drag-only dropout, and braking to rest. They support the
routine spacing as a layout reference. Turning, docking, and gate traversal
can add time to actual routes.

The bundled ships use their authored **300 m/s stock ordinary equilibrium**
and **10 m/s² stock forward acceleration** to calibrate the drag curve.
The curve stays fixed as effective acceleration changes. For example,
doubling forward acceleration raises ordinary equilibrium to about **426 m/s**.
With the stock setup and a 20× drive, cruise equilibrium is about **1,355 m/s**.
The table uses production planner times for an aligned, straight leg from
rest to rest.

| Travel band | Bundled ship example |
| --- | --- |
| Precision approach, 50–250 m | About 7.5–17 simulated seconds. |
| Short local travel, 1–15 km | About 33 seconds at 1 km, 1:11 at 5 km, and 1:37 at 10 km. Cruise starts to compete near 15 km. |
| Medium travel, 15–50 km | About 2:20 at 25 km and 2:43 at 50 km. Cruise saves about 11 seconds at 25 km and 71 seconds at 50 km. |
| Long travel, 50–250 km | About 3:20 at 100 km and 5:10 at 250 km. |
| Outer system span, 600–1,000 km | About 9:29–14:26 at 1× or 57–87 seconds at 10×. |

The **5–50 km** routine spacing spans ordinary local trips and medium trips
that benefit from cruise. These estimates assume an aligned departure, the
90% gate, the four-second thrust ramp, drag-only dropout, and a fixed-heading
stop. They do not determine map geometry or change the outer span.

#### Independent directional thrust

Manual flight and autopilot can use full longitudinal and lateral thrust at
the same time. Each axis uses its own directional limit. For example, pressing
**W + Q** applies full forward thrust and full left thrust, and an automatic
maneuver can use the same combination. The resulting diagonal motion may
settle at a slightly higher total speed than forward-only flight as the combined
thrust balances drag.

A ship normally authors one engine rating. Forward thrust uses that rating,
and the default reverse and lateral strengths derive from it. Ship and engine
designs can override individual forward, reverse, left, and right strengths
for distinctive handling. Manual flight and autopilot use the same effective
strengths. The default ratios, content schema, and mapping from existing ship
definitions remain open for tuning and implementation design.

#### Main-game integration

Manual flight and order execution need one deterministic thrust-and-drag
evaluator. Automatic planning predicts maneuvers with that same evaluator,
and the movement owner publishes the committed trajectory to observation and
interaction systems. Planning should retain event boundaries for the owner
without scheduling one event per integration sample on long automatic legs.
Check the numerical result and planning cost before using the new profiles
across a populated system.

Use existing authored ordinary speeds as stock equilibrium references and the
20× cruise drive as the shared baseline. The first release can adopt the new
drag defaults directly because the game has no published content to migrate.
Manual cruise checks the ship's current nose against its velocity direction,
with no fixed world heading. An already selected maneuver restored from a
checkpoint retains its stored motion terms. New planning and manual inputs
use the session's declared motion policy.

```mermaid
flowchart LR
    content["Authored ship definition"] --> base["Validated base maneuver capability"]
    equipment["Installed equipment contributions<br/>TASK-068"] -.-> effective["Effective live capability"]
    base --> effective
    intent["Destination and optional heading intent"] --> planner["Deterministic maneuver planner"]
    effective --> planner
    planner --> motion["Authoritative scheduled or fine-grained motion"]
    motion --> state["Committed position, velocity, and heading"]
```

## Decision register

The numbered statements below define the complete design contract. They do not
authorize implementation.

### Capability and content model

1. Content authors directly specify player-comprehensible base acceleration and
   turn-rate limits. Maximum-speed caps are also authored. Directional
   acceleration and default passive deceleration derive from those values as
   described below.
2. The initial ship-design maneuver fields are base mass, base
   acceleration, optional custom passive deceleration, maximum sub-cruise
   speed, cruise speed, turn rate, and moving-spool duration. Heading is live
   ship state and an optional scenario or materialization input, not a property
   shared by every instance of a design. Physical thrust and torque are not
   authored because the simplified model consumes acceleration limits directly.
   The initial built-in starter ship and development preview courier each
   author a 10,000-kilogram base mass, 10 meters per second squared base
   acceleration, no custom passive deceleration, 300 meters per second maximum
   sub-cruise speed, 1,000 meters per second cruise speed, 45 degrees per second
   turn rate, and 10,000-millisecond moving spool.
3. Author mass as positive whole kilograms and durations as
   positive whole milliseconds. Author speeds in meters per second,
   accelerations in meters per second squared, and angular values in degrees or
   degrees per second using invariant decimal strings with at most three
   fractional digits. Resolve them without binary floating point into integer
   millimeters-per-second, millimeters-per-second-squared, and millidegrees.
   Validation rejects zero or negative capabilities, non-exact conversion, and
   any value whose worst-case checked `Int128` calculations can exceed the
   established coordinate or time envelopes.
4. Cargo and damage do not change maneuver mass, and fuel is not modeled.
   Equipment may change mass. Greater effective mass causes slower velocity
   change. An equipment installation, removal, activation, or
   deactivation first materializes the ship at the commit timestamp, then
   publishes the new effective capability revision, invalidates its remaining
   maneuver schedule, and replans. A reduced speed cap never clamps velocity;
   the ship enters a legal braking phase.
5. A ship passively decelerates when no thrust is applied, and content may
   specify a custom rate. Treat authored acceleration and custom
   deceleration as the unmodified ship's rates at its authored base mass. Use
   25 percent of base acceleration when custom deceleration is absent. Scale
   both acceleration and deceleration by `baseMass / effectiveMass` after
   equipment contributions. A custom deceleration replaces the 25-percent
   default before mass scaling.
6. Maximum speeds are authored caps that equipment may modify.
   Retain exactly two magnitude caps: cruise speed and maximum sub-cruise speed.
   The sub-cruise cap applies to the complete velocity vector in every
   direction. Capability changes above the new cap trigger braking rather than
   instantaneous velocity loss.
7. Content authors provide one base acceleration value. Forward
   primary acceleration uses 100 percent of the effective value. Reverse and
   lateral precision acceleration use 10 percent. Treat 10 percent as a
   versioned maneuver-policy constant rather than a per-design field.
   Percentage and mass-scaling calculations retain an exact rational value only
   within capability resolution. Publish each derived acceleration immediately
   afterward as whole millimeters per second squared by rounding to the nearest
   unit; an exact half-unit tie rounds upward because these rates are
   nonnegative.
8. Rotation does not consume translational acceleration budget.
   Simultaneous forward and precision translation share one elliptical budget:
   normalized forward use squared plus normalized precision use squared may not
   exceed one. The precision vector itself has one magnitude limit, preventing
   diagonal thrust from receiving a free increase. In ship-relative axes,
   positive lateral precision points right, clockwise from the ship's forward
   heading.
9. Equipment may modify any maneuver property, including mass.
   `TASK-068` supplies typed contributions addressed by stable maneuver
   capability keys. For each key, sum flat deltas and basis-point modifiers in
   stable equipment-instance order, then apply the combined modifier once and
   validate the result. Do not use a generic string property bag, arbitrary
   callbacks, or order-dependent chained multiplication. New typed capability
   keys may be added without changing this composition contract.
10. Increment the content-document schema when ship-definition
    structure changes, the maneuver behavior version when formulas or profile
    rules change, and the checkpoint schema when encoded live maneuver state
    changes. Canonical content fingerprints automatically cover every new
    field. Built-in content migrates with the schema. Saves retain qualified
    design references and compatibility metadata; incompatible historical
    references migrate through `TASK-037` or reject before session publication.

### Heading, turning, and translation

11. Store heading as integer millidegrees in the canonical range
    `[0, 360000)`. Zero degrees points along positive system X, or east, matching
    the existing formation convention. Positive rotation is clockwise. Accept
    an authored 360 degrees as equivalent input but canonicalize it to zero.
    Use shortest-arc turning; an exact 180-degree tie turns clockwise.
12. A newly created ship with no specified heading defaults to 0 degrees.
    Static-scenario ship instances and runtime materialization
    requests may provide the optional heading. The ship design does not.
    Validation uses question 11, and a save restores the exact canonical live
    heading rather than applying the creation default again.
13. A zero-distance maneuver with a requested final heading turns
    in place and completes within the one-degree heading tolerance. Without a
    requested heading it completes immediately only when the ship already meets
    terminal velocity tolerance. Otherwise it brakes first. Any unavoidable
    translation caused by existing velocity remains authoritative; the command
    does not teleport the ship back to its starting point.
14. Turn rate is directly authored, independent of speed, mass, and moment of
    inertia. Turning changes heading without changing velocity. No
    thrust state further constrains turn rate. A ship may turn at its effective
    cap while applying any valid translational thrust.
15. A ship may use primary thrust while turning. Rotation and
    translation evaluate independently. Translation uses the shared envelope
    from question 8 relative to the heading at that instant; the piecewise
    planner splits a segment whenever changing heading changes the selected
    acceleration vector. Project heading-relative thrust into system-local axes
    with deterministic fixed-point CORDIC. Use a Q2.62 direction vector and a
    fixed nanodegree arctangent table, preserve exact cardinal axes, and publish
    acceleration components with normal signed rounding. Resolve a nonzero
    system-local displacement back to its canonical millidegree course through
    inverse CORDIC vectoring and normal angular rounding; a zero displacement
    has no course heading.
16. A maneuver consists of a deterministic sequence selected from
    turn, accelerate, capped-speed travel, coast under passive drag, active
    brake, and terminal settle phases. Each phase has constant acceleration and
    angular rate and an exact scheduled boundary. Interruption materializes
    position, velocity, and heading at the interruption timestamp, invalidates
    all later phases by generation, and replans rather than resuming a stale
    phase list.
17. Passive drag reduces speed when no thrust is applied. It acts
    directly opposite velocity at the effective constant deceleration rate,
    never changes heading, never reverses velocity, and becomes exact zero at
    the scheduled stop time. It does not apply while commanded translational
    thrust is active and therefore does not stack with active braking.
18. Fastest arrival and shortest path are both supported maneuver objectives.
    Fastest arrival is the default for ordinary move orders. The
    order or controller supplies an explicit policy identity when choosing
    otherwise, and that choice remains with the replaceable plan. Fastest ties
    prefer shorter path; shortest-path ties prefer earlier arrival; remaining
    ties prefer fewer phases and then a stable maneuver-profile key.
19. Precision thrust may preserve heading, and an order may request a final
    heading. When no final heading is requested, heading is
    unconstrained. The selected plan retains whatever heading its final phase
    produces rather than adding a turn that does not advance the chosen
    objective. As a temporary policy, an exact-rest move of at least 50 meters
    whose current heading differs from its resolved course turns before
    precision translation when exact-course primary thrust is unavailable.
    This provisional threshold will be replaced by a rule derived from ship
    size when that model is defined.
    For a moving start whose new course differs by more than the existing
    one-degree heading tolerance, begin shortest-arc rotation immediately while
    applying ordinary precision braking along the current velocity vector.
    Turning never rotates or snaps velocity. Cruise interruptions retain their
    dedicated twice-primary-acceleration brake to sub-cruise speed before
    precision braking continues. Rotation and braking have independent physical
    boundaries: a completed turn holds heading while braking finishes, and a
    completed brake holds position while the turn finishes. Continue from that
    exact stopped, rotated state with the existing bounded destination planner.
    Internal waypoint continuations do not restart this initial course-turn
    policy. The optional terminal heading remains a separate arrival constraint.

### Arrival, short moves, and cruise transitions

20. Arrival uses tolerances of 1 meter, 1 meter per second, and 1 degree when a
    final heading is requested. A terminal destination
    targets zero velocity and has no heading constraint unless one is supplied.
    A queued intermediate waypoint is a fly-through transition: when the next
    destination is known, the combined plan passes within 1 meter and continues
    without applying terminal velocity or heading tests. At a noncollinear
    waypoint, the ship changes velocity before the crossing so its nonzero
    velocity vector is aligned with the outgoing leg at the waypoint. The
    complete-route plan selects the crossing speed under its
    maneuver objective. If no admitted next destination exists at planning
    time, the destination is terminal. Queue changes invalidate and replan from
    the committed state.
21. Very short terminal moves use a triangular profile that omits
    capped-speed travel: accelerate only until the deterministic switch point,
    then brake. If current velocity already places the ship beyond that switch
    point, brake immediately. The terminal settle rule commits exact zero only
    after all applicable arrival tolerances pass, so the planner never toggles
    repeatedly around the destination. If full-rate thrust cannot produce a
    representable millisecond schedule, lower all-direction precision thrust
    and select the shortest admitted two-phase duration that respects both the
    acceleration and complete-vector speed caps. This is an ordinary analytic
    plan, not a return to authored constant travel duration.
22. Cruise-versus-sub-cruise comparison includes turning, acceleration,
    braking, and final heading. Build both candidates under the
    currently selected maneuver objective, then compare their complete arrival
    timestamps. Cruise is eligible only when its candidate arrives strictly
    earlier. A tie stays sub-cruise and avoids unnecessary spool state.
23. The braking model calculates the latest safe braking point from
    velocity, effective deceleration, turn time, and arrival tolerance. It
    applies acceleration opposite velocity, does not stack passive drag with
    active braking, commits zero velocity after terminal tolerances are met, and
    retains full speed on unplanned cruise dropout while beginning the dedicated
    two-times-primary braking phase toward maximum sub-cruise speed.
24. Replanning first materializes exact position, velocity, and
    heading from the active phase at the commit timestamp. It retains the
    current effective-capability revision for that materialization, then applies
    any committed capability change, advances the motion generation, and
    invalidates remaining phase and arrival events. Applied thrust is a phase
    instruction rather than independent momentum state, so the new plan chooses
    the next thrust vector from the materialized kinematic state.
25. General movement owns reaching a requested position, velocity,
    and optional heading with ordinary precision thrust. `TASK-051` owns docking
    access, approach corridors, reservation and queueing, capture envelopes,
    attachment, cancellation, and failure. Docking requests ordinary maneuver
    goals through the same planner and does not create a second movement engine.

### Scheduling, deterministic execution, and persistence

26. Ordinary turns, acceleration, passive deceleration, braking, and short moves
    remain analytically scheduled. A domain-owned interaction
    activates fine-grained movement only through the swept-entry contract from
    completed `TASK-019`. Entry materializes state and invalidates the schedule;
    exit commits one stable kinematic state and builds a new analytic schedule.
    Observation and rendering never activate fine-grained movement.
27. `TASK-089` defines no global movement timestep. Each consuming
    interaction domain owns a positive integer-millisecond, behavior-versioned
    step as required by `TASK-019`. It applies the same fixed-point kinematic
    equations and phase-boundary rounding used by analytic movement. A
    single-thread reference result must match every supported worker count,
    partition, batch layout, and evaluation completion order.
28. Preserve the existing event-phase spine. Physical maneuver
    boundaries materialize first; state and spatial indexes update second; all
    due interactions evaluate from that stable view; validated interruption,
    capability, order, and replan effects commit in stable owner-defined key
    order; new event proposals then receive agenda sequences; semantic facts
    commit last. Stale generations are defined no-ops and never reopen an
    earlier phase.
29. Save each ship's system and position, velocity vector, heading,
    active motion mode, maneuver objective, motion identity and generation,
    capability revision, current phase with its start state and timestamps,
    remaining canonical phase plan, order linkage, and pending event keys.
    Restore base definitions and installed equipment by compatible reference and
    validate that they reproduce the saved capability revision. Spatial indexes,
    stopping forecasts, cruise comparisons, and presentation interpolation are
    derived and rebuilt.
30. Emit semantic facts for maneuver start or replacement,
    interruption with typed reason, cruise entry and dropout, and destination or
    waypoint arrival. Do not emit facts for every internal phase boundary.
    Diagnostic snapshots expose exact position, velocity, heading, motion mode,
    objective, current phase, capability revision, and expected next boundary.
    Presentation receives exact details for player-controlled ships and only the
    observer-safe movement projection permitted by completed `TASK-020` for
    other ships.
31. Implementation increments the content-document schema,
    maneuver behavior version, runtime-policy manifest, checkpoint/save schema,
    and affected scenario and benchmark digests. Increment only the boundaries
    whose encoded or authoritative meaning changes. Disposable built-in content
    migrates directly; supported historical saves use deterministic migrations
    or fail compatibility validation before any owner is constructed.
32. Required evidence covers strict content validation and
    canonicalization; mass and equipment scaling; directional thrust envelopes;
    heading normalization and shortest-arc ties; every maneuver phase; short
    triangular moves; fly-through waypoints and terminal arrival; planned and
    forced cruise dropout; interruption and stale-generation no-ops;
    checkpoint/restore continuity; numeric envelope boundaries; and equal
    authoritative results across worker, partition, and batch layouts.
    Benchmarks cover many independently scheduled ships, one crowded system,
    repeated replanning, and bounded promotion into active interactions while
    retaining the single-thread reference path.

## Implementation outcome

The separately tracked `TASK-090` completed the accepted analytic maneuver
scope:

1. extended the format-neutral ship-definition model and strict content adapter;
2. validated and resolved immutable base maneuver capabilities;
3. added authoritative live maneuver state and deterministic planning;
4. integrated sub-cruise movement with spool, cruise, commands,
   facts, snapshots, checkpoints, and saves;
5. migrated built-in content and compatibility versions; and
6. proved the single-thread reference path and supported parallel layouts with
   focused tests and benchmark evidence.

TASK-073 supplies observer-safe non-player projection: current captured
position, velocity, and heading without private maneuver or order state.
Installed-equipment capability contributions, interaction-owned fine-grained
activation, and saved-reference migration retain their existing ownership in
`TASK-068`, `TASK-071`, and `TASK-037`.
