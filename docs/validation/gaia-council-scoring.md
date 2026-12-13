# Gaia council scoring evaluation

[Library evaluation](faction-planning-library-evaluation.md) · [TASK-134](../task-list.md#task-134) · [Council design](../systems/autonomous-ship-work-selection.md#faction-council)

For the freighter dispute, direct C# already produces clear reasons for
selecting or rejecting a proposal. Adding weighted utility changes when
one benefit can compensate for another. That is a planner policy choice
with tuning cost. The owner selected direct C# for proposal scoring
and deferred Gaia. The experiment leaves evaluation factors, weights,
and voting behavior open for council design.

## License and scope

At upstream revision `28dd323`, GitHub reported no license in the repository
metadata, the license endpoint returned HTTP 404, and the complete
repository tree contained no license or redistribution terms file. The
README and project metadata supplied no permission to reuse. The
experiment uses independently written C# and has no Gaia dependency.
[Pinned repository](https://github.com/TommyMalone/Gaia/tree/28dd323b5d88b6ef13c1550cdf9af35208b94684) · [License endpoint](https://api.github.com/repos/TommyMalone/Gaia/license)

Gaia documents vetoes, choosing among the highest-ranked options by
weighted chance, XML authoring, and diagnostics that record decisions.
The experiment uses those scoring concepts. It selects the highest
utility deterministically and shows illustrative weighted selection
shares beside that choice. It does not measure Gaia's library runtime,
authoring tools, or diagnostic completeness.
[Pinned Gaia README](https://github.com/TommyMalone/Gaia/blob/28dd323b5d88b6ef13c1550cdf9af35208b94684/README.md)

## Shared freighter dispute

Only one freighter can depart. Each role evaluates patrol resupply, the
shipyard delivery supporting two committed builds, and depot
replenishment. The fixtures supply synthetic effects in hours and
eligibility reasons. The scores are per-role recommendations. The
experiment leaves vote aggregation, chair authority, and charter
precedence to the council design.

Both policies exclude infeasible proposals and compare the role's
protected objective rank first. The direct C# baseline then compares
primary effect, supporting effect, transit time, and stable proposal ID,
in that order. The utility model compares a weighted sum within the same
rank, followed by stable ID. Every primary hour contributes four points.
Supporting hours contribute three points for Military and two for the
other roles. The transit term is ten minus transit hours in this fixture.
These inputs and weights are experiment assumptions.

| Role | Primary / supporting effect | Routine utility, patrol / shipyard / depot | Both policies prefer |
| --- | --- | --- | --- |
| Military | Patrol readiness / depot reserve | 59 / 4 / 48 | Patrol. It gives 12 readiness hours against the depot's 3. |
| Industry | Build delay avoided / depot reserve | 9 / 60 / 38 | Shipyard. It meets the protected build commitment at rank 1. |
| Logistics | Depot reserve / patrol readiness | 37 / 4 / 52 | Depot. It adds 10 reserve hours against the patrol delivery's 2. |

The utility trace shows the contribution of each factor. For example,
Logistics explains its 52-point depot preference as 40 reserve points,
6 patrol points, and 6 transit points. The direct trace identifies the
first decisive comparison. Both can report a feasibility veto, a rank
decision, or a stable-ID tie.

## What changes the recommendation

| Changed fact | Result |
| --- | --- |
| The depot can cover 11 patrol hours and add 10 reserve hours | Military's direct preference stays with resupply for its 12 patrol hours. The weighted preference switches to the depot, 80 to 59, because reserve and transit make up the one-hour patrol difference. |
| Patrol resupply now protects an essential operation | Military puts it in the higher tier. Both select patrol even though the depot still has more utility. |
| The shipyard route misses the actual delivery deadline | All roles reject the shipyard proposal. Industry prefers the depot as the only remaining option that avoids some build delay. |
| Patrol and depot have equal scored effects and transit for Logistics | Both deterministic policies choose the stable lower proposal ID. |
| Every proposal is infeasible | Every role returns no recommendation and reports the separate veto reasons. |

The Military crossover is sensitive to tuning. In the case where the
depot helps patrol, reserve weight zero yields patrol at 53 to 50.
Weight one yields depot at 60 to 55. A weighted-choice policy is a
separate decision. In the routine case, the documented rank-and-weight
structure applied to these illustrative scores would give Military
about a 53% patrol share and Logistics about a 56% depot share.
Industry's sole rank-1 shipyard option would have the entire share.

The comparison matched expectations on six disputes covering three
roles. Reversing proposal order preserved rankings, and two independent
processes produced identical explanations. This supports a native
baseline with structured reasons. Weighted scoring is useful if the
owner wants explicit tradeoffs such as exchanging one patrol hour for
more reserves. Those weights and whether they affect votes remain
design decisions.

## Reproduce

Run the standalone experiment with the .NET 10 SDK.

```sh
dotnet run --project benchmarks/experiments/council-proposal-scoring/CouncilProposalScoring.csproj --configuration Release
```

The expected transcript digest is
`1890DFDC443A3E2942A367AF2E89EDCC44FA094D339E991887E722052B784ED8`.
