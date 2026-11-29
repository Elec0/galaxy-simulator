# Initial roadmap

[Documentation index](../README.md) · [Task list](../task-list.md) · [Technical direction](technical-direction.md) · [Vision](vision.md) · [Scale targets and benchmarks](../validation/scale-and-benchmark-targets.md)

## Phase 1: Headless economic loop

Build a small deterministic scenario containing a few connected locations, resource production, industrial processing, cargo transport, and final construction.

Success means materials move through a complete chain and shortages have understandable causes.

The scenario, rules, invariants, and acceptance criteria are defined in the [Phase 1 simulation specification](../validation/phase-1-simulation-spec.md).

## Phase 2: Persistent ships and orders

Represent individually owned ships with cargo, destination-based orders,
authoritative system-local spatial state, and scheduled travel. Add
player-issued commands and basic autonomous logistics without exposing
path-selected legs in order payloads.

Success means one command model can control both a single ship and a small group.

## Phase 3: Minimal map application

Render the galaxy topology and individual system spaces, including connectors,
ships, stations, selections, planned travel, and time controls. Expose enough
state to inspect what each entity is doing.

Success means the headless scenario can be understood and influenced through the map.

## Phase 4: Faction planning and conflict

Add competing faction priorities, military construction, patrols, attacks, losses, and replacement demand.

Success means a logistical disruption changes a faction's achievable plans without scripted outcomes.

## Phase 5: Scale and pacing evaluation

Run increasingly large galaxies at multiple requested simulation speeds. Profile bottlenecks and refine event scheduling, indexing, storage, and update frequency.

Success criteria require accepted scale and simulation-speed targets. The
current `TASK-024` proposal is in
[Scale targets and benchmark architecture](../validation/scale-and-benchmark-targets.md).

## First vertical-slice test

The initial slice should demonstrate a complete causal story:

1. Resources are extracted.
2. Freighters deliver them to production.
3. Components reach a construction facility.
4. A faction orders and builds a ship for a stated reason.
5. Disrupting one link delays construction and changes faction behavior.
6. The UI explains the resulting shortage and decision.

## Deferred work

- Large content catalogs
- Detailed faction personalities
- Narrative campaigns
- Advanced diplomacy
- Modding support
  - Design how mod authors can supply and run migrations for saves affected by
    a change to their package. Follow the [save migration contract](../architecture/save-format-and-migration.md#schema-versions-and-migrations)
    so a migration creates a new save and preserves the original. This work is
    deferred beyond TASK-037.
- Final visual style
- Multiplayer

These should not precede evidence that the core simulation and command loop are enjoyable.
