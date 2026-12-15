extends SceneTree

var failures := PackedStringArray()

func _initialize() -> void:
	call_deferred("_run")

func _check(condition: bool, message: String) -> void:
	if not condition:
		failures.append(message)

func _select(picker: OptionButton, index: int) -> void:
	picker.select(index)
	picker.item_selected.emit(index)

func _key(code: Key, pressed: bool) -> void:
	var event := InputEventKey.new()
	event.physical_keycode = code
	event.keycode = code
	event.pressed = pressed
	root.push_input(event)

func _advance(range_scene: Node, seconds: float) -> void:
	for _step in range(ceili(seconds * 120)):
		range_scene._physics_process(1.0 / 120)

func _measure_ramp(range_scene: Node, trial: OptionButton, picker: OptionButton, index: int) -> Vector2:
	_select(trial, 3)
	_select(picker, index)
	var entry: float = range_scene.model.equilibrium_speed() * 0.90
	range_scene.model.velocity = Vector2(entry, 0.0)
	_key(KEY_C, true)
	_key(KEY_C, false)
	_check(absf(range_scene.model.velocity.length() - entry) < 0.01, "Either ramp must start at the entry speed")
	_advance(range_scene, 1.0)
	var after_one_second: float = range_scene.model.velocity.length()
	_advance(range_scene, 24.0)
	return Vector2(after_one_second, range_scene.model.velocity.length())

