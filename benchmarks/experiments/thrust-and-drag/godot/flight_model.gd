extends RefCounted
## Shared motion step for the playable TASK-139 experiment.

var position := Vector2.ZERO
var velocity := Vector2.ZERO
var heading := 0.0

var _forward := 4.0
var _reverse := 0.8
var _left := 0.6
var _right := 0.6
var _turn_rate := deg_to_rad(18.0)
var _drag_floor := 0.08
var _drag_coefficient := 3.92 / (60.0 * 60.0)


## Returns the same synthetic ships used in the numerical experiment.
static func profiles() -> Array[Dictionary]:
	return [
		{"name": "Slow freighter", "engine": 4.0, "equilibrium": 60.0, "turn_rate": 18.0},
		{"name": "Agile ship", "engine": 12.0, "equilibrium": 110.0, "turn_rate": 70.0},
	]


## Sets the tuning for the selected design without replacing its current motion state.
func configure(profile: Dictionary, reverse_fraction: float, strafe_fraction: float, drag_floor_fraction: float) -> void:
	_forward = float(profile.engine)
	_reverse = float(profile.get("reverse", _forward * reverse_fraction))
	_left = float(profile.get("left", _forward * strafe_fraction))
	_right = float(profile.get("right", _forward * strafe_fraction))
	_turn_rate = deg_to_rad(float(profile.turn_rate))
	var stock_engine := float(profile.get("stock_engine", _forward))
	var stock_equilibrium := float(profile.equilibrium)
	_drag_floor = stock_engine * drag_floor_fraction
	# An optional engine upgrade changes sustained speed without recalibrating drag.
	_drag_coefficient = (stock_engine - _drag_floor) / (stock_equilibrium * stock_equilibrium)


## Applies normalized ship-relative input and radial drag over a single simulation step.
## A stop spends available thrust against motion and settles at zero without overshooting.
func step(longitudinal: float, lateral: float, turning: float, dt: float, stop: bool = false) -> void:
	var turn := turning * _turn_rate * dt
	var nose := Vector2.from_angle(heading + turn * 0.5)
	var side := nose.rotated(PI / 2.0)
	if stop:
		_brake(nose, side, dt)
	else:
		var thrust := nose * longitudinal * (_forward if longitudinal >= 0 else _reverse)
		thrust += side * lateral * (_right if lateral >= 0 else _left)
		_step_thrust_and_drag(thrust, dt)
	heading = wrapf(heading + turn, -PI, PI)


## The cruise drive pushes along the current course against the ordinary drag curve.
func step_cruise(thrust_multiplier: float, dt: float) -> void:
	_step_thrust_and_drag(velocity.normalized() * (_forward * thrust_multiplier), dt)


## Splits thrust around exact radial drag so the drag step settles without reversing.
func _step_thrust_and_drag(thrust: Vector2, dt: float) -> void:
	var before := velocity
	velocity += thrust * (dt * 0.5)
	var speed := velocity.length()
	if speed > 0:
		velocity *= _slowed_speed(speed, _drag_floor, dt) / speed
	velocity += thrust * (dt * 0.5)
	position += (before + velocity) * (dt * 0.5)


## Returns longitudinal velocity, with negative values indicating reverse flight.
func forward_speed() -> float:
	return Vector2.from_angle(heading).dot(velocity)


## Returns the speed at which ordinary or boosted forward thrust balances drag.
func equilibrium_speed(thrust_multiplier: float = 1.0) -> float:
	return sqrt((_forward * thrust_multiplier - _drag_floor) / _drag_coefficient)


## Requires both the nose and flight path to align with the +x cruise lane.
func cruise_ready(fraction: float, tolerance: float = PI / 60.0) -> bool:
	return velocity.x > 0 and velocity.length() + 0.0001 >= equilibrium_speed() * fraction \
		and absf(heading) <= tolerance and absf(velocity.angle()) <= tolerance


## Plans a straight approach from rest using full forward thrust followed by a
## fixed-heading reverse brake. Callers evaluate the same phases through step().
func plan_approach(distance: float) -> Dictionary:
	var forward_net := _forward - _drag_floor
	var brake_base := _reverse + _drag_floor
	var k := _drag_coefficient
	var decay := exp(-2.0 * k * distance)
	var normalized_peak := sqrt((1.0 - decay) / (1.0 + forward_net / brake_base * decay))
	var peak := equilibrium_speed() * normalized_peak
	var accelerate_time := log((1.0 + normalized_peak) / (1.0 - normalized_peak)) / (2.0 * sqrt(k * forward_net))
	var brake_time := atan(peak * sqrt(k / brake_base)) / sqrt(k * brake_base)
	return {
		"accelerate_time": accelerate_time,
		"brake_time": brake_time,
		"peak": peak,
		"brake_point": -log(1.0 - normalized_peak * normalized_peak) / (2.0 * k),
		"time": accelerate_time + brake_time,
	}


## Stops along the current course. Both independent axes can contribute, but
## the axis that saturates first limits the common radial braking rate.
func _brake(nose: Vector2, side: Vector2, dt: float) -> void:
	var initial := velocity.length()
	if initial == 0:
		return
	var direction := velocity / initial
	var nose_component := -direction.dot(nose)
	var side_component := -direction.dot(side)
	var nose_capacity := _forward if nose_component > 0 else _reverse
	var side_capacity := _right if side_component > 0 else _left
	var nose_limit := nose_capacity / absf(nose_component) if absf(nose_component) > 0.000001 else INF
	var side_limit := side_capacity / absf(side_component) if absf(side_component) > 0.000001 else INF
	var base := _drag_floor + minf(nose_limit, side_limit)
	var final := _slowed_speed(initial, base, dt)
	var distance := log((base + _drag_coefficient * initial * initial) \
		/ (base + _drag_coefficient * final * final)) / (2.0 * _drag_coefficient)
	position += direction * distance
	velocity = direction * final


## Integrates radial slowdown with a constant braking term plus quadratic drag.
func _slowed_speed(initial: float, base: float, dt: float) -> float:
	if base == 0:
		return initial / (1 + _drag_coefficient * initial * dt)
	var ratio := sqrt(_drag_coefficient / base)
	var angle := atan(initial * ratio) - dt * sqrt(_drag_coefficient * base)
	return tan(maxf(0, angle)) / ratio
