# Autonomous ship work selection

[Documentation index](../README.md) · [TASK-053](../task-list.md#task-053) · [Player experience](../direction/player-experience.md)

**Decision status:** Faction planning ownership, initial council roles,
the three government styles and shared charter, the revision limit and
fallback, forms of ship direction, and Logistics' authority within a
request are agreed. Request outcomes, wake and expiry rules, request
identity and changes, handoff fields, resource claims, council escalation,
and dispute identity and reopening are also agreed. The design below
specifies the remaining council policies, strategic planning, and
autonomous work selection.

**Work status:** [TASK-026](../task-list.md#task-026) connects faction planning
to the live economy and transport owners. The [scenario coverage](../validation/planning-policy-scenarios.md)
includes both the reference model and live simulation. Authored session
setup supplies goals, government policy, and explicit ship delegations.
[TASK-136](../task-list.md#task-136) implements freight eligibility and
cargo selection using the direction this planning domain publishes.

Factions pursue goals across many ships and facilities and follow operating
processes while doing so. Independent ships need goals and priorities of
their own, at a ship's scale. Before defining how a ship picks work, establish
how those two sources of direction enter a ship's decision and what authority
each has.

## Existing boundaries

- Active control determines whether a ship is autonomous under
  [TASK-015](individual-npc-scope.md#accepted-decision).
- Autonomous controllers use the [shared command and order lifecycle](actor-control-and-orders.md#one-model-for-player-and-autonomous-actors).
  Command and order owners validate and commit intent.
- Autonomous planning reads approved authoritative state under the
  [fog-of-war design](fog-of-war-and-scouting.md#player-facing-boundary).
- [Faction goals](factions.md#strategic-goals-and-behavior) create demands on
  ordinary gameplay systems. [Strategic goals are principal-owned](relational-simulation-architecture.md#strategic-goals).
  Asset ownership, faction membership, and active control are distinct under
  the actor control contract.
- [Runtime orchestration](../architecture/runtime-orchestration.md) and
  [parallel readiness](../architecture/concurrency-and-performance.md#execution-model)
  require stable reads, buffered proposals, deterministic owner commit, and
  equivalent outcomes on the serial reference path.

## Planning architecture

Military, Industry, and Logistics develop plans within their areas. The
council brings those plans together. A faction's government style determines
how the council resolves conflicts. Independent ships take direction from
their own goals and priorities.

```mermaid
flowchart TD
    faction["Faction goals and operating processes"] --> planners["Military, Industry, and Logistics planners"]
    planners --> council["Faction council"]
    policy["Government conflict policy"] --> council
    council -. "Revision request for a higher-importance dispute" .-> planners
    council --> handoff["Ship-facing direction"]
    independent["Independent ship goals and priorities"] --> selection["Ship work selection"]
    handoff --> selection
    selection --> orders["Shared command and order lifecycle"]
    orders -. "Progress, blockage, and outcomes" .-> planners
```

### Domain ownership

[TASK-026](../task-list.md#task-026) owns faction planning as a simulation
domain. It owns faction planning state, including goals, council decisions,
revision requests, and the direction the council issues to ships. Planners
read committed state and submit proposals. The existing domain owners
validate proposed work and commit changes to orders, inventory, and capacity.

TASK-053 defines how autonomous ships use faction direction and their own
goals. TASK-136 implements those rules for ordinary work.

### Strategic goals and planner cadence

The faction planning domain owns a principal's strategic goals. Authored
policy can establish standing goals, and a planner can propose a new goal
when a committed condition satisfies an authored rule for its role. For
example, Military can propose restoring corridor coverage when it drops
below the charter's minimum. Faction planning admits goals in deterministic
commit order. Repeated observations of the same live need update the
existing goal, using the principal, role, goal kind, and policy-defined
scope to find it. The stable goal ID stays with the need across evaluations
and request revisions. A later independent episode gets a new ID.

Each goal names its responsible role, desired outcome, current priority,
hard deadline if it has one, and conditions for success, abandonment, and
reconsideration. A role evaluates its dirty goals in charter order, then by
descending policy priority, earliest hard deadline with absent deadlines
last, and stable goal ID. This orders planning effort. The council still
applies its government policy to choices between competing outcomes.

A planner breaks a goal into requirements and proposes ordinary domain
work through the relevant owners. It reconciles open requests and admitted
work before requesting more, crediting only progress that satisfies the
current goal. A recoverable shortage leaves the goal waiting on a named
condition. A goal completes on committed evidence of its success. A
withdrawn goal or an outcome that can no longer be met closes with its
reason and outstanding requests are reconciled through their lifecycle.
Standing goals remain active while their policy applies. A satisfied
standing goal monitors its trigger without issuing duplicate work.

Planner evaluation reads committed observations, goal changes, work
outcomes, access changes, and simulation-time boundaries that can change
eligibility or priority. One committed fact can wake several relevant goals.
Coalesce their triggers at the deterministic decision boundary after the
relevant owner updates. Evaluate at most once per goal at that simulation
timestamp. A later same-timestamp change keeps the goal dirty for the next
eligible planning boundary. Start with 16 goal evaluations per faction in
a planning wave. Within a charter tier, older queued work precedes newer
work, with goal ranking breaking ties within one boundary. This preserves
essential work's precedence. Recheck queued work on a bounded authored
simulation-time cadence while its inputs remain
relevant. The planning wave reads the state after demand and supply
publication and commits direction before fresh freight assignment.
Work outcomes from later waves feed the next eligible planning boundary.
Goals whose conditions and eligible choices stay the same spend no planning
work on each tick. Persist goal IDs, live requirements, outstanding work
references, dirty state, and scheduled rechecks so save and restore retain
the same decision inputs and order.

### Admission across owners and emergency replanning

A selected plan identifies which steps must be admitted together and which
can proceed independently. Group steps together when losing a prerequisite
would make the remaining work invalid or useless. The plan states which
independent groups remain authorized to proceed if another group fails. If
an alternative would change the chosen outcome or exceed the request's
terms, send it back through the existing request or council decision rules.

For a group that needs simultaneous admission, the relevant owners validate
all required claims against the same committed state, including existing
reservations. Resolve pending competition within a faction before admission.
The coordinator visits authorized groups by stable principal, option, and
group identity. Later groups validate against the changes already committed
at that boundary. A group that loses a claim returns for reassessment.
Owners stage the required changes for the group, then publish them together
only if all checks pass. A rejected group leaves no new order, reservation,
or resource consumption. Each owner retains the rules and commit authority
for its state. Future steps that depend on eventual production or arrival
validate when they become ready. For example, a controller that has yet to
be produced cannot already be reserved as available inventory. The owners'
existing rules for a single order's progress and incremental reservations
apply once that order is admitted.

An invalidated pending selection can be assessed again. Work already
admitted keeps its claims until the responsible owner commits a change.
For routine reprioritization the planner works around those commitments,
or accepts a release the current authorized controller or work owner has
already approved. For an imminent essential loss, the council can request
preemption when no feasible plan can avert the loss while preserving the
commitment. It identifies the work, the requested release, and the impact
of stopping it. The work and order owners check current control, access,
and lifecycle rules and apply any permitted cancellation at a safe boundary.
The council's request grants no order or resource mutation authority.

For example, a freighter in non-interruptible connector transit continues
until emergence. A freighter already carrying supplies follows its cargo
and order obligations at cancellation. Inventory can release an unused
reservation when the owner confirms cancellation. Regulators consumed by a
job stay consumed. If release is delayed, the proposed replacement is
revalidated when the release commits and can claim only the capacity that
actually became available. If release is denied, Logistics reassesses the
essential need against the remaining options. A pending release or an
unchanged denial cannot generate another cancellation on each wake.

### Faction council

| Planner | Initial responsibilities |
| --- | --- |
| Military | Fleet composition, positioning, readiness, patrol coverage, and escorts. |
| Industry | Mineral extraction priorities, material and ship production, and production capacity. |
| Logistics | Stockpiles, freight capacity, delivery schedules, and supply disruptions. |

The [OpenRA planner review](../validation/openra-planner-organization.md)
provides examples of specialized roles sharing observations and sending
requests. The handoff below applies those ideas to Galaxy Command's
existing ownership and order rules.

The government style is a policy for the council, with conflict resolution as
its initial purpose. Compatible plans proceed through the usual domain checks.
The government policy applies when feasible plans compete and standing
authority leaves a choice between outcomes. A conflict can arise
even when the planners agree on the faction's goal. For example, Military
may need a freighter for a patrol resupply, while Industry needs the same
freighter to bring materials to a shipyard and Logistics identifies that only
one trip can meet its deadline.

Every government policy must reach a deterministic outcome from the
committed inputs, including a tie or a decision to defer. Domain owners
still validate assignments and commit resource changes.

#### Request handoff between planners

The quantities and hours in this example illustrate the distinction between
a desired outcome, physical feasibility, and authority to choose between
competing plans.

Military and Industry each send Logistics a need tied to the objective it
supports. Identify the cargo, amount, destination, requested delivery window,
and what happens if the delivery is late or short. Label a time or quantity
as a hard requirement or a target. If the requester can accept less or
wait longer, include that fallback and the outcome it preserves. A request
lets Logistics assess delivery options. Committing a ship follows the
existing authority and reservation rules.

| Requester | What it sends in the freighter dispute |
| --- | --- |
| Military | Request eight units of supplies at the patrol depot by hour 4. In the routine case, that is a readiness target. Existing reserves can cover a later trip. In the essential-patrol variant, four units by hour 4 are the declared minimum for keeping the patrol on duty. |
| Industry | Request six units of components at the shipyard by hour 6. A short or late delivery delays two already committed builds. Those commitments explain the consequence of delay. |

Logistics checks both requests against one committed view of freighters,
routes, stocks, and facility capacity. For each option, return the request
it would serve, expected quantity and delivery time, and the ship, stock,
capacity, and time it would need. A blocked response says which requirement
could not be met and what change could make the work viable. Logistics
can also propose its own depot replenishment and state the consequences
of delaying it.

In the first round, the last freighter can deliver the full patrol load at
hour 3 and become available again at hour 5. It can deliver to the shipyard
in two hours, so taking the patrol first puts the shipyard delivery at hour
7. Taking the shipyard first ties up the freighter until hour 5 and misses
the patrol's hour-4 window. Logistics reports these as individually
feasible options with incompatible claims on the same ship interval. Its
own depot replenishment can wait.

```mermaid
sequenceDiagram
    participant M as Military
    participant I as Industry
    participant L as Logistics
    participant C as Council
    participant T as Transport owner
    M->>L: Patrol need, window, and consequence of delay
    I->>L: Shipyard need, deadline, and affected builds
    L->>L: Assess both requests on one committed view
    alt Feasible options fit together under standing policy
        L->>T: Submit compatible work for validation
    else Feasible options make incompatible claims
        L->>C: Options, claims, and consequences
        opt Revision criteria are met
            C->>L: Request one targeted revision
            L->>C: Revised options or blocking reason
        end
        C->>T: Submit selected work for validation
    end
```

In the routine dispute, the default charter selects the shipyard on the
first round. The patrol and depot can wait, while the shipyard delivery
supports existing commitments. In the essential-patrol variant, there is
a material reason to consider a revision. If a four-unit resupply could
free the freighter at hour 4, Logistics could check whether it meets the
minimum patrol need and still gets components to the shipyard at hour 6.
The [revision criteria](#plan-revision) still govern whether the council
spends that round.

Two requests can use the same ship in distinct time windows. The council
needs to decide when feasible options cannot coexist and standing policy
leaves a choice between them. A capacity or access failure on its own
produces a blocking reason and a potential trigger for reconsideration.
The transport owner revalidates the selected work before reserving
resources or admitting orders.

##### Accepted Logistics authority

Logistics chooses the ship, route, and schedule within the requesting
planner's bounds. It can use any fallback that planner already authorized.
A change outside those bounds goes back to the requesting planner,
including changes raised during a targeted council revision. The
requesting planner owns the required outcome and decides which changes
still serve the objective.

##### Accepted request outcomes

A request continues to describe the originating planner's need. A
Logistics assessment or council decision describes what can happen to
that need given current capacity.

| Outcome | What happens to the request |
| --- | --- |
| Blocked by feasibility | If neither the requested delivery nor an authorized fallback is feasible, Logistics reports the binding constraint and what change could make the request feasible. An unmet hard deadline may require the requester to replan immediately. A recoverable block waits for a relevant change, such as new stock, a reopened route, or a loading slot becoming available. |
| Deferred by council decision | After any authorized revision, record which competing claim won and why. The losing request can be reconsidered if it still serves its objective and capacity changes. Logistics can look for an alternative within the request's existing bounds. The selected work proceeds through owner validation, and any later reconsideration respects commitments that are still valid. |
| Unfulfilled | When the request is no longer useful or its hard delivery window can no longer be met, close it with the unmet requirement and notify the requesting planner. That planner decides whether to submit revised terms, take another action, or close the underlying need. |

For example, the shipyard request is blocked if the only currently usable
route arrives at hour 7, the cutoff is hour 6, and an alternate route
could reopen in time. If the council instead
chooses the shipyard over a feasible patrol resupply, the patrol request
is deferred because the freighter went to the build commitments. If
Military already permits a later delivery, Logistics can reconsider when
the ship is free. If the patrol needed the supplies by a hard cutoff that
can no longer be met, Military receives the unfulfilled outcome.

An unchanged condition keeps the same disposition. This preserves the
one-round revision limit and avoids repeated evaluations of the same
loss.

##### Accepted wake and expiry rules

| Waiting disposition | Wake condition |
| --- | --- |
| Blocked by feasibility | Re-evaluate when committed state changes in a way that could remove a recorded blocker or make an authorized fallback viable. For example, enough compatible stock becomes available, access to a relevant route opens, or a suitable loading slot is freed. |
| Deferred by council decision | Re-evaluate when a relevant capacity claim changes. The winning commitment can release capacity, a suitable replacement ship can become available, or an alternate route can make a feasible plan possible using other capacity. Reconsider against the commitments that are valid at the new decision boundary. |

Keep a reason and the relevant resources or conditions with each waiting
request. Schedule a time-based wake when passage of simulation time
itself changes eligibility, such as a known shipping window opening.
Coalesce relevant changes at one timestamp into one reconsideration after
the corresponding state updates commit. The reconsidered request
produces a fresh assessment. The original council decision and revision
round remain recorded.

Close as unfulfilled when a hard condition can no longer be met. For a
hard delivery deadline, close as soon as the planner can establish that
even the earliest still-possible delivery would arrive too late. An
estimate for the best route available now can support a blocking reason.
An earlier expiry requires evidence that recovery or an authorized
fallback cannot still meet the requirement. Arrange a deadline check
even if no wake event arrives.

For a soft target, the requester should supply a review-by time if the
need should stop waiting. At that time, close the current request and
return it for the requester to renew, revise, or drop. A need that is
satisfied, withdrawn, or superseded closes with its own reason.
Accepted orders continue through the order owner's lifecycle.

For example, if the shipyard must receive components by hour 6 and the
shortest possible remaining delivery takes two hours, hour 4 is the last
dispatch time. A suitable freighter released exactly at hour 4 gets
considered after the release commits. If the fastest remaining delivery
at that point would arrive after hour 6, close the request as unfulfilled.

##### Accepted request identity and changes

Give each distinct need a stable request ID linked to its requesting
planner and originating objective. One objective can generate several
requests, including requests with identical terms. Each request has one
current revision. The requesting planner owns its terms, and faction
planning assigns IDs and revision numbers in deterministic commit order.

| Planner action | Effect on the request | Freighter example |
| --- | --- | --- |
| Renew | Keep the ID and publish a new revision with a new review-by time. The need and delivery terms stay the same. Recheck eligibility against current state, including any original hard deadline. An expired revision stays in history. | Military still needs eight units for the same patrol and gives the request more time to wait. |
| Revise | Keep the ID and publish new terms for the same need. Supersede the previous revision if it is still pending and reassess the request. Logistics can already use fallbacks the current terms authorize. | Military lowers the required quantity for the same patrol to four units where that quantity was outside the original terms. |
| Replace | Give the new need its own ID and link it to the predecessor. Close any pending predecessor as superseded and publish the replacement in the same commit. | Military drops the patrol resupply and requests parts to restore a disabled depot. |

Wakes, Logistics assessments, and pending selections refer to an exact
request ID and revision. After a new revision commits, an earlier
assessment or selection remains part of the decision history and cannot
authorize new work. Request revisions are separate from the council's
one revision round. Updating a request leaves the council limit in place
for the same dispute.

Accepted orders retain their own lifecycle. Logistics counts earlier
deliveries and commitments that still satisfy the current terms before
proposing more work. For example, if eight units are already in transit
when Military lowers the requirement to four, Logistics accounts for the
shipment and the order owner handles any change to it.

##### Accepted request and assessment fields

Use a common request header and terms specific to the requested work.
The freight terms below describe a delivery. Other work types can use
the same identity, objective, and lifecycle fields with their own terms.

| Request fields | Freighter dispute |
| --- | --- |
| Request ID and revision, requesting planner, originating objective, and predecessor ID when replacing a request | Military's patrol request and Industry's shipyard request have separate IDs. Every assessment names the exact revisions it used. |
| Deliverable and destination, with any required origin or other bounds on execution | Military needs supplies at the patrol depot. Industry needs components at the shipyard. Logistics chooses the stock source, freighter, route, and schedule within the stated bounds. |
| Desired quantity and delivery window, with hard requirements explicitly distinguished from targets | Military targets eight units by hour 4. Industry needs six units by hour 6 as a hard requirement in this example. |
| Authorized alternatives, including when they apply and which outcomes they preserve | In the routine case, Military can accept a later delivery within the window covered by its reserves. In the essential-patrol variant, four units by hour 4 keep the patrol on duty. Quantity and timing stay paired so that four units delivered late do not qualify under that fallback. |
| Consequence of a short, late, or missed delivery, with references to affected commitments where available | A routine patrol delay draws down reserves. Missing the essential minimum interrupts the patrol. Missing Industry's cutoff delays two committed builds. |
| Review-by time when the requester wants waiting to end | Military can set a time to revisit a routine request. Industry's hard cutoff still governs expiry even if it has no review-by time. |

Logistics returns an assessment tied to the request revisions and the
committed state used to evaluate them. A proposed option can cover one
request or describe a schedule that satisfies several together.

| Assessment fields | Freighter dispute |
| --- | --- |
| For each option, the request revisions served, estimated quantity and arrival, and the target or authorized fallback it meets | The full patrol trip delivers eight units at hour 3. The revision round can test a four-unit patrol delivery that meets the essential minimum and leaves time for the shipyard. |
| Proposed work and resource claims, with quantities or time intervals where they affect compatibility | Include the selected stock source, freighter, route, and loading or unloading capacity. The full patrol trip holds the freighter until hour 5. Sending it to the shipyard next puts that delivery at hour 7. |
| Incompatible claims and their consequences | Both first-round trips are feasible on their own. Their ship intervals overlap. Logistics identifies the shared freighter and shows which delivery window each ordering misses. |
| For a blocked request, the unmet requirement, binding constraint, and what change could warrant a wake | If the only usable route reaches the shipyard at hour 7, report the missed hour-6 cutoff and the alternate route reopening that could restore feasibility. Establishing that all authorized options arrive too late supports closing the request as unfulfilled. |

The request carries the impact reported by its owner. Logistics adds the
expected outcome of each option and which commitments it can serve.
Where the first-round options conflict, the council uses those facts to
choose or request a targeted revision. If the four-unit trip frees the
ship by hour 4 and the remaining claims fit, Logistics can return one
combined schedule with the shipyard delivery at hour 6. The transport
owner revalidates selected work before admitting orders or reserving
resources.

##### Worked example: shared station stock

Suppose a station has eight power regulators available now. Its next
scheduled replenishment is at hour 5. All work in this example happens
at the station. The quantities and recipes are illustrative.

| Planner | Request | First-round claim |
| --- | --- | --- |
| Military | Install a replacement assembly by hour 2 to prevent an essential defensive system from going offline. Military requires full defensive coverage. | Six regulators from station stock. |
| Industry | Finish a controller by hour 3 to keep a committed build on schedule. Industry authorizes an alternate recipe if it produces an equivalent controller by the same cutoff. | Five regulators from the same stock with the standard recipe. |

On the same committed inventory view, each plan is feasible individually.
Together they consume eleven regulators. Starting the jobs at different
times still leaves a shortfall of three before the deadlines. Logistics
can report both stock claims, when the parts are consumed, the shortfall,
and the results each plan would deliver. Under the default charter,
preserving essential defense takes precedence over the build commitment
if the council must choose between the initial options.

If the revision criteria are met, the council can ask whether Industry's
authorized alternate recipe works. Suppose it uses two regulators and
other parts already in stock. Logistics can return a combined option
using all eight regulators if the production owner confirms the recipe
and the work can meet both cutoffs. The relevant domain owners validate
the work and commit stock use. If no combined option is feasible, the
council applies its fallback. If Military gets the regulators, an early
source of three more could warrant reconsidering Industry's standard
recipe before the cutoff.
Once the committed state establishes that no authorized plan can meet
the cutoff, the request closes as unfulfilled.

Here the shared claim is consumption from an inventory pool. The
freighter example claims a reusable ship for an interval. Both use the
same request identity and assessment fields. The stock assessment needs
the pool, amount, and consumption time. The ship assessment needs the
ship and occupancy interval. Each owning domain supplies the rules for
whether its claims can coexist.

##### Accepted resource claims and council escalation

A resource claim describes what one proposed option would use. An option
can carry several claims across domains. Each assessment ties its options
to the committed state and exact request revisions used to build them.

| Claim fields | Freighter claim | Station stock claim |
| --- | --- | --- |
| Option and work step that need the resource | Patrol resupply trip | Replacement assembly job |
| Authoritative owner and resource reference | Transport and the specific freighter | Inventory and the station's regulator pool |
| Type of use, amount or capacity required, and timing | Exclusive use of one freighter from dispatch until it is available again at hour 5 | Consumption of six regulators at the planned stock draw |

The resource owner defines how to interpret each claim, including when
capacity is released or when replenishment becomes usable. Assess the
whole set of claims on a resource against the same committed state and
valid commitments. For the freighter, Transport checks whether each trip
can start when the ship is available, including turnaround. For the
station, Inventory checks the running balance at each draw, including
eligible replenishment and prior commitments. Several claims can fit in
pairs and still exceed the pool together.

Logistics assembles candidate schedules within the requesting planners'
terms, gathers the owners' feasibility checks, and checks that the work
steps fit together across resources and time. These checks describe what
could proceed. The domain owners revalidate selected work at admission
and commit changes through their existing order and resource rules. If
state changes before admission, Logistics uses a fresh assessment.

| Assessment result | Next step |
| --- | --- |
| An option fits all the requests within their terms, or standing policy already directs what to do | Proceed through normal owner validation. For example, a permitted shorter patrol trip can free the freighter in time for the shipyard, or the authorized alternate recipe can fit within station stock. |
| A request has no feasible option even on its own against valid commitments | Return the blocker and follow the agreed wake and expiry rules. Ask the requester if a viable alternative would change its terms. |
| Individually feasible options compete, and standing authority leaves a choice between requester outcomes | Bring the council the feasible choices, conflicting claims, and consequences. It applies the government style, including one targeted revision if warranted. The overlapping freighter trips and the eleven regulators claimed against eight are examples. |

The council decides which feasible outcome to pursue. Any change to an
existing commitment stays subject to the authority and rules that govern
that commitment.

#### Government styles

Every faction has a charter. It can use the charter alone, or use it as
the basis for a chair-led or majority council. Both council styles inherit
the charter's precedence and add a procedure for choosing among feasible
proposals. Domain eligibility, binding commitments, and explicit operating
constraints apply under every style. Charter preferences guide adjudication
and fallback. A preference such as protecting essential operations binds a
chair or majority only where an explicit operating constraint requires it.

| Style | How it resolves a dispute |
| --- | --- |
| Charter-only (default) | The charter directly resolves the dispute using its order of precedence. |
| Chair-led | The faction's authored government configuration appoints Military, Industry, or Logistics as chair. The seated chair chooses its highest-ranked feasible option, including an option it proposed. Use the charter for a vacant or unavailable chair. An authorized appointment change takes effect at the next committed council decision boundary. |
| Majority | Military, Industry, and Logistics each have one vote for their highest-ranked feasible option. An unavailable role abstains. Two votes on the same option are required, even with an abstention. Use the charter when no option receives two votes. |

The existing feasibility checks and one-round revision limit apply to all
three styles.

#### How planners rank options

Each role evaluates the same feasible options against the same committed
facts. Compare each option's highest protected outcome for the role
(essential operation, existing commitment, or standing goal), then the
role's primary effect, supporting effect, and time the outcome becomes
available. Use the charter to settle a remaining tie. Score an option's
effects on each role regardless of which planner proposed it. A role that
cannot vote emits an abstention reason. The decision records the first
comparison that separated the chosen option from the next one.

Effects use the goal's declared measure and a beneficial direction.
Military can compare patrol coverage preserved, Industry can compare
committed production kept on schedule, and Logistics can compare reserve
coverage preserved. For a role with multiple active objectives measured in
different units, compare effects on those objectives in that role's
committed priority order. Use stable objective IDs to order equal
priorities. This keeps the comparison reproducible when the mix of work
changes, including when an option serves several planners together.

#### Default charter

The default government is a charter-based council. Military, Industry, and
Logistics each present a proposal and the consequences of delaying it. The
council considers feasible options in this order of precedence.

1. **Protect essential operations.** Give precedence to work that prevents
   an imminent loss of a capability the faction depends on.
2. **Honor existing commitments.** Give work the faction has already
   committed to priority over new discretionary work.
3. **Advance standing faction goals.** Use current strategic priorities to
   choose between the remaining options.

For the freighter dispute, assume a patrol resupply, a shipyard delivery for
two committed builds, and a depot replenishment are all feasible separately.
The patrol can stay operational and the depot has enough reserve to wait.
The shipyard delivery takes precedence because it supports existing
commitments. If waiting would instead cut off an essential operation,
preventing that loss takes precedence over the shipyard commitment.

Within each level, prefer the option that protects or advances more distinct
outcomes, counting each affected operation, commitment, or goal once. If
the counts tie, prefer the earlier applicable deadline among the outcomes
served, with undated outcomes last. Compare the next level when those
comparisons tie. Break a final tie by the lowest stable option key, derived
from the request revisions and canonical work and claims. Equivalent options
share that key. Use the same ordering regardless of proposal arrival order or
worker count.

#### Plan revision

The council can ask the planners for a revised plan when the dispute is
important enough to justify another round of planning. For lower-importance
disputes, the council should prefer a decision in the first round using the
proposals it already has. Higher importance permits a revision. The council
can still decide in the first round if it has a suitable option.

All three criteria must be met before requesting a revision.

| Criterion | What the council checks |
| --- | --- |
| Material consequence | The government style determines what counts as important. The first-round options could jeopardize a standing commitment or major faction goal, disrupt dependent plans, or cause a loss that is costly to reverse. |
| Plausible improvement | The council can name a change worth evaluating, such as splitting a delivery or substituting another ship. |
| Time to act | There is time to evaluate the change and still act on it. The council decides in the first round if revising would close the viable window. |

The last two criteria apply across government styles.

The shared importance floor covers an essential operation going offline,
an irreversible breach of a standing commitment, or loss of a declared
major strategic milestone. The charter-only council uses that floor.
A chair can also count a role's declared material outcome threshold as
important if the evidence supports it. In a majority council, the same
extension requires two roles to find material impact in their own areas.
Apply these tests to the effect of the first-round choices. An ordinary
schedule slip that leaves a commitment recoverable can be decided immediately.

For example, the government policy can choose which routine delivery gets
the last freighter. If the same conflict could leave a strategic corridor
without supplies, the council could ask Logistics to check whether a
smaller resupply would free the freighter in time for the shipyard delivery.

The council may request one targeted revision round per dispute after the
initial proposals. It asks the relevant planners to evaluate a specific
change. The initial work limit is 64 candidate schedules and 256 owner
compatibility checks in that round, shared across all participants. Use a
deterministic candidate generator that visits only the allowed prefix.
Charge owner checks in canonical owner order before dispatch. An option
requires results from every owner it needs before selection. Parallel
evaluation can batch that ordered work, and worker completion order has
no effect on the budget. Use the latest admission time for a viable plan
to determine whether there is time to revise at the decision boundary. A
postponed decision that leaves no viable admission window is too late.

If plans still conflict after that round, the government policy chooses from
the original and revised options that are still feasible. Record why the
other proposals were blocked. If no option is feasible, preserve any
still-valid commitments and defer the disputed work until a material change,
such as a freighter becoming available or a deadline moving. An exhausted
budget leaves unchecked options unresolved. Record the limit and retain
any verified feasible options. Waiting or expiry still follows the request
rules, and an unfulfilled outcome based on a hard deadline requires the
same evidence that every authorized option misses it.

##### Accepted dispute identity and reopening

Give the council dispute a stable ID for the continuing choice between
competing needs in the same operational episode. Record the request IDs
involved, the tradeoff the council faced, the decision, and whether the
revision round was used. Keep the exact request revisions and resource
claims with each assessment. They can change as the same tradeoff evolves.

The patrol resupply and shipyard delivery remain the same dispute if
Logistics finds a different freighter and the council still has to choose
which delivery meets its window. The defense assembly and controller
remain the same dispute if Industry changes its recipe and the station
still has insufficient stock to serve both. Renewal, revision, a new
bid for the same capacity, or a change in the bottleneck leaves the
existing dispute's revision limit in place while that tradeoff continues.
A later patrol rotation or a new build can lead to a new dispute once
the earlier choice is resolved, even at the same ship or station.

A wake starts with a fresh Logistics assessment. Reconvene the council
only if a committed change alters the feasible choices or consequences
enough to affect the decision and a choice between requester outcomes
still requires council authority. Coalesce changes at the same decision
boundary. If the dispute reopens, retain its ID, prior decisions, and
remaining revision allowance.

| Change | Freighter dispute | Station stock dispute |
| --- | --- | --- |
| Still requires a decision, and the tradeoff materially changes | Patrol reserves fall enough that missing the same delivery window now interrupts an essential patrol. The trips still compete. | The same controller becomes critical to an essential operation while both jobs still compete for scarce regulators. |
| Capacity now serves both | A second suitable ship can meet the other delivery window. Submit both trips through normal owner validation. | Three more regulators arrive before the draws and both jobs can proceed. Submit the compatible work through normal owner validation. |
| The choice and consequences are unchanged | An available ship still cannot reach either destination in time to offer a new option. Keep the prior disposition. | Two more regulators arrive, but the original jobs still compete, no alternative becomes feasible, and the consequences are unchanged. Keep the prior disposition. |

Reopening a council decision concerns the choices still available. Pending
selections can be reassessed. Admitted work continues to count as a valid
commitment until its owner changes it through an authorized process.
Keep the dispute dormant if all options temporarily disappear while the
needs remain live. Close it when the needs are resolved or an admitted
plan removes the tradeoff. If that plan fails and the same live needs
compete again, use the same dispute history and revision allowance.

##### Interacting disputes

Assess disputes together when settling one changes the feasible choices in
another. Suppose the shipyard delivery requires the contested freighter and
draws from the contested regulator pool before departure. Choosing the
freighter in one decision and spending the stock in another could leave
the delivery infeasible.
Build these groups from claims on the same decision view, including joint
capacity constraints that only become binding across three or more options.
Independent choices can still proceed separately.

Keep each continuing dispute ID and record the linked IDs with any joint
decision. A combined decision can spend one revision round only if every
linked dispute has its round available. Spending that round records it on
each participating dispute. If the choices later become independent, each
continuing dispute keeps its own history and used or unused allowance. A
portion split from an earlier dispute inherits that dispute's usage. A new
competitor or temporary link supplies no extra round for an existing dispute.

#### Library evaluation

[TASK-134](../task-list.md#task-134) owns the
[library evaluation](../validation/faction-planning-library-evaluation.md).
The council and its revision limit remain part of Galaxy Command's design.

### Direction to ships

Priorities influence choices among eligible opportunities. Constraints
limit the available work or execution methods. Direct assignments state a
binding outcome within the issuer's authority, with discretion over the
means that the assignment allows. Direction is a planning input. The
[active controller](actor-control-and-orders.md#controller-identity-and-command-eligibility)
submits actor commands through the existing order lifecycle.

| Form | Authority and effect |
| --- | --- |
| Priority | A faction can set priorities for ships under its delegated planning authority. The autonomous controller applies these priorities to discretionary work. A public offer can communicate rewards, deadlines, and conditions to any eligible ship. |
| Constraint | A faction can restrict the work available under its delegated authority. A domain can impose capabilities, access, or safety rules on all ships under its own contract. Public offer terms bind through the offer's admission and commitment rules. |
| Direct assignment | A faction can direct a specific ship whose autonomous controller has delegated that authority. The assignment identifies a required outcome, bounds on execution, and any authorized substitutes. The ship chooses among permissible ways to achieve it. A faction can offer the same work to an independent ship through a voluntary contract. |

Validate the issuer's authority using current control and relationship
state. Affiliation alone does not give a faction the right to command a
ship. A player- or script-controlled ship continues under its active
controller, including the existing rules for retaining suspended base
work. A new faction receives authority only through a valid delegation.
A ship with no applicable delegation uses its autonomous policy and may
accept public offers. Any still-valid public or admitted faction
commitment continues under its owning domain's release, completion, or
failure rules.

Each direction carries an issuer and scope, stable ID and revision, its
objective, and any effective window. Priorities and constraints can cover
a group. A direct assignment addresses one ship and states its acceptance
bounds and any applicable review or expiry conditions. Resolve conflicting
faction directions upstream. The ship reports contradictory directives
as a block to the issuer and continues any valid existing work. At
admission, validate the active-controller generation and the versions of
direction and work used to make the proposal. A change of control,
affiliation, or direction invalidates stale proposals. Changing a
priority or withdrawing an assignment generates updated intent for the
ship and an explicit release request for admitted work where applicable.
The owner handles orders, reservations, and custody through its existing
lifecycle.

The autonomous controller holds local goals alongside faction direction.
Independent ships use authored ship policy, with their own capability,
condition, and accepted commitments as inputs. Initial local goals are
maintaining safe operation, maintaining readiness, and finding viable
work. Author policy by ship role and use committed condition, accessible
opportunities, or changed controller policy to change its priorities.
Faction ships retain the same local safety and readiness inputs. An
existing commitment and valid binding assignment take precedence over
routine local preferences. Later competence under `TASK-042` can change
which options are considered and how outcomes are estimated within the same
eligibility, authority, and admission rules.

Faction planning consumes committed outcomes keyed to the assignment and
order or commitment. Report admission or rejection, meaningful progress
such as a delivery or work-step boundary, waiting with a reason and wake
condition, and completion, release, or failure. Replan when the fact
changes the achievable outcome, capacity, or deadline. Continued movement
within an unchanged plan does not require a new faction decision. Keep
details of player-facing explanations within the applicable observation
scope.

### Ship work selection

#### Initial live work

TASK-136 starts with freight and cargo collection. The existing Logistics
wave selects freight first. General ship selection runs afterward and uses
the cargo collection owner's ordinary order and admission path. Both waves
consider the ship's current autonomy and existing work before starting a
new commitment.

A ship design opts into cargo work with `autonomousCargoCollection`. Omitted
policy leaves the ship's existing behavior in place. An idle autonomous ship
considers individual cargo objects in its principal's committed coverage. It
scores the storage it can actually recover in whole cargo units, then subtracts
one point per started ten simulation seconds of estimated approach and
collection combined. Approach cost is zero for an object already in pickup
range. An object must score above zero. Equal scores favor the lowest object
identity.

The source orders objects by occupied storage and identity before applying
the page limits. After a page without an admission, the selector resumes
one simulation millisecond later at the first unprocessed object. A relevant
change to the ship's inputs or visible cargo invalidates that cursor. An idle
ship with no viable work waits for a change such as new cargo, new coverage,
freed capacity, the end of freight, or the end of a binding assignment.

Admission preserves ordinary cargo contention. A ship order does not claim
exclusive rights to an object. The cargo owner resolves concurrent collections
at settlement and retains cargo and movement authority through interruption
and restore. Owned ship detail exposes the current selection reason, cargo
order, and blocking issuer where applicable.

Mining, public contracts, repair, and patrol can join the selector when
their gameplay owners supply live opportunities and admission.

#### Opportunities and eligibility

The selector supports four kinds of opportunity source. A ship can generate
local service needs, discover action targets from an approved domain view,
evaluate eligible public offers, or receive direct assignments. The shared unit of
selection is concrete work with a target or outcome, which can produce
several orders under an admitted commitment. For example, mining picks a
specific workable deposit, freight picks a feasible shipment, and a patrol
picks a corridor and a coverage window.

A candidate carries a stable source-scoped identity, its source and work
kind, target or required outcome, relevant versions, optional deadline or
eligibility window, and any existing commitment it advances. Candidate
providers supply the typed terms, effect estimates, and prospective resource
claims for their kind of work. The ship uses the
[approved authoritative views](fog-of-war-and-scouting.md#player-facing-boundary)
for discovery. Source data and candidate caches are derived from those
views.

Check cheap exclusions before expensive estimates. The actor-control and
faction-planning contracts govern command and directive authority. The
owning work domains govern installed capability, access, physical target
state, resource bounds, and available execution methods. Shared planning
services can estimate reachability or route cost for the remaining
candidates. An evaluator can mark a recoverably blocked candidate with the
reason and the exact condition that could change it. Owners revalidate
volatile conditions and all claims at admission. A candidate in the work
set confers no right to occupy a dock, claim stock, or take custody of cargo.

#### Comparing different kinds of work

A valid commitment already in progress continues. When the ship can
choose new work, examine eligible candidates in this order.

1. **Safety recovery.** Work required to restore or preserve safe
   operation goes first when the relevant domain has established the
   safety condition. An active commitment yields only through its
   authorized interruption procedure at a safe boundary.
2. **Binding assignment.** An authorized ship assignment is served before
   discretionary work. Its deadline and allowed execution terms govern
   feasibility. A blocked assignment waits on its recorded reason unless
   the issuer releases it or allows compatible work in the meantime.
3. **Discretionary work.** Compare eligible local service, available
   targets, and voluntary offers using the same policy bands. An optional
   candidate has a signed integer net value within its band. Use benefit
   minus execution cost on a shared policy scale. Benefit reflects goal
   fit and urgency. Cost reflects travel and execution time, risk, and
   resource use. Providers supply the estimates, and ship policy supplies
   the scale and weights. Compare bands in priority order, then net
   value descending, then the stable opportunity identity. A candidate
   must beat waiting, represented by zero value, to receive discretionary
   work. Waiting remains meaningful when offers are unprofitable or the
   next eligible opportunity is expected later.

Use the same stable order for permissible alternatives within a binding
assignment or safety need. Score computation uses integer inputs and
rounding specified by policy. Balance values come from authored policy and
can change behavior without changing the admission rules.

#### Admission and contested work

Keep the [existing wave order](../architecture/runtime-orchestration.md#5-deterministic-evaluation-waves).
Before the Logistics assignment and retry wave, expose a stable eligibility
view to the freight owner. Fresh automatic matches can use only ships with
an active eligible autonomous controller, available work capacity, and no
binding direction or confirmed safety need that excludes the match. A
compatible freight assignment can advance a binding direction if that
direction authorizes it. Previously accepted transport work follows the
transport owner's retry lifecycle. A freight match committed in that
wave occupies the ship for the later general selection wave.

General selection reads the committed post-freight view and produces
ordered candidate proposals independently per ship. Merge ship proposals
by stable ship ID. Ask the relevant domain owner to admit the first
still-valid candidate for each ship. If another ship consumed the last
available capacity, try the next authorized candidate already evaluated
within that ship's budget. A rejected candidate creates no order or
commitment and leaves the current work intact. The owner allocates command,
order, and reservation identifiers at deterministic commit. Accept at
most one new commitment per ship in a wave.

Retain the existing domain reducer for freight. The general merge coordinates
new kinds of work with their owning domains and does not run a second freight
matching algorithm. Ordinary admitted work uses the existing command and
order types. A multi-order commitment advances only after the owner
commits the applicable step outcome.

#### Waking and interruption

Wake selection on a meaningful committed change. Examples include becoming
idle, completion or failure of a commitment, changed authority or
direction, a new eligible offer, relevant capability or access changes,
and a known window opening. Coalesce relevant signals for one ship at a
decision boundary. Use a simulation-time wake for a change caused by
time itself. Otherwise keep the recorded reason and wait for a matching
event. A resource rejection may try the next evaluated candidate in the
current wave. After that, wait for a relevant change before retrying the
same candidate. General selection does not poll waiting ships.

An increase in optional value or routine faction urgency is insufficient
to interrupt accepted work. A committed safety condition, loss of
eligibility, or authorized release can request interruption. The owning
domain settles or retains orders and claims at an authorized boundary.
For example, a ship in non-interruptible connector transit finishes that
leg before it can divert. A loaded ship retains cargo custody until the
transport owner delivers or settles it under an authorized procedure.
When an assigned patrol diverts for necessary repair, report the lost
coverage, keep the desired coverage outcome with its owner, and recheck
the validity of resuming once the repair completes. Use the existing
order states and controller override behavior.

#### Bounded work, save, and explanation

Index opportunities by owning domain, location, and applicable ship
capabilities. Begin with a maximum of 32 cheaply screened candidates and
four expensive feasibility evaluations per ship per wave. Admit from at
most those four evaluated candidates. Sources and reducer enumerate a
stable pre-order by priority band, inexpensive estimate, and identity.
If a page exhausts its evaluated candidates and more remain for the
highest outstanding band, continue at the first unprocessed candidate at a
later planning boundary. This includes candidates already screened but
still awaiting expensive evaluation. Prefer the completed batch's best
eligible candidate when it can be admitted in the highest outstanding
band. Otherwise finish searching that band before admitting lower-band
work. This scheduled work continues a finite search. A blocked candidate's
unchanged conditions do not trigger a rescan. A relevant source revision
invalidates its cursor. Batch discovery and evaluation over ranges of ships
and keep authoritative effects in the commit wave.

Save local policy and objectives, live directive references and revisions,
accepted commitment references and progress, and authoritative wait
reasons, dependencies, and scheduled continuation cursors. Recreate
discovery indexes, cached estimates, and candidate lists on restore.
Resume later work at the same logical boundary. Save and restore must
retain the same committed outcome and ordered facts for identical inputs.
A single-thread reference and different legal batch partitions must
also agree on those outcomes.

Publish a bounded explanation for the chosen result or waiting state,
including the source of direction and the primary reason, with the
existing order and observation projections. Owned ships can show their
current local or assigned objective and relevant blockers. Explanations
for other ships disclose only facts visible to the player. Diagnostics
can retain the fuller candidate trace outside player observation state.

## Scenarios for testing the answers

| Scenario | Expected outcome |
| --- | --- |
| Two freighters prefer one eligible haul with limited destination capacity. | The Logistics reducer admits the lower stable ship ID first. The next ship can try its next eligible match. The general wave observes the committed jobs. |
| An equipped miner finds a reachable deposit that depletes while it approaches. | The miner can select work without a posted job. The owner handles failure or waits only if a relevant recovery condition exists. The next decision uses the committed target state. |
| A patrol ship develops a confirmed safety need while traversing a connector. | It finishes the non-interruptible leg, requests a safe release, and reports the coverage consequence. The owner revalidates the assignment after repair. |
| An independent ship is deciding between a voluntary supply contract and local service. | Binding terms begin only at admission. A confirmed safety need takes precedence, while noncritical readiness and profitable work compare within discretionary policy. |
| A faction-controlled ship loses authority after evaluation and before admission. | The stale proposal fails validation. Admitted orders and cargo remain governed by their owners. |
| An idle ship lacks access to a service and later gains it. | A relevant access fact wakes selection once. Unrelated facts do not create a retry. A restored wait has the same outcome as an uninterrupted wait. |
| Two worker partitions evaluate the same world, including a contested opportunity and a candidate continuation. | Stable merge, owner checks, and saved cursor state yield the same committed choices and ordered facts. |
