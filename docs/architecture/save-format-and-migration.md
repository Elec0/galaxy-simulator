# Save format, versioning, and migration

[Documentation index](../README.md) · [Task list](../task-list.md) · [Authoritative save boundary](authoritative-save-boundary.md) · [Concurrency and performance architecture](concurrency-and-performance.md)

## Purpose

A Galaxy Command save must preserve one completed authoritative checkpoint and
either restore that checkpoint exactly or reject it without publishing a
session. This document selects the encoded format, version boundaries,
migration rules, corruption handling, and filesystem commit protocol for
`TASK-022`.

The authoritative values and cross-owner invariants come from
[the save boundary](authoritative-save-boundary.md). This document does not
turn presentation snapshots or semantic facts into save authority.
`TASK-037` owns catalog identity, source provenance, and compatibility.
`TASK-126` tracks migration for supported released saves.

**Decision status:** Accepted. External editing is a supported use of the save
format, subject to the same complete validation as a game-written save.

**Implementation status:** `TASK-022` completed slices 1 through 4: strict
format mechanics, complete current-owner checkpoints, whole-session isolated
restore, and atomic file storage. Completed `TASK-116` supplies the typed
whole-session JSON bridge and exact selected-maneuver reconstruction, including
`TASK-119`.
`TASK-023` defines the content format, `TASK-063` supplies resolved catalogs,
and `TASK-048` supplies static new-game composition. `TASK-037` supplies
current-schema compatibility and qualified-reference resolution through the
headless save-file path. Desktop save and load controls belong to `TASK-077`.

`TASK-073` stage 2 advances the save envelope schema to 2 for player-observation
state. Its internal whole-session checkpoint retains the bound player principal
and command source, observation policy version, definition sensor radii, and one
bounded disclosure receipt per retained source fact. Receipts include historical
subject ownership and their approved safe payload; current sensor geometry is
rebuilt. Restore rejects missing or inconsistent observation state rather than
recomputing historical disclosure from current positions. No schema-1 migration
is registered here because the older schema lacks radii and disclosure
history.

## Decisions at a glance

| Question | Decision |
| --- | --- |
| What is stored? | One immutable whole-session checkpoint, never a sequence of commands or owner-specific partial saves. |
| What is the physical format? | One ordinary UTF-8 JSON document without a byte-order mark, written with a `.json` extension. |
| Why plain JSON? | Users can inspect and intentionally edit saves with standard text and JSON tools, and tests can define scenarios directly in the production format. |
| What is versioned? | The save schema uses one fixed development version before the first release and a monotonically increasing version after release. Runtime policy and content identities retain their own versions. |
| How are old saves loaded? | Before first release, only the current schema is supported. When a supported released save needs upgrading, a contiguous chain of deterministic, one-way schema migrations converts inert decoded data to the current schema before any runtime owner is constructed. |
| What happens to unknown future versions? | The load is rejected without attempting a best-effort interpretation. |
| How is a save committed? | Encode to a sibling temporary file, flush it, atomically replace the destination, then synchronize the containing directory where the platform supports it. |
| Is recovery automatic? | A previously committed backup may be offered explicitly, but the loader never silently substitutes, repairs, or partially restores corrupt data. |

## Layered format

Each stage in the selected load path must succeed before the next can run.

```mermaid
flowchart LR
    bytes["Bounded UTF-8 JSON file"] --> json["Strict JSON\ncurrent or historical schema"]
    json -->|Supported older release| migrate["Deterministic schema\nmigration to current"]
    json -->|Current schema| content["Recorded package resolution\nand compatibility"]
    migrate --> content
    content --> restore["Checkpoint validation\nand isolated restore"]
```

The migration stage applies to supported released saves that need upgrading.
The pre-release path goes from strict current-schema decoding to catalog
compatibility, checkpoint validation, and isolated restore. All failures occur
before a `GameSession` is published.

The file has no checksum, signature, compressed wrapper, or binary framing. A
checksum would make an intentional edit look corrupt unless the user also
recomputed hidden format metadata. The loader instead treats every save as
untrusted input and decides only whether its complete structure and domain
state are valid. A syntactically valid edit that still satisfies every
invariant is a valid save.

## Checkpoint JSON schema

The document root is one object with these required members in this emitted
order:

1. `format`, the exact string `galaxy-command-save`.
2. `schemaVersion`, a positive integer identifying the checkpoint schema.
3. `saveId`, a lowercase canonical UUID that identifies this save operation.
4. `capturedAtUtc`, an RFC 3339 UTC timestamp used only for display and support.
5. `displayName`, the nonblank player-visible name subject to the existing
   save JSON string and document limits.
