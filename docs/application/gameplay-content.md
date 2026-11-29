# Gameplay content and static new-game composition

[Documentation index](../README.md) · [Task list](../task-list.md) · [Gameplay integration](../architecture/gameplay-integration.md) · [Initial roadmap](../direction/roadmap.md) · [Save format and migration](../architecture/save-format-and-migration.md)

## Purpose

Galaxy Command needs authored definitions and static starting worlds without
making JSON, Godot resources, CLR types, display text, or filesystem order part
of simulation authority. The same production path must support built-in content
and possible future externally supplied content, while keeping general modding
and executable scripts deferred.

This document defines the content categories, initial physical format,
format-neutral loading boundary, stable authored identity, deterministic
package composition, validation behavior, and trust boundary selected by
`TASK-023`.

**Decision status:** Accepted by the project owner.

**Implementation status:** `TASK-023` completed the design. `TASK-063` completed
the format-neutral loading pipeline, JSON adapter, common production
validation, immutable catalogs, and headless validator. `TASK-048` completed the
built-in package, minimal static new-game composition, and production Godot
startup integration. `TASK-037` owns save compatibility and saved-reference
migration. Embedded save-policy definitions have not yet migrated to this
content boundary.

`TASK-073` stage 2 uses content document schema 3 for definitions and scenarios;
package manifests remain schema 1. Each ship definition requires an exact
unsigned integral `sensorRadiusMeters`, with zero covering only the source
position. Static scenarios require an explicit `playerCommandSource` alongside
`playerPrincipal`; actor control and asset ownership remain independent. The
built-in starter ship and development preview courier use the owner-approved
10,000-meter radius. Missing older capabilities are rejected rather than given
implicit defaults; historical content/save compatibility remains `TASK-037`.

