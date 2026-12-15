# Application shell and map experience

[Documentation index](../README.md) · [Task list](../task-list.md) · [Player experience](../direction/player-experience.md) · [Presentation snapshots](../architecture/presentation-snapshots.md) · [Fog-of-war and scouting](../systems/fog-of-war-and-scouting.md)

## Purpose and decision status

The desktop application must let a player create or load one valid local
session, understand it through a map, issue only valid gameplay intent, and
leave it without turning Godot into a second owner of the simulation. The
application is a consumer of immutable presentation snapshots and semantic
facts. It does not own galaxy state, derive simulation outcomes from rendered
positions, or repair failed authoritative state.

The project owner approved the initial `TASK-049` baseline:

- one local active session at a time, with explicit new-game, load-game, and
  leave-session flows;
- a galaxy-topology view and a system-local map view;
- local, unsaved pan and cursor-centred zoom;
- client-owned generic selection and inspection;
- activity and map surfaces that respect fog-of-war, stale observations, and
  confirmed absence; and
- authored, presentation-only galaxy coordinates in static scenario content.

For the initial map application, every system and declared connection in the
static scenario is player-visible from session creation. Fog-of-war governs
entities and their state, not the static topology. The project owner approved
this initial boundary.

Nonpublic topology and connector discovery are planned future work. They need
their own observation, persistence, and presentation contract in `TASK-076`;
the initial shell must not imply that a public topology settles that later
exploration model.

**Decision status:** Accepted by the project owner. `TASK-049`
completed the design. `TASK-077` owns implementation after its stated
dependencies are available.

## Ownership boundary

```mermaid
flowchart LR
    content["Validated static scenario content\npresentation-only galaxy layout"] --> shell["Godot application shell\nlocal screen and camera state"]
    preferences["Device-local preferences\nTASK-050"] --> shell
    input["Player input"] --> shell
    shell -->|"validated gameplay commands\nat quiescent boundaries"| session["GameSession\nauthoritative simulation owner"]
    session -->|"immutable presentation snapshots\nand observer-visible semantic facts"| shell
    shell --> map["Galaxy map, system map, inspector\nand activity surface"]
    session --> save["Validated save and restore owners"]
```

`GameSession` remains the only facade that advances simulation time and
submits gameplay commands. The application may hold selection, focus, camera
position, expanded inspector sections, notification retention, and the active
fact cursor, but none of those values is authoritative state, a deterministic
snapshot input, or save data.

The application may interpolate a supplied local-motion segment for drawing.
That disposable visual value cannot become a destination, collision input,
event time, command-validation value, or later snapshot input. A ship in
connector transit has no fabricated system-local position and is shown as in
transit rather than on either system map.

## Static scenario presentation layout

Each static new-game scenario supplies one authored two-dimensional
presentation position for every system it declares. These coordinates belong
to scenario composition, are resolved and validated with the scenario, and
are consumed by the application only to place topology on the galaxy view.

The layout has these constraints:

- Every layout entry refers to one declared system and every declared system
  has exactly one entry.
- Coordinates are finite presentation values. Their values, scale, and axes
  have no physical, navigational, economic, or simulation meaning.
- The layout is not localized or right-to-left mirrored. Rendering may mirror
  directional user-interface controls, but never galaxy or system geometry.
- A missing, duplicate, unknown, or invalid layout entry rejects the static
  scenario through the normal content-validation path. The application does
  not generate a replacement graph layout after a session starts.
- Layout positions are not copied into `GameSession`, checkpoints, saves,
  routes, topology traversal, or deterministic ordering. Loading a save uses
  the compatible resolved content catalog to recover the same presentation
  layout.

Authors retain responsibility for making their layout legible. If authored
positions overlap, the renderer may disambiguate the draw and hit order using
stable system identity, but it must not relocate systems or create a different
topology. Completed `TASK-048` supplies the content-model, adapter, validation,
and production new-game integration required to consume this scenario data.

## Application lifecycle

The shell has no hidden or background session. At most one fully constructed,
healthy `GameSession` is active. It publishes no map, inspector, command, or
fact surface before construction or restore succeeds.