6. `producer`, diagnostic build identity that never decides compatibility.
7. `scenario`, the authored static scenario identity as an object with
   `packageId` and `scenarioId`, or `null` when the session has no authored
   scenario identity.
8. `compatibility`, the runtime policy manifest, content inventory, and
   material and system identity bindings.
9. `checkpoint`, the complete authoritative owner sections defined by
   `TASK-014`.

`saveId`, `capturedAtUtc`, `displayName`, `producer`, and `scenario` are
envelope metadata. The scenario identity finds the authored galaxy layout
after checkpoint restore. It is carried forward on re-save. It does not
change continued simulation behavior. Compatibility is decided
only by the versioned policy and content identities inside `compatibility`,
never by a display version or CLR assembly version in `producer`.

The `checkpoint` object contains explicit named owner sections. The first
supported schema must cover engine progress, agenda, topology, lifecycle and
allocators, entities and inventories, spatial movement, actor control and
orders, relationships, command admission, fact continuity, construction,
economy, and transport. A runtime owner cannot participate in a supported save
until its authoritative section and direct restoration contract exist. Reserved
future owners are absent, not represented by guessed empty sections.

### Encoding rules

- Property names and discriminant tokens are case-sensitive ASCII.
- The reader accepts standard JSON whitespace and any property order. Duplicate
  properties, comments, trailing commas, invalid UTF-8, and non-JSON numeric
  tokens are rejected so the same file has one meaning in standard JSON tools.
- IDs, allocator positions, times, durations, quantities, coordinates, and
  other 64-bit integral domain values are base-10 strings in their full valid
  range. This avoids precision loss in common JSON tools.
- Enumeration values and union discriminants use stable lowercase tokens, not
  CLR type or member names. A discriminated value is an object with a required
  `kind` property and the fields defined for that kind.
- Authoritative floating-point values, if a future owner introduces any, must
  encode their exact IEEE 754 bits rather than a rounded decimal rendering.
- Collections whose order affects future behavior preserve that order.
  Logically unordered collections emit in their documented stable domain
  order. JSON object member order is never used as domain authority.
- The writer emits stable, human-readable JSON with two-space indentation,
  fixed property order, and one trailing newline. Reader acceptance never
  depends on matching that presentation.
- The current-schema reader rejects unknown properties. Historical readers
  recognize only the fields defined for their exact source version. This keeps
  misspellings and accidental partial upgrades from becoming silent defaults.

The production writer writes only the current schema. It never emits a legacy
version or an intentionally partial checkpoint. Loading an externally edited
save does not rewrite it automatically.

## External editing and scenario fixtures

External editing is an intentional part of the format. A technically capable
user may change authoritative values, identifiers, pending work, or policy
configuration. The edit is accepted only when the complete file passes the
same schema, compatibility, owner, allocator, and cross-owner validation as a
game-written save. There is no edit-only bypass, relaxed invariant mode, or
automatic repair.

Validation errors should identify a stable schema path and explain the violated
constraint without requiring a debugger. This is useful both to users repairing
an edit and to developers authoring a scenario. Documentation may describe
common fields, but the save schema remains versioned and is not promised to stay
source-compatible across releases. Deterministic migrations are the supported
upgrade path.

Tests may keep hand-authored or externally edited save fixtures for states that
are impractical to reach through gameplay. Such fixtures use the exact
production schema and loader. They do not gain fixture-only fields, privileged
constructors, skipped compatibility checks, or acceptance-only runtime owners.
Each fixture states the behavior it is intended to exercise and keeps only the
minimum authoritative state needed for that valid scenario.

## Pre-release save policy

Development builds keep one numeric save version and validate the current
structure and compatible content. A format change may invalidate earlier
development saves even when the numeric version is the same. The reader rejects
an older number as unsupported and an outdated structure as invalid. Loading
never rewrites or repairs the source. Update development fixtures to the current
format and cover continuation and rejection against that format.

