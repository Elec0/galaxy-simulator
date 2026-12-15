extends SceneTree

const MODEL_PATH := "res://flight_model.gd"

var failures := 0


func _initialize() -> void:
	if not ResourceLoader.exists(MODEL_PATH):
		_expect(false, "The playable scene needs the shared flight model")
		quit(1)
		return

	var flight: Script = load(MODEL_PATH)
	var fixtures: Array = flight.profiles()
	_expect(fixtures.size() == 2, "Both comparison ships should be available")
	for index in fixtures.size():
		var ship: Dictionary = fixtures[index]
		var model: Variant = flight.new()
		model.configure(ship, 0.20, 0.15, 0.02)
		_test_controls(model, ship)
		_test_stop_and_reverse(model, ship, [26.24, 16.04][index], [343.66, 385.02][index])
		_test_approach(model, [11.73, 6.78][index], [25.67, 14.86][index])
		_test_cruise(model, ship)
	if failures == 0:
		print("Flight model checks passed for both prototypes")
	quit(0 if failures == 0 else 1)


func _test_controls(model: Variant, ship: Dictionary) -> void:
	_reset(model)
	model.step(1, 0, 0, 0.01)
	var forward_only: float = model.velocity.x
	_reset(model)
	model.step(1, 1, 0, 0.01)
	# Radial drag differs slightly when the ship accelerates along both axes.
	_expect(absf(model.velocity.x - forward_only) < forward_only * 0.005, "Strafing preserves forward thrust")
	_expect(model.velocity.y > 0, "Positive lateral thrust acts clockwise from the nose")

	var initial_speed: float = ship.equilibrium / 2.0
	model.velocity = Vector2(initial_speed, 0)
	model.step(0, 1, 0, 0.1)
	_expect(model.velocity.x < initial_speed, "Strafing leaves drag on forward drift")
	_reset(model)
	model.step(0, 0, 1, 1.0)
	_expect(absf(rad_to_deg(model.heading) - ship.turn_rate) < 0.01, "Turning uses ship's authored rate")
	_expect(model.velocity == Vector2.ZERO, "Yaw alone cannot provide translational thrust")


func _test_stop_and_reverse(model: Variant, ship: Dictionary, stop_time: float, distance: float) -> void:
	_reset(model)
	var start_speed: float = ship.equilibrium / 2.0
	model.velocity = Vector2(start_speed, 0)
	model.step(0, 0, 0, stop_time + 0.01, true)
	_expect(model.velocity == Vector2.ZERO, "Full stop reaches zero without reversing")
	_expect(absf(model.position.x - distance) < 0.02, "Stopping distance matches the numerical prototype")
	model.step(-1, 0, 0, 0.1)
	_expect(model.velocity.x < 0, "A fresh reverse command can move the stopped ship backwards")
	_reset(model)
	model.velocity = Vector2(start_speed, 0)
	model.step(0, 0, 0, stop_time)
	_expect(model.velocity.x > 0, "Coasting takes longer than braking from the same speed")


func _test_approach(model: Variant, short_time: float, long_time: float) -> void:
	for pair in [[50.0, short_time], [250.0, long_time]]:
		_reset(model)
		var plan: Dictionary = model.plan_approach(pair[0])
		_expect(absf(plan.time - pair[1]) < 0.01, "Approach time matches the numerical prototype")
		var remaining: float = plan.accelerate_time
		while remaining > 0:
			var dt := minf(remaining, 0.01)
			model.step(1, 0, 0, dt)
			remaining -= dt
		model.step(0, 0, 0, plan.brake_time + 0.001, true)
		_expect(absf(model.position.x - pair[0]) < 0.02, "Approach reaches its marker")
		_expect(model.velocity.length() < 0.001, "Approach finishes at rest")


func _test_cruise(model: Variant, ship: Dictionary) -> void:
	_reset(model)
	var target: float = ship.equilibrium * 0.95
	model.velocity = Vector2(target - 0.1, 0)
	_expect(not model.cruise_ready(0.95), "Cruise requires entry speed")
	model.velocity = Vector2(target + 0.01, target * 0.10)
	_expect(not model.cruise_ready(0.95), "Cruise requires alignment with the velocity course")
	model.velocity = Vector2(target + 0.01, 0)
	model.heading = deg_to_rad(4.0)
	_expect(not model.cruise_ready(0.95), "Cruise requires nose alignment")
	model.heading = 0
	_expect(model.cruise_ready(0.95), "A fast, aligned ship may enter cruise")


func _reset(model: Variant) -> void:
	model.position = Vector2.ZERO
	model.velocity = Vector2.ZERO
	model.heading = 0


func _expect(condition: bool, description: String) -> void:
	if not condition:
		failures += 1
		push_error(description)