```mermaid
stateDiagram-v2
    [*] --> StartingApplication
    StartingApplication --> Home: shell ready and no live session
    StartingApplication --> FatalStartup: shell cannot start safely
    Home --> StartingSession: choose validated new game or load
    StartingSession --> ActiveSession: complete construction or restore
    StartingSession --> Recovery: safe start or load failure
    Recovery --> Home: recovery returns to verified empty shell
    Recovery --> StartingSession: explicit retry or approved recovery choice
    ActiveSession --> Home: session can no longer continue
    ActiveSession --> LeavingSession: leave or application-close request
    LeavingSession --> ActiveSession: cancel or unsuccessful save
    LeavingSession --> Home: explicit discard or successful save and leave
    FatalStartup --> StartingApplication: explicit retry
    FatalStartup --> [*]: quit
```

### New game

The home screen lists only static scenarios that reached the production
content-validation and catalog-resolution boundary. Starting one delegates to
the completed `TASK-048` static new-game composition path; it must not construct the
hard-coded Godot demonstration session or use direct test builders.

The shell creates a live session only after the selected scenario has completed
all required content validation and authoritative session construction. It may
show progress while that work occurs, but cannot expose a partially constructed
session. Procedural generation, scenario-generation choices, and random-seed
policy remain `TASK-047` and its dependencies.

### Load game

The home screen obtains save-slot identity and non-authoritative display data
through the local save policy. Selecting a slot requests the existing strict
restore, compatible-catalog resolution, and saved-reference migration paths.
Only a successful complete restore creates the active session.

An authored save carries its source package and scenario identity. The desktop
loader resolves that scenario's layout against the saved system bindings.
Sessions with no authored scenario identity open in system view. Before the
first release, saves must match the current development format.

`TASK-050` owns slot discovery, external-change conflict handling, backup
visibility, autosave policy, and local preference storage. `TASK-037` owns
content compatibility and saved-reference migration. The shell neither treats
its old presentation state as needed to restore a session nor silently replaces
a failed primary save with its backup.

### Active session and leaving

An active session has one shared application shell around its map, inspector,
activity, dialogue, and pacing surfaces. A request to leave or close the
application first reaches a completed-timestamp boundary and pauses local
pacing before the leave confirmation is actionable. No map command is issued
by asking to leave.

The confirmation has these outcomes:

- **Save and leave** opens the normal manual-save flow. It uses a completed,
  healthy authoritative boundary and respects all slot, overwrite, and
  external-change safeguards. The session remains active if the save is
  cancelled or fails.
- **Leave without saving** explicitly discards the in-memory session and
  returns to Home. It does not create a manual save or force an autosave.
- **Cancel** keeps the session loaded and paused. The player resumes through
  the normal pacing control.

Leaving discards client-only selection, camera, expanded-inspector, and local
activity-feed state for that session. It does not continue simulation in the
background. Application-close follows this same flow before process exit.

### Failure and fatal startup

A session enters `ActiveSession` only after complete construction or restore.
The application presents a localized, actionable explanation when an operation
fails. It may retain technical diagnostics separately for local support.

`TASK-040` owns the precise recovery choices for corrupt saves, poisoned live
state, and unavailable, incompatible, or corrupt content. This shell owns the
state transition: an approved recovery outcome either starts a newly verified
session or returns to Home with no live session.

Fatal startup is narrower: the application cannot prepare a safe Home screen.
It holds no live session and offers only explicit retry of application startup
or quit. An unreadable local-preference store is not fatal when `TASK-050` can
run with defaults and offer a later explicit reset.

The Godot entry scene owns recovery independently of Home. It checks that it
can load the desktop shell, and incomplete Home setup returns to that recovery
surface before gameplay is available. Retry reads the shell from disk again
so corrected files can take effect in the same process.

#### Failed-load recovery design

**Accepted backup behavior.** When the primary save fails validation and a backup
exists, show **Try backup** on the failure screen. It starts a separate load only
when the player selects it. The backup must pass full save, content, and checkpoint
validation before the application opens a session. An older backup may require
different content from the primary.

**Accepted messages and diagnostics.** Use the heading **Couldn't load save**
and name the selected save when its display information is available. Every case offers
**Back to saves**. A failed primary validation also shows the accepted
**Try backup** action when a backup exists. If that attempt fails, use
**Couldn't load backup** with the backup's own reason and omit **Try backup**.
Preserve the primary and backup files.