The first public release establishes the save and catalog compatibility
baseline. A migration becomes necessary when a later incompatible change must
upgrade a supported released save. [TASK-126](../task-list.md#task-126)
tracks that work.

## Schema versions and migrations

Checkpoint schema versions are positive integers with no compatibility meaning
outside this format. After the first public release, increment the version for
changes to encoded structure or the meaning needed to reconstruct authority.
Changing derived views or diagnostics does not change the schema.

For a supported released save, load follows one exact path:

1. Parse only enough of the strict JSON root to obtain `schemaVersion`.
2. Reject zero, malformed, or newer-than-supported versions.
3. Decode the complete payload with the reader for that exact version.
4. Validate the source schema's structural requirements.
5. Apply every registered migration in order until the current schema is
   reached.
6. Validate the complete current schema and its content-independent reference
   structure.
7. Resolve compatible policies and content, validate every owner and
   cross-owner invariant, prepare isolated owners, and publish the restored
   session as specified by `TASK-014`.

Each migration is a pure function from one immutable inert schema model to the
next. It cannot read the clock, generate an ID, use randomness, enumerate an
unordered collection without sorting it, inspect machine configuration, access
the filesystem, call gameplay APIs, or mutate a live session. The migration
registry contains exactly one step from version `N` to `N + 1`; gaps and
branches are startup errors in the loader implementation.

A migration may add a value only when the old schema determines that value
unambiguously. If a new authoritative value cannot be derived without guessing,
the migration rejects the save with a stable incompatibility reason. Content
renames, replacements, and removals require explicit content-reference
migration after structural schema migration when a released save needs it.

Migration reads the source save without changing it. After the migrated
checkpoint passes validation, persist it as a new save with a new identity in
an unused slot. If the destination is already occupied, the migration commit
must fail without replacing it. The source remains intact whether migration
succeeds or fails. This applies to both schema and content-reference migrations,
including future mod-authored migrations.

Migration tests keep checked-in historical save fixtures. For each fixture
they assert the migrated current model, stable current writer output, rejection
of malformed variants, and continuation equivalence against an uninterrupted
session. File tests verify that successful migration creates a separate save
and that successful and failed attempts leave the source byte-for-byte
unchanged. Applying migrations on different worker counts or machines must
produce byte-identical current documents for the same output metadata.

## Validation and failure reporting

Decode and restore return typed results. User-facing text is mapped at the
application boundary and does not expose internal exceptions or arbitrary save
content. At minimum, failures distinguish:

- file missing or storage access denied;
- file too large, incomplete, or unreadable;
- wrong `format` discriminator;
- invalid UTF-8 or invalid strict JSON;
- unsupported checkpoint schema version;
- structurally invalid source schema or failed deterministic migration;
- unavailable or incompatible runtime policy;
- unresolved or incompatible content reference;
- invalid owner section or cross-owner invariant;
- unexpected internal decode, migration, or restore failure.

Errors identify a bounded schema path or stable owner/key when safe, but do not
echo arbitrary strings from the save. There is no salvage mode. No failure
publishes a partial session, advances an allocator, emits a fact, dispatches an
event, or mutates the currently running session.

Resource limits are checked before allocation where possible. The application
provides a maximum total file size, maximum JSON depth, maximum string length,
and bounded collection counts appropriate to the supported simulation scale.
Owner validation remains responsible for domain limits and reference
integrity.

## Filesystem storage mechanics

Encoding and checkpoint restoration operate on bounded streams and do not own
save-slot policy. The application-level file store commits one slot as follows:

1. Capture one immutable checkpoint at a completed healthy commit boundary.
2. Encode and validate the complete JSON document in memory or in an isolated
   temporary stream.
3. Create a uniquely named temporary file in the destination directory with
   exclusive access. Never follow a caller-supplied temporary-file path.
4. Write the complete bytes, flush application buffers, and request durable
   file synchronization.
5. If the destination exists, atomically replace it while retaining at most one
   previously committed sibling backup. Otherwise atomically rename the
   temporary file to the destination.
6. Synchronize the containing directory where supported, then report success.

The temporary file must be on the same filesystem as the destination so rename
or replacement is atomic. A failed commit leaves the prior committed save
intact and removes its own temporary file when safe. Startup may report stale
temporary files, but never promotes one automatically. Backup load is an
explicit user choice after the primary save fails validation.

Slot names are application data, not paths. The store maps a validated slot ID
to a configured save directory, rejects path separators and traversal, does
not follow symbolic links for final or temporary files, and never accepts an
absolute destination from decoded save content.

## Concurrency and determinism

Capture freezes admission and observes one completed aggregate boundary. The
codec may process already immutable owner sections in parallel only when final
section ordering and bytes are independent of worker completion order. The
single-thread reference writer and migrator remain mandatory.

Load performs decode, migration, content resolution, and owner preparation in
isolation. Parallel section validation is permitted only for read-only work;
diagnostics are sorted by stable schema path before return, and publication is
one deterministic commit after every section succeeds.

## Implementation slices

1. Implement and test the bounded strict JSON reader and writer, typed
   failures, and contiguous migration registry against an inert test schema.
2. Add internal immutable capture models and direct restore constructors for
   each currently admitted owner, validating each section independently.
3. Compose whole-session capture, cross-owner validation, isolated restore,
   and uninterrupted-versus-restored continuation tests.
4. Add the application-level atomic file store and failure-injection tests for
   short writes, failed flushes, interrupted replacement, corrupt primary
   files, and explicit backup selection.
5. Verify current-schema content compatibility, reference resolution, and
   continuation through the headless file path under `TASK-037`.

The first slice establishes editable format mechanics without pretending that
an encoded presentation snapshot is a save. Later slices remain blocked on an
owner if that owner cannot yet provide its complete authoritative capture and
direct restoration contract.

## Typed whole-session checkpoint bridge

`GameSessionSaveCodec` joins completed immutable capture to the strict JSON
format and isolated whole-session restoration. `Encode` produces an inert
current-schema document; `Decode` checks its envelope and reconstructs immutable
checkpoint values; `Restore` admits those values through
`GameSession.RestoreCheckpoint`. Decode alone does not qualify a document for
simulation. Only successful isolated owner and cross-owner validation returns a
session. Existing `SaveJsonCodec` and `SaveFileStore` provide bounded byte I/O
and atomic slot storage around this bridge.

Envelope metadata is supplied explicitly by the caller. Capture time must be
UTC, save identity uses a canonical lowercase UUID, and producer identity is
informational. None of these values selects runtime behavior.

The development schema uses version 6. The writer preserves a supplied nonblank
name and uses the same UTC timestamp text as `capturedAtUtc` when the name is
omitted or blank. Autosave callers omit the name to use that default. The reader
requires `displayName` and rejects missing, blank, or non-string values.
It also requires `scenario`. Earlier development files that lack that field
fail strict validation and remain untouched.

The schema retains a `compatibility.content` inventory of selected package IDs,
declared package versions, and gameplay fingerprints for the transitive
definitions the checkpoint references. It retains the assigned material IDs
and scenario-local system bindings. Runtime policy compatibility must match
`checkpoint.runtimePolicies` regardless of JSON property order.

Ship designs and principals carry qualified keys alongside their assigned
numeric IDs. Standing policies, station and module definitions, physical
definitions, sensors, and authored cargo and station loss policies resolve by
qualified key. The checkpoint still carries compiled behavior versions,
admitted operation state, selected maneuver plans, and historical disclosures.

Save admission loads the package IDs recorded in the save from a host-supplied
registry of installed packages. Each directory must declare the registered
package ID. The pipeline reads manifests and definition documents. Starting
scenario files are only needed for a new game.

The codec checks the recorded gameplay fingerprints and uses saved IDs to
materialize typed definitions from the resolved catalog. It then decodes the
owner sections, verifies that their references agree with the complete saved
inventory, and runs isolated owner validation. Catalog-backed tests may supply
already resolved definitions to the same checkpoint codec.

Moving-course replacement plans use maneuver behavior version 2. Their saved
payload retains the independent angular instruction,
optional cruise-dropout brake, precision brake, and nested destination
continuation. Restoration joins those exact instructions without planner replay.
Prior save schemas require an explicit migration registration; none is inferred
for this motion-policy change. Historical maneuver behavior version 1 is rejected
by the current runtime-policy compatibility check.

Dialogue extends the current save schema to version 4. Its owner section keeps
conversation allocation, unresolved nodes and recorded offers, structural use
and memory receipts, participant bindings, and selected move consequences.
Prepared moves are synchronous admission tokens and never survive a completed
capture boundary. Restore rebuilds dialogue directly without replaying starts,
choices, facts, or movement commands.

Current dialogue definitions are explicit external restore inputs. Saved
gameplay fingerprints cover graph structure, conditions, scopes, repeatability,
and consequence identity while excluding line text, choice labels, speaker
attribution, and localization resources. Missing or changed gameplay definitions
reject restoration. Presentation edits remain compatible. Historical participant
references resolve through their owning domain's current records and validated
removal receipts. Earlier development schemas are unsupported under the
pre-release save policy. Schema version changes do not silently supply missing
dialogue state.

### Frozen value contracts

The codec registers each admitted object, scalar, enumeration, and union in
`CheckpointJsonContracts`. Its fixed member lists bind to constructors and
retained init properties; reflection is only a binding mechanism. A document
cannot select CLR types, constructor names, or arbitrary properties, and there
is no automatic runtime type-discovery fallback. Derived getters and aliases
are reconstructed from their authoritative inputs. A newly added owner field
or union case requires an explicit schema review rather than silently changing
the serialized surface.

Domain scalar wrappers emit directly as strings. Signed and unsigned 64-bit
integers, 128-bit integers, and arbitrary-precision station progress values use
canonical base-10 strings without exponents, leading zeros, or a leading plus.
Versions, collection indices, and byte seed elements retain ordinary JSON
integer tokens. Qualified content keys use their validated external identity.
Dictionary values use arrays of `key`/`value` entry objects, ordered by numeric
domain identity or ordinal content identity; duplicate keys reject. Ordered
sequences retain their captured order.

Every enumeration and union uses its explicit lowercase token vocabulary. A
union's `kind` discriminant precedes its payload fields. When that payload
also has an authoritative `Kind` property, the field is named `valueKind` to
keep it distinct from the discriminant. Unknown tokens, unknown properties,
duplicate properties, and missing members reject. Nullable owners must still
be present explicitly. Null entries are accepted only where the declared
collection element contract permits them, with owner validation deciding
whether that inert value is admissible.

Both encoding and direct inert-document admission enforce the caller's JSON
depth and generic resource limits. The typed schema also has a depth ceiling
of 128. Invalid schema values report bounded paths before runtime admission;
owner failures remain distinct from unsupported schemas and incompatible
runtime policies. Diagnostics do not expose arbitrary unknown property names
or internal exception details.

### Exact active maneuver reconstruction

The in-memory movement checkpoint retains an
`ExecutableBoundedTerminalManeuverPlan`, whose evaluator is a delegate. That
delegate is not serializable authority. The bridge captures an inert
`ExecutableManeuverCheckpoint` instead: the selected kind, exact observable
phase schedule, and closed selected analytic payload. Payloads retain the
original concrete plan inputs, including braking target speed, heading,
waypoint transitions, and nested selected continuations.

Restoration constructs the selected evaluator and interaction geometry from
those inputs without invoking a planner, replaying commands, or sampling the
trajectory. It validates future phase joins, position, velocity, heading,
terminal arrival, and the permitted cruise velocity transitions. Saved
observable boundaries may split original phases but cannot remove or
reinterpret a physical boundary. Nested waypoint and dropout payloads restore
each child once before the parent is validated.

Position-only interaction curves are insufficient for this purpose: a
stationary turn changes heading while retaining its position. Reconstructing
the original analytic instructions preserves that rotation and all other
kinematic behavior rather than inferring it from range-query geometry.

### Continuation and rejection coverage

The bridge's coverage includes byte and atomic-file round trips, pending
movement and connector transit, production, transport and construction,
physical inventory replay, station work and destruction, cargo collection and
expiry, and persistent sensor and disclosure history. Continued owner sections
are compared with uninterrupted whole-session capture. Restore-tuning cases
exercise the same encoded checkpoint with different worker and batch inputs;
these small continuation fixtures do not replace substantive performance
benchmarks.

Malformed cases cover envelope and owner structure, exact numeric spelling,
closed tokens, missing and unknown members, null collection entries, depth
limits, inconsistent manifests, altered future maneuver phases, and complete
historical disclosure payloads. Station snapshots, standing contributions, and
cargo-field priorities are compared by their full values during admission, so
independently decoded collections do not depend on shared reference identity.

## Deferred choices

- Compression is not used for primary save files because it would obstruct
  direct external editing. An optional export or transport artifact would be a
  separate format and would require bounded decompression limits.
- Encryption and signing are not part of local single-player saves because
  they would obstruct intentional editing. If introduced for a separate
  artifact, they require an explicit threat model and key ownership.
- Cloud synchronization, save-slot UI, autosave cadence, retention count, and
  cross-device conflict policy belong to the application experience.
- Support for migrating released saves is tracked by `TASK-126`.
- Reserved runtime owners from `TASK-017` through `TASK-019`, `TASK-025`,
  `TASK-038`, fog-of-war implementation in `TASK-073`, and dialogue
  implementation in `TASK-065` must define their authoritative state before
  joining the random state completed by `TASK-066`
  in a supported saved session.
