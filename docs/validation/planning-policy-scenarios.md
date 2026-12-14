# Faction and ship planning scenarios

[Planning contract](../systems/autonomous-ship-work-selection.md) · [Faction planning](../task-list.md#task-026) · [Ship selection implementation](../task-list.md#task-136)

The [reference fixtures](../../benchmarks/experiments/planning-policy/test_reference.py)
exercise the decision rules with controlled inputs. Resource feasibility
checks have independent small-case oracles based on occupied ticks and
inventory prefix balances. The fixtures use supplied facts for such
things as authorized release, route feasibility, and delivery bounds.
The runtime owners must establish those facts when implementing the
planning contract.

| Situation | What the scenarios check |
| --- | --- |
| Two deliveries need one freighter | Exclusive occupancy conflicts; the four-unit patrol option releases the ship exactly in time for the shipyard; a second fully eligible ship removes the need for adjudication. |
| Two jobs need the same stock | Check the running balance with an exact-time receipt, late replenishment, prior draws, and replacement inputs. Three individually compatible pairs can exceed a common pool together. |
| One delivery needs a freighter and disputed parts | Either owner can prevent dependent admission. Independently useful work can proceed only if the decision authorizes that partial outcome. |
| The same options reach each government style | Default charter, chair preference, majority voting, charter fallback, hard constraints, equal outcomes, and proposal arrival order. |
| Search reaches a planning cap | Candidate and owner-check caps leave an incomplete search. The council can still use options already verified. |
| Claims or request terms change | Renewal and revision retain identity, replacement links a new ID, and stale assessments fail the revision check. Changed facts only return to the council when a choice still exists. Joint revision spends each participating allowance and split disputes retain that history. |
| A request has a latest delivery time | A delivery at the cutoff remains eligible. A proven miss closes the request. A soft review wake follows its separate time. Relevant facts coalesce at the same timestamp. |
| Planning has more dirty goals than one wave can handle | Tier, rank, queue age, and the allowance produce a deterministic batch. The model carries deferred work forward. |
| Safety, standing assignments, and opportunistic work compete | Optional work must beat waiting. Eligibility precedes ranking. Authority revisions and control changes invalidate stale submissions. |
| Two ships pursue the same opportunity | Stable ship order, rejected alternatives, freight precedence, and a bounded fallback preserve compatible admissions. |
| Work is already underway | Cancellation needs authority, owner approval, and a safe boundary. Existing transport regressions cover cargo custody and unloading reservations. |
| A ship resumes an unfinished search | The saved cursor resumes the next candidate and a relevant source change invalidates it. Restored wait dependencies respond to the same committed events. Serial and partitioned reference evaluation give the same admissions. |

Run from the repository root with Python 3.10 or later.

```sh
PYTHONDONTWRITEBYTECODE=1 python3 -m unittest discover -s benchmarks/experiments/planning-policy
```

The [freight disruption experiment](simsharp-freight-disruption.md) runs
the current transport and inventory owners through scheduled recovery,
permanent blockage, and contention. Existing connector traversal and
save continuation regressions exercise the underlying order lifecycle.

## Live simulation checks

The [runtime freight tests](../../tests/GalaxyCommand.Simulation.Tests/Factions/Planning/FactionPlanningRuntimeTests.cs)
run requests and goals through GameSession, the planning wave, and the
existing transport board. They cover the default dispute, hard-bound
expiry, wake suppression, in-flight request changes, and an exact
handoff between two trips on the same freighter. A saved continuation
produces the same encoded outcome under different host worker bindings.
The planning read and commit path uses the serial reference order.

The [stock cases](../../tests/GalaxyCommand.Simulation.Tests/Factions/Planning/FactionPlanningStockIntegrationTests.cs)
and [admission cases](../../tests/GalaxyCommand.Simulation.Tests/Factions/Planning/FactionPlanningAdmissionIntegrationTests.cs)
cover all government styles, coexisting partial schedules, cumulative
stock and storage limits, independent factions using a shared inventory,
and restore before a blocked facility receives new stock.

The [emergency release case](../../tests/GalaxyCommand.Simulation.Tests/Factions/Planning/FactionPlanningEmergencyIntegrationTests.cs)
checks that a moving freighter keeps its claims until the transport
owner reaches a safe boundary. A late delivery can miss its request
cutoff while Transport retains cargo and its unloading job. The
[direction cases](../../tests/GalaxyCommand.Simulation.Tests/Factions/PlanningDirectionRuntimeTests.cs)
check delegated visibility, effective windows, and rejection of stale
controller proposals. The
[session freight cases](../../tests/GalaxyCommand.Simulation.Tests/Session/GameSessionEconomySetupTests.cs)
check that a new match requires an idle autonomous ship. They also check
reevaluation on order completion, override release, and controlled-motion
release. The
[freight and cargo integration cases](../../tests/GalaxyCommand.Simulation.Tests/Actors/Orders/AutonomousCargoFreightIntegrationTests.cs)
exercise freight precedence and admission after a binding assignment expires.

The [save continuation case](../../tests/GalaxyCommand.Simulation.Tests/Persistence/Saves/GameSessionSaveContinuationTests.cs)
captures an override release before the freight wave runs. The restored and
uninterrupted sessions admit the same trip and produce identical facts and
encoded checkpoints.

The [cargo ranking tests](../../tests/GalaxyCommand.Simulation.Tests/Economy/Cargo/AutonomousCargoSelectionTests.cs)
cover cost rounding, recoverable whole units, stable ties, and both page
allowances. The [cargo order cases](../../tests/GalaxyCommand.Simulation.Tests/Actors/Orders/CargoCollectionOrderTests.cs)
exercise ordinary command admission, waiting for an appearance, scripted
interruption, and retry after the cargo owner settles contention. The
[cargo save cases](../../tests/GalaxyCommand.Simulation.Tests/Persistence/Saves/AutonomousCargoSaveContinuationTests.cs)
retain the pending page, accepted order, and collection timer across restore.