TASK-095 advances definition and scenario documents to schema 4 while retaining
package manifest schema 1. Ship definitions require an explicit unsigned
`pickupRangeMeters` independently of sensor radius. Sensor-deployable definitions
declare `capacityCost`, `deploymentRangeMeters`, and `sensorRadiusMeters` under
the `sensor-deployable` kind. A ship's optional `cargo` array names one selected
qualified deployable definition per initial discrete item, including repeated
keys for multiple instances. Initial cargo must fit before setup is published.
No stock or capability is inferred from omitted fields. The actual initial
satellite content and its reference sources are recorded in the
[deployable design](../systems/sensor-deployables.md#initial-content-adaptation-and-delivery).

TASK-105 advances definition and scenario documents to schema 5, retaining
manifest schema 1 and every existing built-in and preview gameplay value. The
[station package vocabulary](../systems/stations.md#accepted-package-adapter-vocabulary)
adds explicit station/module/material definitions, construction capability,
recipes and station loss policy. Provider selections require authored economic
timing and the host's shared navigation binding. Definition loading creates no
starting stations, stock or economic facilities. TASK-118 adds explicit
`startingStations` scenario origins with empty station-owned inventories and
three development-preview stations for dialogue exercises. Modules, stock and
economic providers remain outside this preview setup. TASK-037 retains
older-schema migration.

## Decisions at a glance

| Question | Decision |
| --- | --- |
| Do built-in and external packages use different paths? | No. Production built-in content uses the same adapters, validation, resolution, canonicalization, and catalog construction as any future external package. |
| What is the initial physical format? | Strict UTF-8 JSON in ordinary package directories. Parsing and writing remain behind a replaceable format adapter. |
| What becomes simulation input? | Format-neutral validated content models and immutable resolved catalogs, never JSON nodes, JSON property order, file order, or paths. |
| What is declarative content? | Reusable immutable definitions such as ship designs, principals, standing policies, materials, and later item or equipment definitions. |
| What is static scenario composition? | A new-game description that selects definitions and declares concrete starting systems, topology, facilities, inventories, principals, ships, relationships, and policy configuration. |
| How are definitions identified? | By a qualified key containing package ID, content kind, and local ID. Runtime numeric IDs remain separate. |
| Are definition values copied into saves? | No. A save keeps qualified references and compatibility metadata. Definitions are resolved from packages on disk before restoration. |
| Can packages implicitly override one another? | No. Duplicate qualified keys are errors. Load order never grants replacement rights. |
| Can content change inside a running session? | No. Resolution publishes one immutable catalog before session creation or restoration. There is no authoritative hot reload. |
| Is external executable content supported initially? | No. Packages cannot load scripts or assemblies. Compiled behavior is limited to registered trusted kinds and behavior versions. |
| How is content validated? | Headlessly, with bounded strict parsing followed by common format-neutral validation and complete reference resolution. No failure publishes a partial catalog or session. |

## Content categories

### Compiled behavior

Compiled behavior implements algorithms and authoritative workflows. Current
examples include navigation planners, travel-time estimators, orchestration,
validation, and deterministic policy implementations.

Compiled behavior is not authored data. A content package may select a
registered behavior kind and supply validated configuration, but it cannot name
a CLR type, load an assembly, or introduce executable code. Any behavior that
can affect future authoritative results retains a stable kind and behavior
version as required by the save boundary.

### Declarative authored definitions

A declarative definition describes a reusable kind of thing. Current and
already planned examples include:

- ship and construction designs;
- material definitions;
- principal definitions;
- standing policies;
- item definitions designed by completed `TASK-041` and implemented by
  `TASK-069`, plus equipment definitions owned by `TASK-068`;
- later dialogue, objective, and other authored definitions after their owning
  tasks establish the corresponding domain contracts.

Definitions are immutable after catalog resolution. They may reference other
definitions by qualified content key. They do not contain live entity IDs,
current quantities, pending work, allocator state, or other session authority.

### Static new-game scenario composition

A static scenario describes one starting world. It selects reusable definitions
and declares concrete initial instances and relationships, including:

- systems, connector topology, and starting positions;
- the player principal and other starting principals;
- starting ships, facilities, inventories, and stored quantities;
- production and construction capabilities;
- initial relationships and construction orders;
- selected registered policy kinds and their initial configuration.

The distinction is that a ship-design definition states what a kind of ship is,
while a scenario states that a particular owner begins with one instance of
that design at a particular position.

Scenario composition is input to new-session creation, not continuing runtime
authority. Once validation creates a session, authoritative owners hold the
resulting mutable state. Loading a save restores those owners directly and does
not rerun the starting scenario.

### Authored connector topology

A static scenario may additionally declare its public connector topology with
the paired `connectorEndpoints` and `transitConnections` arrays. A scenario
that declares either array must declare both. Scenarios that declare neither
retain an empty connector topology.

Each `connectorEndpoints` entry has `id`, `system`, `x`, and `y`. The endpoint
identity is scenario-local, its system must be declared by the same scenario,
and its coordinates are exact integer system-local positions. Each
`transitConnections` entry has `id`, `sourceEndpoint`, `destinationEndpoint`,
and positive integer `durationMilliseconds`. Both endpoint references must
resolve in the same validated scenario and must belong to different systems.

Connections are directed. A bidirectional connector is authored as two
explicit connection entries, one in each direction. The loader assigns compact
runtime endpoint and connection identities by stable ordinal authored ID,
constructs the existing immutable `ConnectorTopology`, and rejects the entire
scenario if any entry is malformed, unresolved, duplicated, non-positive, or
otherwise violates topology invariants. The authored strings and loader-assigned
numeric IDs are separate from display names, save compatibility, and render
ordering.

Connector endpoints and connections become immutable records in the
presentation-safe world snapshot. The accompanying `galaxyLayout` remains
separate presentation-only scenario data: it locates declared systems in the
galaxy view but does not enter simulation authority, checkpoints, saves, or
`GamePresentationSnapshot`.

Procedural new-game generation is separate `TASK-047` work. A future generator
must produce the same format-neutral new-game composition and pass the same
validation and session-creation boundary as a static scenario.

### Presentation and localization resources

Player-visible wording, icons, and layout are not content identity or
simulation authority. Declarative definitions may refer to stable presentation
resource keys.

Each player-visible definition should also carry a required invariant fallback
string in the format-neutral definition model. Headless runners, validators,
tests, and diagnostics can use that string without loading Godot or localized
presentation resources. A presentation client prefers the selected localized
resource and falls back to the invariant string when necessary.

The fallback string is diagnostic and presentational data. It is not used for
identity, ordering, equality, deterministic decisions, compatibility, or saved
state. [Internationalization and localization](internationalization-and-localization.md)
defines locale selection, resource layout, formatting, pluralization, font
coverage, and other localization behavior under completed `TASK-045`.

### Executable scripts

External executable content is not supported by the initial package format.
The JSON adapter rejects executable entries, and the loader never loads package
assemblies or invokes package-supplied code.

`TASK-017` may later select a constrained declarative language or sandboxed
runtime. That work must define triggers, approved effects, scheduling,
persistence, capability limits, and save continuity without weakening this
package-validation boundary. Script randomness uses the scoped capability
contract in [Deterministic randomness and stream ownership](../architecture/deterministic-randomness.md)
rather than introducing a separate generator or exposing the root seed.

## Package and physical format

The initial package is an ordinary directory with one required manifest,
explicitly listed content documents, and optional presentation assets. The
loader does not discover authoritative documents through directory enumeration.
Archive distribution, dependency downloading, a mod manager, and a complete
mod SDK are deferred.

The manifest's `packageVersion` is a string of three unsigned decimal
components in `major.minor.patch` form. Older manifests can omit it and
retain an unspecified release version. Package dependencies name package IDs.
Every external definition reference, including a scenario reference, requires
a direct dependency on its target package.

The initial adapter reads and writes strict UTF-8 JSON. Its reader rejects:

- invalid UTF-8;
- duplicate properties;
- comments and trailing commas;
- unknown current-schema properties;
- invalid numeric representations;
- documents, strings, collections, or nesting beyond configured bounds.

The writer emits stable human-readable JSON for authoring and tooling, but its
property order is presentation only. Accepted reader input may reorder
properties without changing the resulting neutral model or canonical catalog.

JSON is not the content architecture. JSON tokens and document nodes exist only
inside the adapter. A future physical format may replace JSON or coexist with
it by producing and consuming the same format-neutral source models. It must
then use the same validation, resolution, canonicalization, catalog
construction, and session-creation path.

```mermaid
flowchart LR
    json["Strict JSON adapter"] --> source["Format-neutral source models"]
    future["Future format adapter"] -.-> source
    source --> validate["Bounded domain validation"]
    validate --> resolve["Reference and dependency resolution"]
    resolve --> canonical["Canonical content set"]
    canonical --> catalog["Immutable runtime catalogs"]
    catalog --> session["New session or save restoration"]
```

Source locations may accompany neutral models for diagnostics, but they do not
participate in equality, ordering, canonical fingerprints, catalogs, or
simulation authority.

## Stable authored identity

Every authored definition has a qualified content key with three components:

```text
package-id / content-kind / local-id
```

For example:

```text
galaxy-command.core / ship-design / freighter-mk1
```

The components use a documented constrained lowercase ASCII syntax and cannot
contain the separator. `content-kind` is a stable registered domain token, not
a CLR type name. The logical key remains three typed components even when a
physical adapter serializes it as one string.

Display names, fallback strings, file paths, array positions, runtime numeric
IDs, load order, and assembly names are never definition identity. Runtime
owners may use compact typed numeric IDs after scenario composition resolves
content keys deterministically, but retain the qualified definition reference
where later save restoration must resolve the authored definition.

## Loading and deterministic composition

Content is loaded from disk whenever the application resolves packages for a
new game or attempts to load a saved session. Resolution then publishes an
immutable in-memory content set for that session. Runtime catalog lookups do not
repeatedly read files, and packages cannot change the authority of an already
running session through hot reload.

The production pipeline performs these stages:

1. Read the explicitly selected package manifests.
2. Parse each declared document through its physical-format adapter.
3. Apply bounded structural and domain validation to neutral source models.
4. Resolve the complete dependency graph and every cross-document reference.
5. Reject missing or undeclared dependencies, dependency cycles, and
   collisions in package, definition, and scenario IDs. Report each
   conflicting manifest or document entry within the diagnostic limit.
6. Canonicalize definitions and scenarios by stable domain keys, never input
   or worker completion order.
7. Construct immutable catalogs and validate the selected static scenario
   against them.
8. Publish the complete resolved content set once, or publish nothing.

Packages may add definitions and reference declared dependencies. They cannot
implicitly replace or patch another definition. Dependency order does not grant
override priority. Explicit replacements and saved-reference migrations remain
`TASK-037` decisions.

Read-only parsing and validation may be batched, but diagnostic order,
canonical models, fingerprints, and catalogs must be identical across worker
counts, partitioning, document order, and completion order. A single-thread
reference path remains required.

## Save and compatibility boundary

Declarative definition bodies are not copied into save state. On load, the
application first resolves the required packages from disk, then uses the save's
qualified references and compatibility inventory to resolve the exact
definitions needed by authoritative owners. Missing, changed, or incompatible
content rejects the load before any owner is constructed or session published.

The running session stores mutable authoritative state and references to
immutable definitions. A save stores that mutable state, the necessary
qualified definition references, and compatibility metadata. It does not store
ship-design recipes, principal display metadata, standing-policy thresholds,
or other declarative values merely to avoid loading their packages.

The in-memory runtime-policy checkpoint retains complete owner input values.
The save wire format replaces authored copies with qualified references to the
immutable catalog. Registered compiled policy kinds, behavior versions, and
authoritative configuration outside authored definitions remain subject to the
runtime-policy manifest.

Three version concepts remain separate:

- the content-format schema version used by an adapter to interpret document
  structure;
- the package or catalog version used for authored-content compatibility;
- the compiled behavior version identifying an authoritative algorithm.

The resolved set retains manifests and document locations for diagnostics.
Catalog and package fingerprints describe canonical authored content. A
separate gameplay fingerprint covers each definition's qualified key,
direct reference keys, and gameplay values. It excludes fallback text and
dialogue presentation fields. Definition fingerprints exclude package versions,
scenario bodies, and source paths. The save compatibility inventory uses
these fingerprints across the transitive references required by a save. The
[pre-release save policy](../architecture/save-format-and-migration.md#pre-release-save-policy)
defers historical migrations until a supported released save needs one.

### TASK-037 implementation slices

Save admission resolves qualified definition references from the recorded
package set. Gameplay fingerprints distinguish the definitions needed to
continue a session from other authored changes.

1. **Catalog metadata and diagnostics (complete).** Catalog resolution retains
   package versions, dependencies, and diagnostic provenance, reports collisions
   in stable source order, and computes gameplay fingerprints per definition.
2. **Saved content inventory and references (complete).** The save envelope
   records a content inventory. Owner checkpoints use qualified references
   for authored definitions, including ship and maneuver designs, and retain
   runtime ID bindings, mutable state, and compiled policy configuration.
3. **Load admission (complete).** The host registry maps the saved package IDs
   to installed directories. The production catalog pipeline checks those
   manifests and loads their definition documents. Load verifies fingerprints
   and resolves typed definitions using saved bindings before isolated owner
   restore. The starting scenario is independent of continuation.
4. **Continuation and rejection (complete).** Headless coverage uses the
   production save-file store and package loader. It checks active maneuver
   continuation, relocated packages, edited unused content, collisions,
   missing or changed definitions, and unsupported development schemas.
   Diagnostic results are checked across input orders and worker counts.
   The desktop shell and player-facing recovery belong to `TASK-077` and
   `TASK-040`.

Approved compatibility decisions:

- Match gameplay fingerprints for saved definitions and their transitive
  references. Unused definitions, new-game scenarios, and presentation-only
  edits can change without invalidating a save.
- Resolve the package set recorded in the save. Newly enabled packages are
  outside that session's content set.
- Use `major.minor.patch` package versions as release metadata. A cross-package
  reference requires a direct dependency on its target package. Gameplay
  fingerprints govern save admission. Dependency version ranges are deferred.

## Headless validation and authoring workflow

The implementation must include a headless package-validation command. It uses
the production adapters and the complete production pipeline rather than a
weaker schema-only check. Given an explicitly selected package set and optional
static scenario, it must:

- validate manifests and every declared document;
- resolve dependencies and all content references;
- detect collisions and report both or all conflicting sources;
- construct the same immutable catalogs used by the application;
- validate the selected new-game composition when supplied;
- report bounded diagnostics in stable package, document, and neutral-model
  path order;
- optionally emit the resolved package order, qualified-key inventory, and
  canonical fingerprints for inspection.

The command performs no session mutation and does not require Godot. Its normal
workflow must support rapid edit, validate, and rerun cycles without archive
packaging, installation, or manual compatibility-version updates. Watch mode,
editor integration, and richer authoring tools may be added later without
creating a second validator.

Headless simulation runners also consume the resolved content catalogs and may
render invariant fallback strings for inspection. They do not need localized
presentation resources to explain the scenario or current state.

## Validation and failure behavior

All input is untrusted, including built-in packages. Validation distinguishes
physical-format errors from neutral-model structural errors, invalid domain
values, dependency failures, unresolved references, identity collisions,
unsupported executable content, and catalog or scenario invariant failures.

Diagnostics identify the package, declared document, and stable neutral-model
path when safe. They do not depend on exception text, JSON property order,
filesystem enumeration, hash iteration, or worker completion order. No failure
publishes a partial catalog, creates a partial session, advances an allocator,
emits a fact, or changes a running session.

## Implementation sequence

`TASK-063` completed slices 1 through 4. `TASK-048` completed slice 5.
`TASK-037` owns slice 6.

1. Define the format-neutral package, definition, scenario, reference, and
   diagnostic models without depending on JSON libraries or simulation-owner
   types.
2. Add the strict JSON adapter and stable writer for those models.
3. Implement common bounded validation, dependency and reference resolution,
   canonicalization, fingerprints, and immutable catalog construction.
4. Add the production headless validation command and focused malformed,
   collision, ordering, and cross-worker determinism tests.
5. Move built-in definitions and the minimal static new-game scenario through
   the production pipeline while retaining typed builders for focused tests.
6. Integrate qualified definition references with current-schema save
   compatibility under `TASK-037`, removing embedded declarative definition
   bodies from saved policy state.

Each slice must preserve a single production loading path. A test builder may
construct neutral models directly, but it cannot bypass validation, reference
resolution, catalog construction, or session invariants when claiming package
or scenario coverage.

## Deliberate exclusions

This decision does not define:

- generalized item, stack, and cargo implementation from `TASK-069`, following
  the accepted design from completed `TASK-041`;
- equipment, ship-slot, installation, and removal semantics from `TASK-068`;
- procedural new-game generation from `TASK-047`;
- script triggers, effects, persistence, or scheduling from `TASK-017`;
- localization mechanics from `TASK-045` beyond the recommended headless
  fallback-string boundary;
- current-schema content compatibility and saved-reference resolution from
  `TASK-037`, with released-save migration tracked by `TASK-126`;
- archive distribution, remote repositories, dependency downloading, signing,
  a mod manager, or a complete mod SDK;
- authoritative content hot reload or mutation of a running session;
- conversion of every focused unit-test fixture into a disk package.
