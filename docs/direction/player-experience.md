# Player experience

[Documentation index](../README.md) · [Task list](../task-list.md) · [Vision](vision.md) · [Navigation and spatial architecture](../architecture/navigation-architecture.md) · [Actor control and order lifecycle](../systems/actor-control-and-orders.md)

## Starting position

The player begins with a single owned ship and limited resources. The exact starting roles remain open, but the command model should support activities such as hauling, mining, scouting, escorting, and trading.

The player can select a ship on the system or galaxy map and issue orders.
The player should also be able to take direct control of any ship they own and
fly it with WASD-like inputs. [TASK-137](../task-list.md#task-137) tracks manual
flight.

On a system map, the player may choose a position or entity as a destination.
For travel to another system, navigation composes local movement with the
required gate or other connector transitions. The player specifies the desired
destination rather than manually encoding those travel legs in the order.

## Command model

Initial orders may include:

- Move to a location or system
- Dock at a station
- Buy, sell, load, or unload cargo
- Mine or collect a resource
- Escort or follow another ship
- Patrol or defend an area
- Attack, withdraw, or avoid hostiles

As ownership grows, the same interactions apply to groups, fleets, routes, and standing orders. Automation should be optional: a player may closely direct one ship or delegate routine work across many ships.

## Manual flight

[TASK-138](../task-list.md#task-138) owns the control design.

### Taking and releasing control

Select an owned ship and choose **Take Control** in its ship panel. The player
flies one ship at a time. Selecting another ship for inspection leaves manual
control on the current ship. Taking control preserves the ship's heading and
velocity, suspends its active order and queue, and starts in momentary mode.

**Release Control** hands the ship back at its current position, heading, and
velocity. The game rechecks the suspended orders and automatically replans and
resumes valid work from the ship's current state.

**Switch Control** transfers manual control directly to another eligible owned
ship and keeps the current flight mode. A successful switch releases the
previous ship under the same order resumption rules. If the switch fails, the
player keeps control of the current ship. After a successful switch, held
flight keys must be released and pressed again before they affect the new ship.

If the ship is destroyed or otherwise becomes ineligible for manual flight,
the game ends manual control, clears flight inputs, and pauses the simulation.
The camera stays on the previously controlled ship when it can still be shown,
or on the location where the player lost control. The view stays open and the
game tells the player why control ended.

### Map orders during manual flight

For the ship under manual control, right-click replaces its suspended active
order and queue with the new move. Shift-right-click appends the move to the
suspended queue and makes the preceding compatible move a fly-through. Both
actions leave manual control active. The orders start
after control is released, subject to the same revalidation as other suspended
work.

### Flight panel and camera

The flight panel stays visible when the player selects another entity. It shows
the piloted ship, the current control mode, and the target speed in throttle
mode. It provides the mode toggle and **Release Control** action.

The camera follows the piloted ship by default. The player can toggle follow
off to pan independently and toggle it back on to follow the ship again.
Changing camera follow leaves manual control active.

### Manual flight controls

In both modes, **A/D** turn the ship left or right and **Q/E** strafe left or
right. In momentary mode, **W** applies forward thrust. **S** brakes
if the ship has positive velocity along its nose when the key is pressed.
Holding that press continues braking through a stop. To apply reverse thrust,
press **S** with zero or negative velocity along the nose. Pure sideways drift
counts as zero forward velocity.

In throttle mode, **W/S** raise and lower a persistent target velocity along
the ship's nose. The ship applies thrust or brakes to approach that target.
**S** can lower it past zero into sustained reverse. Releasing either key holds
the current target. **X** sets the target to zero and actively brakes to a
full stop, including sideways drift.

Manual flight uses the same braking model as automatic flight.
[TASK-139](../task-list.md#task-139) tracks cases where passive drag stops a
ship sooner than active braking.

Holding **W/S** changes the target by the same fraction of the ship's maximum
sub-cruise speed per simulation second on every ship.

When the player enters throttle mode, its initial target is the ship's
current velocity along its nose. A successful switch to another ship while in
throttle mode initializes the target from the new ship's velocity along its
nose. The target is bounded by the ship's sub-cruise speed limit, including
when taking over a ship already moving faster than that limit.

### Simulation speed during manual flight

Manual flight caps the running simulation speed. The cap defaults to `1x` and
the player may change it to any speed in the active
[running-speed ladder](../application/time-and-pacing.md#configurable-speed-ladder).

The selected running speed is independent of the cap. While the player flies,
the simulation runs at the lower of the selected speed and the cap. Switching
ships keeps the cap in effect. Releasing control removes the cap and leaves
the selected speed in place.

Taking, switching, or releasing control preserves pause. Pausing also
preserves the throttle target. After unpausing, any held flight key must be
released and pressed again before it affects the ship.

If a manual flight path would leave the
[supported coordinate range](../architecture/system-local-coordinate-scale.md#precision-bounds-and-numerical-safety),
the ship stops at its last valid position and the simulation pauses. The
player keeps manual control and sees why the ship stopped. Flight inputs and
the throttle target are cleared so the player can steer back into range after
unpausing.

### Saving and loading during manual flight

A save made during manual flight preserves the controlled ship, flight mode,
throttle target when applicable, and suspended orders. Loading restores manual
control and leaves those orders suspended. The simulation starts paused and
clears held flight inputs, so the player can see the restored state before
resuming flight.

## Information model

Selecting an entity should expose its current state and relevant history. Depending on the entity, this may include:

- Current order and reason for that order
- Route and estimated arrival time
- Cargo, inventory, or production queue
- Owner, relationships, and known threats
- Recent transactions and material sources
- Current faction or player objective

The interface distinguishes player-visible information from complete internal
state through the spatial sensor coverage defined in [Fog-of-war and
scouting](../systems/fog-of-war-and-scouting.md). Player-owned ships, stations, and
deployables reveal current state within their sensor radii. Non-owned ships
disappear outside coverage, while discovered stations and stationary
deployables retain a stale last-observed view until sensors return.

## Progression

Progression is primarily economic and organizational rather than character-level. Potential paths include:

- Improving or replacing the initial ship
- Purchasing additional ships
- Establishing repeatable trade and mining operations
- Building stations and production capacity
- Hiring or configuring automation
- Forming fleets and controlling territory
- Cooperating or competing with factions

The game should not require expansion. Remaining a small independent operator should stay viable and meaningful.

## Player impact

Player actions enter the same systems used by autonomous actors. Buying materials can create shortages, destroying a freighter can interrupt production, and adding a factory can alter regional trade.

See [Factions and strategic behavior](../systems/factions.md) for how non-player powers respond.
