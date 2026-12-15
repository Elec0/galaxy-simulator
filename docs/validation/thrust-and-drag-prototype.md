# Thrust and drag prototype

The flight range supplied the baseline for the shared flight model in
[TASK-139](../task-list.md#task-139). Run the standalone experiment from the
repository root.

```sh
python3 benchmarks/experiments/thrust-and-drag/maneuvers.py
```

## Playable Godot flight range

Open the standalone project in Godot, or launch it from the repository root:

```sh
godot --path benchmarks/experiments/thrust-and-drag/godot
```

Choose either ship and one of the four trials. The 50 m and 250 m trials have
a marked stopping point and a fixed-heading reference approach to compare
against manual flight. The reversal trial starts at half forward equilibrium
and waits for input. The cruise trial starts at rest and aligns to the
horizontal runway. Use **C** to arm cruise and commit to full forward thrust.
Use **A/D** to align with the runway, or **C** to cancel. At the speed and
alignment gate, cruise engages at the ship's current speed. In the cruise
trial, **Cruise thrust ramp** defaults to **Slow** (4 s), the preferred setting
from the playtest. Choose **Fast** (0.5 s) to compare. The choice applies at the
next cruise entry. Both settings ease from normal
forward thrust to 20 times that thrust against the same radial drag. They
reach peak thrust at different times and approach the same equilibrium speed
for a given ship, about 271 m/s for the freighter and 497 m/s for the agile ship.

Use **A/D** to steer the course during cruise and during the drag-only
dropout that begins when you press **C**. The turn-rate multiplier is the
maneuver threshold divided by current speed, up to 1. At full cruise with the
default tuning, the 90% gate gives about 20% of the ordinary turn rate.
Ordinary flight controls resume at maneuver speed, and with no input the ship
keeps coasting on the same drag curve.

Use **W** for forward thrust, **A/D** to turn, and **Q/E** to strafe. **S**
brakes when pressed with positive forward velocity. Release and press **S**
again at the stop to apply reverse thrust. Use **R** to repeat the trial.
Changing a tuning control resets the chosen trial. The main game retains its
own flight settings while this range is used to try candidate tuning.

The two fixtures are synthetic. The slow freighter has 4 m/s² forward thrust,
a 60 m/s forward equilibrium, and an 18°/s turn rate. The agile ship has
12 m/s², 110 m/s, and 70°/s. Both use a drag floor of 2% of their stock engine
rating, reverse thrust at 20%, and lateral thrust at 15%. The quadratic drag
coefficient is calibrated to each stock ship's equilibrium and stays constant
when an engine upgrade raises thrust.

## Numerical reference results

| Maneuver | Slow freighter | Agile ship |
| --- | ---: | ---: |
| 50 m approach, fixed heading | 11.73 s | 6.78 s |
| 250 m approach, fixed heading | 25.67 s | 14.86 s |
| 250 m, turn and brake with main drive | 18.79 s | 9.51 s |
| 250 m, turn and brake, restore heading | 28.79 s | 12.09 s |
| Brake from half forward equilibrium | 26.24 s / 343.66 m | 16.04 s / 385.02 m |
| Reach half reverse equilibrium after braking | 45.86 s | 28.02 s |
| Reach the 95% cruise-entry gate | 28.04 s / 1,068.94 m | 17.13 s / 1,197.60 m |
| Complete cruise entry with the original 10 s spool | 38.04 s / 1,638.94 m | 27.13 s / 2,242.60 m |

On a 250 m approach, charging for the final turn makes the direct brake
faster for the freighter. The agile ship still benefits from turning and
braking with the main drive. On a 50 m approach, the agile ship only benefits
if it may finish nose-reversed. The planner needs to score the complete
maneuver against the actual heading requirement.

With drag held constant, moving from 20% to 30% reverse thrust shortens the
half-speed stop by about 27% on both ships. At 15% lateral thrust, three
seconds of strafe from rest move the freighter 2.34 m and the agile ship
7.00 m. These are useful cases for judging the feel of a small correction.

Raising the cruise threshold from 90% to 95% adds 5.51 s before spool for the
freighter and 3.37 s for the agile ship. Going from 95% to 99% adds another
12.47 s and 7.63 s respectively. The prototype requires the nose and actual
course to align within 3°. Its 10-second spool case remains available for
comparison with the Godot range's immediate entry. The gate, alignment
tolerance, and directional thrust ratios are trial values.

## Prototype boundary

The planner computes phases for straight approaches and executes them with
the same thrust and drag step used for manual inputs. The script checks
against smaller time steps and verifies stop accuracy, independent thrust,
continued drag while strafing, and cruise eligibility. The Godot range ports
the motion step for hands-on testing in a separate project.

## Main-game playtest

The development-preview courier reached cruise about 45 simulated seconds
after arming from rest. It covered approximately 274 m in its first second
in cruise and 1,214 m from the tenth to the eleventh second. Two simulated
seconds of right steering changed the course by about 19°. In throttle mode,
X entered drag-only dropout. The ship then continued braking to a stable
stop after ordinary flight resumed. These measurements use the native Godot
controls and the bundled ship's 300 m/s stock calibration.

The waypoint playtest used the production session and map-append command.
Two straight 25 km legs took 2:43 in one cruise, compared with 4:40 for
separate stops. Two 25 km legs at a right angle took 4:48 after splitting
the inbound cruise approach from the local turn. The earlier whole-leg turn
took 11:33 and swung about 3.3 km off the inbound line. The current turn stayed
within about 5 m of that line and crossed the waypoint at about 2.9 m/s.
Separate stops took 4:42 on the same right-angle route. The sharp turn therefore
preserves motion through the waypoint but still takes about five seconds more.

## Fleet planning cost

A synthetic same-system batch combined stock ships on routine 5–51 km legs,
outer 600–1,000 km legs, and right-angle fly-through routes in a 2:1:1 ratio.
An M3 Pro Release build issued every move at one simulation boundary. The
measured planning times include command submission and selected route binding.

| Ships | Issue and plan all orders, before to after | Allocated during planning, before to after | Retained after planning, before to after |
| ---: | ---: | ---: | ---: |
| 240 | 3.71 s to 2.01 s | 1,330 MiB to 336 MiB | 530 MiB to 248 MiB |
| 960 | 22.94 s to 8.03 s | 5,322 MiB to 1,345 MiB | 1,587 MiB to 712 MiB |

The paired runs agree on exact movement at 18 timestamps, their observed
phase boundaries, every terminal destination, and the fact digest. The
240-ship case also agrees with four interaction workers configured. This
workload has no active interaction domains and orders were planned serially.

Trial braking uses the same fixed-point calculation as committed motion and
allocates no route geometry. The selected samples supply swept-range
polynomials and checkpoint rates when a reader requests them. Range queries
visit only samples in their time window. The runtime still processes each
burst synchronously. [TASK-140](../task-list.md#task-140) tracks the remaining
session responsiveness work.