func _run() -> void:
	_check(ResourceLoader.exists("res://flight_range.tscn"), "The playable range scene must exist")
	if not failures.is_empty():
		_finish()
		return
	var range_scene: Node = load("res://flight_range.tscn").instantiate()
	root.add_child(range_scene)
	range_scene.set_physics_process(false)
	var ship := range_scene.find_child("Ship", true, false) as OptionButton
	var trial := range_scene.find_child("Trial", true, false) as OptionButton
	var reference := range_scene.find_child("Reference", true, false) as Button
	var ramp := range_scene.find_child("CruiseRamp", true, false) as OptionButton
	_check(ramp != null and ramp.item_count == 2, "The flight range must offer both cruise ramps")
	if ramp == null:
		_finish()
		return
	_check(ramp.selected == 1 and is_equal_approx(range_scene.cruise_ramp_duration, 4.0),
		"New flight ranges must default to the 4-second slow cruise ramp")
	for profile in range(2):
		_select(ship, profile)
		var fast := _measure_ramp(range_scene, trial, ramp, 0)
		var slow := _measure_ramp(range_scene, trial, ramp, 1)
		_check(fast.x > slow.x + 10.0, "On the same ship, the fast ramp must build speed sooner")
		_check(fast.y > 250.0 and absf(fast.y - slow.y) < 0.05,
			"Both ramps must approach the same drag-limited speed")
		_select(ramp, 0)
		_select(trial, 0)
		_key(KEY_W, true)
		_key(KEY_Q, true)
		_advance(range_scene, 2.0)
		_key(KEY_W, false)
		_key(KEY_Q, false)
		_check(range_scene.model.position.x > 3.0 and range_scene.model.position.y < -0.5,
			"Profile %s must support simultaneous forward thrust and left strafe" % profile)
		for approach in range(2):
			_select(trial, approach)
			reference.pressed.emit()
			_advance(range_scene, 28.0)
			var expected := 50.0 if approach == 0 else 250.0
			_check(absf(range_scene.model.position.x - expected) < 0.1,
				"Profile %s reference approach must arrive at %s m" % [profile, expected])
			_check(range_scene.model.velocity.length() < 0.01, "Reference approach must settle")
		_select(trial, 2)
		_key(KEY_S, true)
		_advance(range_scene, 32.0)
		_check(range_scene.model.velocity.length() < 0.01, "Holding brake must settle without reversing")
		_key(KEY_S, false)
		_key(KEY_S, true)
		_advance(range_scene, 3.0)
		_check(range_scene.model.forward_speed() < -1.0, "A fresh S press must reverse the ship")
		_key(KEY_S, false)
		_select(trial, 3)
		_check(is_equal_approx(range_scene.gate_setting.value, 90.0), "Cruise must default to the 90% gate")
		var equilibrium: float = range_scene.model.equilibrium_speed()
		range_scene.model.velocity = Vector2(equilibrium * 0.90, equilibrium * 0.15)
		_key(KEY_C, true)
		_key(KEY_C, false)
		_check(range_scene.cruise_state == range_scene.CruiseState.ARMED,
			"Going fast enough on a diagonal must not admit cruise")
		_key(KEY_C, true)
		_key(KEY_C, false)
		_check(range_scene.cruise_state == range_scene.CruiseState.OFF, "C must let the pilot cancel arming")
		var canceled_speed: float = range_scene.model.velocity.length()
		_key(KEY_W, true)
		_advance(range_scene, 1.0)
		_key(KEY_W, false)
		_check(range_scene.cruise_state == range_scene.CruiseState.OFF and range_scene.model.velocity.length() > canceled_speed,
			"After canceling, the ship must accept ordinary manual thrust without entering cruise")
		_select(trial, 3)
		_key(KEY_C, true)
		_key(KEY_C, false)
		_key(KEY_S, true)
		_key(KEY_Q, true)
		_advance(range_scene, 2.0)
		_check(range_scene.model.forward_speed() > 5.0 and absf(range_scene.model.velocity.y) < 0.01,
			"Arming must commit to forward acceleration even with brake and strafe held")
		_key(KEY_S, false)
		_key(KEY_Q, false)
		for _tick in range(ceil((22.7 if profile == 0 else 13.9) * 120)):
			if range_scene.cruise_state == range_scene.CruiseState.CRUISING:
				break
			range_scene._physics_process(1.0 / 120)
		_check(range_scene.cruise_state == range_scene.CruiseState.CRUISING,
			"Profile %s must engage cruise at the 90%% gate without holding W" % profile)
		var entry_speed: float = range_scene.model.velocity.length()
		_check(absf(entry_speed - equilibrium * 0.9) < 0.1, "Cruise entry must preserve speed at the gate")
		_advance(range_scene, 0.5)
		var speed_at_full_thrust: float = range_scene.model.velocity.length()
		_advance(range_scene, 1.0)
		var engine: float = range_scene.model.profiles()[profile].engine
		var drag_floor := engine * 0.02
		var drag_coefficient := (engine - drag_floor) / (equilibrium * equilibrium)
		var net_thrust := engine * 20.0 - drag_floor
		var cruise_equilibrium := sqrt(net_thrust / drag_coefficient)
		var fraction := speed_at_full_thrust / cruise_equilibrium
		var phase := 0.5 * log((1.0 + fraction) / (1.0 - fraction))
		var speed_after_one_second := cruise_equilibrium * tanh(phase + sqrt(net_thrust * drag_coefficient))
		_check(absf(range_scene.model.velocity.length() - speed_after_one_second) < 0.05,
			"Cruise acceleration must include ordinary speed-dependent drag")
		_advance(range_scene, 20.0)
		var cruise_speed: float = range_scene.model.velocity.length()
		_check(absf(cruise_speed - cruise_equilibrium) < 0.05,
			"Cruise must settle where drag balances 20x forward thrust")
		_key(KEY_D, true)
		_advance(range_scene, 0.5)
		_key(KEY_D, false)
		_check(range_scene.model.heading > 0.02 and range_scene.model.velocity.angle() > 0.02,
			"Steering in cruise must turn the nose and change the direction of travel")
		_check(absf(range_scene.model.velocity.length() - cruise_speed) < 0.02,
			"Steering in cruise must preserve its speed")
		_key(KEY_C, true)
		_key(KEY_C, false)
		_check(range_scene.cruise_state == range_scene.CruiseState.DROPOUT, "C must initiate cruise dropout")
		var course: float = range_scene.model.velocity.angle()
		_key(KEY_A, true)
		_advance(range_scene, 0.5)
		_key(KEY_A, false)
		_check(range_scene.cruise_state == range_scene.CruiseState.DROPOUT
			and range_scene.model.velocity.angle() < course - 0.02,
			"Steering must change the direction of travel during drag-only dropout")
		var coast = range_scene.model.get_script().new()
		coast.configure(range_scene.model.profiles()[profile], 0.20, 0.15, 0.02)
		coast.position = range_scene.model.position
		coast.velocity = range_scene.model.velocity
		coast.heading = range_scene.model.heading
		_advance(range_scene, 0.1)
		for _step in range(12):
			coast.step(0.0, 0.0, 0.0, 1.0 / 120.0)
		_check(range_scene.model.velocity.distance_to(coast.velocity) < 0.001,
			"Cruise dropout must use the same drag as an ordinary coast")
		_advance(range_scene, 14.0)
		for _step in range(14 * 120):
			coast.step(0.0, 0.0, 0.0, 1.0 / 120.0)
		_check(range_scene.cruise_state == range_scene.CruiseState.OFF,
			"Normal drag must return both ships to maneuver speed")
		_check(range_scene.model.velocity.distance_to(coast.velocity) < 0.001
			and range_scene.model.position.distance_to(coast.position) < 0.01,
			"With no input, the ship must coast continuously through the handoff")
		_select(trial, 2)
		range_scene.reverse_setting.value = 10
		_key(KEY_S, true)
		_advance(range_scene, 5.0)
		_key(KEY_S, false)
		var weak_brake_speed: float = range_scene.model.forward_speed()
		range_scene.reverse_setting.value = 30
		_key(KEY_S, true)
		_advance(range_scene, 5.0)
		_key(KEY_S, false)
		_check(range_scene.model.forward_speed() < weak_brake_speed - 1.0,
			"Changing reverse thrust must reset the same trial and change its stopping response")
		range_scene.reverse_setting.value = 20
	range_scene.queue_free()
	_finish()

func _finish() -> void:
	if failures.is_empty():
		print("PASS: Both ships approach, reverse, compare cruise ramps, steer, and coast through dropout.")
	else:
		for failure in failures:
			push_error(failure)
	quit(0 if failures.is_empty() else 1)