| Failed-load cause | Player message and action | Additional local diagnostic details |
| --- | --- | --- |
| Save selection unavailable | "This save is no longer available. Choose another save, or restore the file and try again." | Invalid slot or missing file result. |
| Save file inaccessible | "The game couldn't read this save file. Check that its storage is available, then try again." Offer **Retry load**. | Failed storage operation and safe error category, such as access denied. |
| Save file invalid or rejected by a reader limit | "The game couldn't read this as a Galaxy Command save. Choose another save." | Format failure kind, structured field path, and the limit hit when known. |
| Save version unsupported | "This version of Galaxy Command can't open this save format. Open it with a game version that supports it, or choose another save." | Declared save schema version and supported version or migration route. |
| Save upgrade fails | "The game couldn't upgrade this save. Choose another save." | Source and attempted target schema versions and the failed migration step or validation path. |
| Saved state fails validation | "The game couldn't restore the world from this save. Choose another save." | Checkpoint failure kind, failed owner or schema path, and a safe validation reason. |
| Saved simulation rules incompatible | "This save uses simulation rules that this version can't run. Open it with a compatible game version, or choose another save." | Runtime policy identifier and saved and supported revisions when known. |
| Required content unavailable | "This save needs {package}, which isn't available. Restore that content, then try again." Offer **Retry load**. | Required package ID and whether registration, package access, or a dependency was missing. |
| Required content incompatible | "The installed copy of {package} doesn't match what this save needs. Restore compatible content, then try again." Offer **Retry load**. | Package and qualified definition IDs, available versions, and the failed compatibility check. |
| Required content unreadable or invalid | "The game couldn't read or validate {package}. Repair the game installation or reinstall the affected add-on, then try again." Use the one remedy that matches the known source. Offer **Retry load**. | Built-in or add-on origin, package-relative document, content diagnostic code, and structured field path. |
| Content failure without a specific cause | "The game couldn't load content required by this save. Check the installed game content and add-ons, then try again." Offer **Retry load**. | The available content failure kind and safe provenance, with unresolved details omitted. |
| Unexpected restore failure | "Something went wrong while opening this save. Try again or choose another save." Offer **Retry load**. | Restore stage, stable failure kind, and a safe error classification. |

Use localized messages. Name a package only when its identity is verified.
When a cause is known but the package is unnamed, refer to the required
content in the message.
**Retry load** re-reads and validates the selected file and content.

The local record includes attempt time, game build, known save ID or
slot ID, primary or backup selection, failure stage, stable failure kind, and
the available details above. Keep identifiers and structured paths useful for
diagnosis. Omit save payloads, authored text, full machine paths, and raw
exception text or traces. The record stays local and outside the save.

The restore result carries a structured content cause alongside the
`IncompatibleContent` outcome. The load screen uses that cause and the
registered package source to select the remedy. Package versions provide
diagnostic context for the gameplay fingerprint check. Use the general
content message when the loader cannot determine a specific cause.

#### Invalid checkpoints and failed live sessions

