"""Run with python3 benchmarks/experiments/thrust-and-drag/maneuvers.py."""

from dataclasses import dataclass, replace
import math


@dataclass(frozen=True)
class Ship:
    name: str
    stock_engine: float
    stock_equilibrium: float
    turn_rate: float
    drag_floor_fraction: float = 0.02
    reverse_fraction: float = 0.20
    strafe_fraction: float = 0.15
    engine_override: float | None = None
    reverse_override: float | None = None
    left_override: float | None = None
    right_override: float | None = None

    @property
    def engine(self):
        return self.stock_engine if self.engine_override is None else self.engine_override

    @property
    def floor(self):
        return self.stock_engine * self.drag_floor_fraction

    @property
    def drag_coefficient(self):
        return (self.stock_engine - self.floor) / self.stock_equilibrium**2

    @property
    def equilibrium(self):
        return math.sqrt((self.engine - self.floor) / self.drag_coefficient)

    @property
    def reverse(self):
        return self.engine * self.reverse_fraction if self.reverse_override is None else self.reverse_override

    def lateral(self, command):
        override = self.left_override if command >= 0 else self.right_override
        return self.engine * self.strafe_fraction if override is None else override


@dataclass(frozen=True)
class Motion:
    x: float = 0
    y: float = 0
    vx: float = 0
    vy: float = 0
    heading: float = 0


def advance(ship, motion, longitudinal, lateral, seconds):
    """Use the same independent body-axis inputs and radial drag for every driver."""
    nose_x, nose_y = math.cos(motion.heading), math.sin(motion.heading)
    forward = longitudinal * (ship.engine if longitudinal >= 0 else ship.reverse)
    strafe = lateral * ship.lateral(lateral)
    tx = nose_x * forward - nose_y * strafe
    ty = nose_y * forward + nose_x * strafe

    # Split thrust around an exact drag step. Drag can remove drift without
    # overshooting zero even when the remaining stopping time is a partial step.
    vx = motion.vx + tx * seconds / 2
    vy = motion.vy + ty * seconds / 2
    speed = math.hypot(vx, vy)
    if speed:
        floor, k = ship.floor, ship.drag_coefficient
        angle = math.atan(speed * math.sqrt(k / floor)) - seconds * math.sqrt(k * floor)
        scale = math.sqrt(floor / k) * math.tan(max(0, angle)) / speed
        vx, vy = vx * scale, vy * scale
    vx += tx * seconds / 2
    vy += ty * seconds / 2
    return Motion(motion.x + (motion.vx + vx) * seconds / 2,
                  motion.y + (motion.vy + vy) * seconds / 2, vx, vy, motion.heading)


def run_for(ship, motion, longitudinal, lateral, duration, step):
    """Split the final sample so planned phase boundaries are shared with execution."""
    steps = int(duration / step)
    for _ in range(steps):
        motion = advance(ship, motion, longitudinal, lateral, step)
    return advance(ship, motion, longitudinal, lateral, duration - steps * step)


def stop_profile(ship, speed, thrust):
    """Time and distance for a fixed-heading brake against existing motion."""
    base, k = ship.floor + thrust, ship.drag_coefficient
    return (math.atan(speed * math.sqrt(k / base)) / math.sqrt(k * base),
            math.log1p(k * speed**2 / base) / (2 * k))


def accelerate_profile(ship, speed, thrust):
    """Time and distance to an attainable speed starting at rest."""
    net, k = thrust - ship.floor, ship.drag_coefficient
    if net <= 0 or speed >= math.sqrt(net / k):
        raise ValueError("Requested speed must be below the thrust and drag equilibrium")
    return (math.atanh(speed * math.sqrt(k / net)) / math.sqrt(k * net),
            -math.log1p(-k * speed**2 / net) / (2 * k))


def approach(ship, distance, step):
    """Plan a straight, start-and-stop move that preserves the original heading."""
    k = ship.drag_coefficient
    decay = math.exp(-2 * k * distance)
    ratio = (ship.engine - ship.floor) / (ship.reverse + ship.floor)
    peak = ship.equilibrium * math.sqrt(-math.expm1(-2 * k * distance) / (1 + ratio * decay))
    accelerate_time, brake_point = accelerate_profile(ship, peak, ship.engine)
    brake_time, _ = stop_profile(ship, peak, ship.reverse)
    motion = run_for(ship, Motion(), 1, 0, accelerate_time, step)
    motion = run_for(ship, motion, -1, 0, brake_time, step)
    return peak, brake_point, accelerate_time + brake_time, motion.x - distance, motion.vx


