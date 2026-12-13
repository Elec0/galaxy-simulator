# OpenRA planner organization review

[Library evaluation](faction-planning-library-evaluation.md) · [TASK-026](../task-list.md#task-026) · [Faction council](../systems/autonomous-ship-work-selection.md#faction-council)

OpenRA is a useful precedent for giving specialized modules clear
responsibilities and explicit ways to communicate. Its bot host runs
those modules and dispatches orders. Galaxy Command also needs a council
decision when feasible proposals compete for the same asset. The
applications below are proposals for owner review.

## How OpenRA organizes the work

This review follows Red Alert's configuration and the corresponding
implementation at revision `b70cab2`. The evidence is from source.

| Pattern | What the implementation does |
| --- | --- |
| Reuse modules with different settings | Red Alert defines rush, normal, turtle, and naval profiles. Conditions enable the relevant modules. Rush and naval use the same harvester implementation as normal and turtle, with an initial target of two harvesters versus four. [Profile configuration](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/mods/ra/rules/ai.yaml#L1-L31) · [Harvester settings](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/mods/ra/rules/ai.yaml#L84-L93) |
| Ask a specialist to do its own work | Harvester detects a shortfall and asks UnitBuilder for a replacement when no matching request is pending. UnitBuilder checks production queues and attempts the first pending request on its feedback cadence. It removes the request after the attempt, including when no eligible queue is free. [Harvester](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/OpenRA.Mods.Common/Traits/BotModules/HarvesterBotModule.cs#L163-L181) · [Request handling](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/OpenRA.Mods.Common/Traits/BotModules/UnitBuilderBotModule.cs#L87-L137) · [Queue selection](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/OpenRA.Mods.Common/Traits/BotModules/UnitBuilderBotModule.cs#L157-L181) |
| Share constraints and observations | BaseBuilder supplies a production pause condition when refinery count is too low. SquadManager reports idle units, which UnitBuilder considers before adding discretionary production. Harvester and BaseBuilder both consult the enabled resource map. [BaseBuilder](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/OpenRA.Mods.Common/Traits/BotModules/BaseBuilderBotModule.cs#L257-L275) · [SquadManager](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/OpenRA.Mods.Common/Traits/BotModules/SquadManagerBotModule.cs#L338-L345) · [UnitBuilder](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/OpenRA.Mods.Common/Traits/BotModules/UnitBuilderBotModule.cs#L82-L125) |
| Spread repeated work over time | The resource map refreshes one region per update interval. Harvester staggers scans and limits expensive resource searches per tick. UnitBuilder checks one valid discretionary queue category per feedback tick. [Resource map](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/OpenRA.Mods.Common/Traits/BotModules/ResourceMapBotModule.cs#L99-L141) · [Harvester scans](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/OpenRA.Mods.Common/Traits/BotModules/HarvesterBotModule.cs#L137-L187) · [UnitBuilder cadence](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/OpenRA.Mods.Common/Traits/BotModules/UnitBuilderBotModule.cs#L93-L125) |

`ModularBot` calls enabled modules sequentially. They put orders into a
shared FIFO, and the host issues a portion of the backlog each tick.
Replays use recorded orders with the bot disabled. These paths
demonstrate order dispatch and direct coordination. Galaxy Command's
council arbitration and deterministic re-evaluation have separate
requirements. [ModularBot lifecycle](https://github.com/OpenRA/OpenRA/blob/b70cab2b43d831039b21528ac88f46180ae02b88/OpenRA.Mods.Common/Traits/Player/ModularBot.cs#L65-L118)

## What to apply to the faction council

1. **Share planner implementations across factions.** Let authored settings
   express operating aims such as reserve targets and readiness goals.
   Keep government style responsible for who resolves contested proposals
   and how. Both fit the council's existing separation of roles and
   authority.
2. **Pass needs and evidence between specialists.** A need should name the
   requesting role, desired result, deadline, and consequence of delay.
   The receiving role can return feasible options, shared claims, or a
   blocking reason. Identify operating constraints separately from
   physical capacity so the council can apply the approved policy.
   Correlate an outstanding need so a planner can see
   whether it was covered, blocked, or superseded. That gives a blocked
   need an explicit path to reconsideration when capacity changes.
3. **Publish a shared committed view.** Read the same stock, capacity,
   commitments, and available routes when assessing competing proposals.
   Refresh expensive derived views in bounded batches. Schedule work
   independently of worker completion order, and compare proposals from
   the same decision view. Existing domain owners revalidate and commit
   accepted effects.

In the freighter dispute, Military can state how long the patrol can wait,
and Industry can state which build commitments depend on the delivery.
Logistics can assess both needs using the same freighter and loading-slot
view while also proposing its own depot replenishment. The council sees
the conflicting claims and their consequences. It applies the government
policy or uses the approved one-round revision to ask whether a smaller
resupply would let both deliveries proceed. The transport owner commits
the chosen work through the existing lifecycle.

The [faction planning design](../systems/autonomous-ship-work-selection.md#planning-architecture)
specifies the proposal and assessment fields, planner cadence, chair
selection, and voting rules. This review imports no OpenRA code.