**Decision status.** The live-session behavior is accepted under `TASK-040`.
The failed-load cases above apply to invalid checkpoints and failed backups. The
[authoritative save boundary](../architecture/authoritative-save-boundary.md#checkpoint-timing-and-atomicity)
requires complete validation before publishing a restored session. Once a live
session becomes unhealthy, it cannot advance, accept commands, or produce a
checkpoint. Recovery from that failure requires a new session.

| Failure | Player experience |
| --- | --- |
| An operation fails and the active session remains healthy | Keep the player in the game. Explain the specific outcome when it affects them. For example, a failed autosave can report that recent progress is unsaved and the previous save is still available when one exists. |
| An active session becomes unhealthy | Return directly to Home with a brief explanation that play stopped and unsaved progress may have been lost. Present the normal Home actions and offer **Continue from last save** when the last committed save can be identified. |

When a live session can no longer continue, the application stops advancement,
command submission, and save capture, including any pending autosave. It
discards the failed session and its local presentation state before showing Home.

The Home shortcut can point to the last committed save from any session.
Show the save's timestamp when available. Selecting the shortcut starts a
fresh restore through the same full validation as **Load game**. If the
primary fails validation, the normal failure screen and accepted **Try backup**
behavior apply.

The local save store records the last committed slot after manual and automatic
saves. That record retains the slot and capture timestamp across restarts,
including when the primary can no longer be read. If the record is unavailable,
Home uses the newest slot with readable save metadata.

Verify that a failed autosave leaves healthy play active and preserves the
previously committed file. Inject a live commit failure and check that it
returns to Home without producing a save. Exercise the shortcut with a save
from an earlier session, with and without a timestamp, and confirm that
validation starts on explicit selection. Invalid checkpoints and failed backup
attempts must publish no session and preserve the saved files.

#### Disabling content for future loads

**Owner direction.** Players must be able to disable a previously enabled mod.
Rejecting a later load and asking the player to re-enable the mod does not by
itself meet that requirement. Mod disablement and its save compatibility
decisions are deferred to [TASK-129](../task-list.md#task-129). The options
below are for that task's owner review.

A healthy running session retains its resolved catalog. Manual saves and
autosaves reflect the content and state of that session. Today a save records
the full selected package set separately from the gameplay definitions reached
by its checkpoint. Restore resolves the entire recorded package set before
admitting the checkpoint, so a package's presence in the save can block
restore even when no saved gameplay definition depends on it. See
[saved content compatibility](gameplay-content.md#task-037-implementation-slices).

| Save relationship to the mod | Option for owner review |
| --- | --- |
| No saved gameplay state or retained package depends on the mod | Allow the save to open without the mod when restore can establish that the remaining content and state pass full validation. This requires revisiting the exact package-set compatibility rule. |
| Saved gameplay state or a retained package depends on the mod | Offer an explicit conversion to a separate save where supported. Preview the affected state and any replacements or removals. Define the allowed transformations per supported content kind and validate the complete result before opening it. Preserve the source save. |

For the second case, decide whether converting dependent saves is a requirement
for the initial mod-disable feature or belongs to later migration work. A
conversion would need rules for such cases as an active ship that uses a mod
definition or cargo that refers to a mod item. Re-enabling a mod remains an
optional way to open the original game with its original content.

Once the owner selects the scope, verification needs to cover continued play
and save capture in the healthy session, reopening with an unused mod disabled,
transitive dependencies, and preservation of the source save during any
supported conversion. The approved failed-load screen remains available for
failed validation.

## Map hierarchy and camera behavior

The active-session map has two peer presentation scales:

| View | Purpose | Source and limits |
| --- | --- | --- |
| Galaxy | Navigate the complete declared static topology and choose the system context to inspect. | Uses scenario presentation coordinates and every declared system and connection. It does not infer route access or in-system entity positions. `TASK-076` owns any future nonpublic-topology view. |
| System | Inspect player-permitted entities, connectors, orders, and movement in one system-local coordinate space. | Uses immutable observer-scoped presentation data. It never displays a fabricated position for connector transit or an unobserved mobile contact. |

A system context is a local navigation focus, not an entity selection and not a
simulation command. Entering a system map changes only the rendered scale;
returning to galaxy restores the previous galaxy camera. An entity may remain
selected while its system is not the system currently rendered, provided that
the entity still resolves in the latest permitted presentation snapshot.

Both views support pan and cursor-centred zoom. Galaxy view initially frames
the permitted topology; system view initially centres a focused, currently
positioned entity when one exists, otherwise the system origin. A visible
recenter control may centre the focused entity or restore the initial view.
The camera never automatically follows a moving entity after that initial or
explicit recenter action. Camera state is local to the active application
lifetime and is not stored in saves or authoritative preferences.

The numeric relationship between system-local coordinates and screen pixels is
a renderer concern. The application must preserve authoritative coordinate
ordering and direction when transforming them, but it does not expose a
physical distance unit merely because it offers zoom.

The system map keeps fractional camera coordinates throughout the supported
`±2^50` system-local envelope. Markers, hit testing, and sensor coverage use
camera-relative offsets before conversion to screen coordinates. Mouse and
reticle pointing resolve through the same inverse transform and round once to
the whole system-local position used by the action.

### TASK-130 controller pointing

The system map uses a centered reticle for controller pointing. Panning the
camera under one fixed marker lets players reach points beyond the current view
with the same stick gesture. Pointing uses the existing map camera and resolves
the reticle through the same transform as a mouse position. The coordinate
shown during pointing and the coordinate captured by the action are the same
rounded, whole system-local position.

| Control | Action while pointing |
| --- | --- |
| Left stick | Pan the system map under the reticle. |
| Right stick up or down | Zoom in or out around the reticle. |
| D-pad | Nudge the displayed point by one system-local unit. |
| A | Choose the point for the active action. |
| B | Exit pointing and return focus to the action's entry control when available. |
| Menu | Open the main menu through the existing fallback. |

Enter pointing through **Move on map** on the system map or **Choose on map**
in the deployment draft. For Move, the player chooses
Replace or Append before entering pointing, with Replace selected initially.
Choosing a point captures a move through the existing selection and order
path. Replace can submit a group move. Append extends the focused ship's
route through successive compatible move destinations.
For deployment, choosing a point updates the current draft and returns to the
deployment controls. The existing confirmation submits the order. Both orders
use the application input buffer and simulation admission path.

During pointing, the sticks and point selection are handled by the system map.
An A press that chooses a point acts once, even if the action then restores
native focus. B exits pointing before the underlying surface can process the
same cancel press. Dialogs and controller recovery take priority over pointing.
Leaving the system or invalidating the active action clears pointing so a
later press cannot submit against the previous context. Camera and pointing
state belong to the client. The
[semantic map list](accessibility.md#semantic-map-list) remains the route for
controller entity inspection and entity commands.

Verify controller panning and zoom before choosing a point. Check that both
Move queue choices preserve their selection semantics and that marking a
deployment position updates its draft before confirmation. Exercise cancel,
focus restoration, context loss, and Menu access. At the coordinate limits,
verify that each D-pad press changes its axis by one unit and that
cursor-centered zoom preserves the mouse position used by Move and deployment.
Physical controller and
desktop accessibility qualification is tracked in [TASK-131](../task-list.md#task-131).

## Selection, inspection, and state loss

Generic entity selection is a client-owned ordered set of stable session entity
identities, with an optional focused member. It replaces the current
ship-specific presentation-selection boundary as entity-owning tasks provide
presentable records. A system navigation focus remains separate because a
system is not an entity selection target.

The presentation facade resolves the requested identity set against the same
completed, observer-scoped read boundary as its world and fact data. It returns
the resolved presentable entities, unresolved identities, and a resolved focus.
Each resolved entity provides its stable kind, observation state, and only the
typed fields its owner permits for presentation. Neither the Godot client nor
the shell may reconstruct missing fields, derive an entity from its label, or
read domain owners directly.

Selection is not a command target. Multiple selected entities receive map
highlights and a summary, while the focused entity supplies inspector detail.
Group commands remain `TASK-033`; the shell does not turn multi-selection into
shared movement or any other gameplay action. The inspector shows only actions
that the selected entity's owning command contract explicitly offers, and every
such action revalidates through `GameSession`.

| Latest permitted result | Map and inspector behavior |
| --- | --- |
| Current entity | Draw its current permitted state and allow only owner-provided actions. |
| Stale persistent discovery | Draw it as stale, show its observation simulation time, and inspect only retained observed fields. The shell does not present stale data as a current guarantee. |
| Confirmed missing persistent discovery | Draw a clearly marked last-known-location record, not a live entity. State only that its absence was confirmed, without a cause or inferred time, and offer no generic action. |
| Unresolved selected identity | Remove it from local selection and focus, close the entity inspector, and show a local no-longer-available status. A fact may explain the change only when one was delivered. |
| Non-owned mobile contact lost outside coverage | Treat it as unresolved immediately. Do not retain, extrapolate, or render a ghost marker. |

`TASK-073` owns the presentation records that make live contacts, stale
persistent discoveries, refresh, and confirmed absence available. Future
station, deployable, inventory, production, combat, and dialogue owners retain
control of their entity-specific fields and actions.

The preview's ship bindings keep selection separate from intent: left click
selects a ship or cargo, and Shift-left-click toggles ship selection. Empty left
clicks issue no order. Right click captures a replacement move for the current
ship selection, including when the pointer is over another contact; it does not
change selection. Shift-right-click appends a destination for the focused
ship. Consecutive compatible moves pass through intermediate destinations
and stop at the last one. An action, explicit arrival heading, or connector
boundary can require a stop before the route continues. The
existing right-panel cancel button captures the selected ships' current-order
cancellation, or the focused ship's current order for a single selection. It
leaves queued work under the existing order lifecycle contract and reports the
command outcome for both single and group cancellation. Galaxy-system opening,
zoom, and pan retain their existing bindings.

## Overlays and activity surface

The minimal map always distinguishes a selected set, a focused entity, current
local motion, and a current order route when the presentation snapshot supplies
those values. A route overlay ends when the underlying order no longer has an
active or waiting route. It is not a prediction of uncommitted motion.

Additional overlays have local presentation controls. The first supported ones
are player sensor coverage and opt-in observed-state markers that distinguish
current, stale, and confirmed-missing presentation.
Every overlay must have an explicit snapshot or validated content input. It
cannot expose hidden cargo, production, combat, sensor, or relationship data,
and it cannot calculate a hidden contact's location from past frames.

The system map's Sensor coverage control is on by default. It displays the
current snapshot's coverage in the active system using the same camera and
zoom as entity markers. Covered areas sit behind map markers and remain
visible when the source or its boundary is outside the viewport. The toggle is
local to the map and independent of the observed-state overlay.

The activity surface consumes the observer-visible `GameFactReadResult` in
source sequence order. It maintains bounded local retention and the current
cursor only in the client. When `CursorGap` is reported, it visibly marks the
prior activity history incomplete and may clear the retained entries; it never
claims that it reconstructed lost events. The minimal surface provides a
non-blocking feed and an unread indicator. Dialogue and recovery retain their
own foreground flows, so an ordinary fact does not pause simulation or seize
focus.

The initial map does not define fact grouping, severity, combat alerts, or
cross-save notification history. A later owner may add those only with a stable
semantic fact contract and an explicit presentation rule.

### Player order failures

When an accepted order issued by the player fails, Activity shows the acting
ship, order type, and localized failure reason from the disclosed terminal
outcome. The existing unread indicator marks new activity. The row remains
reviewable within the feed's normal retention, and restored rows follow its
existing history rules. A failure does not open a popup, move focus, or change
simulation speed.

Command rejections still use the submission feedback. Waiting, routine player
cancellation, and scripted orders do not get failure notices. Fitting orders
also need a notice when the refit runtime reports cancellation due to lost
eligibility. [TASK-099](../task-list.md#task-099) owns the disclosed outcomes
and Activity notices for fitting failures and those cancellations. The
committed order and its failure reason remain authoritative
independently of whether the player sees the notice.

## Localization and accessibility boundary

All shell labels, map legends, stale and missing labels, controls, failure
messages, and activity wording use application-owned semantic localization keys
and complete templates. Stable identifiers, fact kinds, reason codes, times,
and quantities cross from the simulation as typed values; localized wording is
never sent back as gameplay input.

Map geometry, physical direction, galaxy coordinates, and system-local
coordinates remain unmirrored. Layout containers, reading order, controls, and
directional user-interface affordances follow the locale direction established
by `TASK-045`. `TASK-061` separately owns keyboard and controller equivalence,
focus navigation, assistive-technology behavior, contrast, non-color cues,
reduced motion, captions, audio cues, and supported text-scale behavior.

## Implementation handoffs and proof

`TASK-077` implements this application contract. It must preserve the existing
immutable presentation boundary and add focused proof for:

1. no session surface before successful new-game construction or restore;
2. leave, save-and-leave, discard, cancel, and application-close behavior;
3. no active session after failed start, load, or fatal startup;
4. one local session only, with discarded client state after leave;
5. deterministic rendering of authored galaxy coordinates without simulation
   or save influence;
6. pan, zoom, system-context changes, and explicit recenter without command
   submission;
7. generic selection ordering, stale focus resolution, current, stale,
   confirmed-missing, and unresolved rendering;
8. no ghost location for lost non-owned mobile contacts;
9. observer-visible fact consumption, cursor-gap warning, and bounded local
   retention; and
10. localized and layout-safe shell text without localized values becoming
    simulation input.

Completed `TASK-048` implements validated static scenario layout consumption
and production new-game composition. `TASK-037` supplies compatible saved-content
resolution, `TASK-040` supplies recovery outcomes, `TASK-038` supplies pacing
checkpoints, `TASK-073` supplies fog-of-war presentation records, and `TASK-061`
supplies comprehensive accessibility behavior. `TASK-077` must not absorb
those owners' authoritative or domain-specific policies.

## Initial topology visibility and deferred discovery

The initial galaxy map exposes every static scenario system and declared
connection, including their authored presentation positions, from session
creation. This public-map rule applies only to static topology. It grants no
knowledge of a system's current entities, route access, economic state, or
events beyond the observer-scoped presentation and fact contracts.

`TASK-076` owns any later nonpublic system or connector discovery model. It
must define the information boundary before an application surface hides,
reveals, persists, or otherwise infers topology from entity coverage or past
map frames.