def turn_and_brake(ship, distance, step):
    """Compare a coast-through half turn and main-drive brake with the direct approach."""
    turn_time = 180 / ship.turn_rate
    floor, k = ship.floor, ship.drag_coefficient

    def plan(peak):
        acceleration_time, acceleration_distance = accelerate_profile(ship, peak, ship.engine)
        angle = math.atan(peak * math.sqrt(k / floor)) - turn_time * math.sqrt(k * floor)
        speed_after_turn = math.sqrt(floor / k) * math.tan(max(0, angle))
        _, coast_distance = stop_profile(ship, peak, 0)
        _, remaining_coast_distance = stop_profile(ship, speed_after_turn, 0)
        brake_time, brake_distance = stop_profile(ship, speed_after_turn, ship.engine)
        return acceleration_time, brake_time, acceleration_distance + coast_distance - remaining_coast_distance + brake_distance

    lower, upper = 0, ship.equilibrium
    for _ in range(48):
        speed = (lower + upper) / 2
        if plan(speed)[2] < distance:
            lower = speed
        else:
            upper = speed
    accelerate_time, brake_time, _ = plan(lower)
    motion = run_for(ship, Motion(), 1, 0, accelerate_time, step)
    # Heading can change during coasting without affecting the drag vector.
    motion = run_for(ship, motion, 0, 0, turn_time, step)
    motion = run_for(ship, replace(motion, heading=math.pi), 1, 0, brake_time, step)
    stop_time = accelerate_time + turn_time + brake_time
    return stop_time, stop_time + turn_time, motion.x - distance, motion.vx


def reversal(ship, step):
    """Brake from half forward equilibrium, then commit a fresh reverse input."""
    start = ship.equilibrium / 2
    stop_time, stop_distance = stop_profile(ship, start, ship.reverse)
    coast_time, coast_distance = stop_profile(ship, start, 0)
    stopped = run_for(ship, Motion(vx=start), -1, 0, stop_time, step)
    # Materialize the terminal speed exactly before beginning the fresh input.
    reverse_target = math.sqrt((ship.reverse - ship.floor) / ship.drag_coefficient) / 2
    reverse_time, _ = accelerate_profile(ship, reverse_target, ship.reverse)
    reversed_motion = run_for(ship, Motion(x=stopped.x), -1, 0, reverse_time, step)
    return stop_time, stop_distance, stop_time + reverse_time, reversed_motion.vx, coast_time, coast_distance, stopped.vx


def cruise_ready(motion, target_speed, tolerance=math.radians(3)):
    """Require both nose and course alignment along the requested +x route."""
    course = math.atan2(motion.vy, motion.vx)
    return (motion.vx > 0 and math.hypot(motion.vx, motion.vy) >= target_speed
            and abs(motion.heading) <= tolerance and abs(course) <= tolerance)


def cruise_entry(ship, fraction, step):
    """Accelerate to the gate, then hold the attainable speed for a 10 s spool."""
    threshold = fraction * ship.equilibrium
    ready_time, ready_distance = accelerate_profile(ship, threshold, ship.engine)
    ready = run_for(ship, Motion(), 1, 0, ready_time, step)
    assert abs(ready.vx - threshold) < 0.005
    # Snap the tiny solver error to the planned phase boundary for the spool.
    entry = Motion(x=ready.x, vx=threshold)
    assert cruise_ready(entry, threshold)
    assert not cruise_ready(Motion(vx=threshold, heading=math.radians(4)), threshold)
    assert not cruise_ready(Motion(vx=threshold, vy=threshold / 10), threshold)
    assert not cruise_ready(Motion(vx=threshold - .01), threshold)
    hold = (ship.floor + ship.drag_coefficient * threshold**2) / ship.engine
    spooled = run_for(ship, entry, hold, 0, 10, step)
    assert abs(spooled.vx - threshold) < 0.005
    return ready_time, ready_distance, ready_time + 10, spooled.x, hold


def verify_independent_axes(ship, step):
    """Exercise combined thrust, leftover drift, and terminal coasting."""
    w = advance(ship, Motion(), 1, 0, step)
    wq = advance(ship, Motion(), 1, 1, step)
    # The radial drag change is tiny at this step. A shared thrust cap would
    # cut the forward impulse by about 29 percent.
    assert abs(wq.vx - w.vx) < w.vx * .005 and wq.vy > 0
    drifting = Motion(vx=ship.equilibrium / 2)
    coast = advance(ship, drifting, 0, 0, step)
    strafe = advance(ship, drifting, 0, 1, step)
    assert drifting.vx > strafe.vx and abs(coast.vx - strafe.vx) < 0.0001
    assert run_for(ship, drifting, 0, 0, stop_profile(ship, drifting.vx, 0)[0] + step, step).vx == 0
    upgraded = replace(ship, engine_override=ship.engine * 1.2, left_override=ship.engine * .25)
    assert upgraded.drag_coefficient == ship.drag_coefficient and upgraded.equilibrium > ship.equilibrium
    left = advance(upgraded, Motion(), 0, 1, step)
    right = advance(upgraded, Motion(), 0, -1, step)
    assert left.vy > abs(right.vy)


def evaluate(ship, step):
    verify_independent_axes(ship, step)
    approaches = [approach(ship, length, step) for length in [50, 250]]
    flips = [turn_and_brake(ship, length, step) for length in [50, 250]]
    for *_, error, final_velocity in approaches + flips:
        assert abs(error) < 0.02 and abs(final_velocity) < 0.005
    reverse = reversal(ship, step)
    assert reverse[0] < reverse[4] and reverse[1] < reverse[5]
    assert abs(reverse[3] + math.sqrt((ship.reverse - ship.floor) / ship.drag_coefficient) / 2) < 0.005
    assert abs(reverse[6]) < 0.005
    return approaches, flips, reverse, [cruise_entry(ship, fraction, step) for fraction in [.90, .95, .99]]


def main():
    for ship in [Ship("Slow freighter", 4, 60, 18), Ship("Agile ship", 12, 110, 70)]:
        approaches, flips, reverse, cruise = evaluate(ship, 0.01)
        fine_approaches, fine_flips, fine_reverse, fine_cruise = evaluate(ship, 0.005)
        for coarse, fine in zip(approaches + flips + [reverse] + cruise,
                                fine_approaches + fine_flips + [fine_reverse] + fine_cruise):
            assert max(abs(left - right) for left, right in zip(coarse, fine)) < 0.02
        print(f"\n{ship.name} | {ship.engine:g} m/s² forward | {ship.stock_equilibrium:g} m/s equilibrium")
        for length, (peak, brake_at, time, _, _) in zip([50, 250], approaches):
            print(f"  {length} m approach: {time:.2f} s, peak {peak:.2f} m/s, brake at {brake_at:.2f} m")
        for length, (reversed_time, restored_time, _, _) in zip([50, 250], flips):
            print(f"  {length} m turn-and-brake: {reversed_time:.2f} s with nose reversed, "
                  f"{restored_time:.2f} s with heading restored")
        stop, distance, total, speed, coast_time, coast_distance, _ = reverse
        print(f"  Reverse: brake to zero in {stop:.2f} s / {distance:.2f} m, "
              f"reach {speed:.2f} m/s at {total:.2f} s")
        print(f"  Coast from the same speed: {coast_time:.2f} s / {coast_distance:.2f} m")
        for ratio in [.10, .20, .30]:
            variant = replace(ship, reverse_fraction=ratio)
            brake_time, travel, _, _, _, _, stopped_speed = reversal(variant, 0.005)
            assert abs(stopped_speed) < .005
            print(f"  {ratio:.0%} reverse strength: stop in {brake_time:.2f} s / {travel:.2f} m")
        strafe = run_for(ship, Motion(), 0, 1, 3, 0.005)
        print(f"  3 s strafe from rest: {strafe.y:.2f} m at {strafe.vy:.2f} m/s")
        for fraction, (ready, distance, total, entry, hold) in zip([90, 95, 99], cruise):
            print(f"  Cruise {fraction}%: ready {ready:.2f} s / {distance:.2f} m, "
                  f"spooled {total:.2f} s / {entry:.2f} m at {hold:.1%} thrust")


if __name__ == "__main__":
    main()
