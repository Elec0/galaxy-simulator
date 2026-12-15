extends Control

const FlightModel = preload("res://flight_model.gd")
const RangeView = preload("res://range_view.gd")
const MANUAL_SETTLE_SPEED := 0.75
const CRUISE_THRUST_MULTIPLIER := 20.0
const FAST_RAMP_SECONDS := 0.5
const SLOW_RAMP_SECONDS := 4.0

enum CruiseState { OFF, ARMED, CRUISING, DROPOUT }

var model = FlightModel.new()
var cruise_state := CruiseState.OFF
var ship_picker: OptionButton
var trial_picker: OptionButton
var reverse_setting: SpinBox
var lateral_setting: SpinBox
var floor_setting: SpinBox
var gate_setting: SpinBox
var cruise_ramp_row: VBoxContainer
var cruise_ramp_picker: OptionButton
var cruise_ramp_duration := SLOW_RAMP_SECONDS
var cruise_ramp_elapsed := 0.0
var reference_button: Button
var view
var telemetry: Label
var status: Label
var cruise_button: Button
var held := {}
var brake_latched := false
var started := false
var elapsed := 0.0
var reference_elapsed := 0.0
var reference_plan := {}
var target_distance := 50.0
var trail := PackedVector2Array()
var trail_elapsed := 0.0
var result := ""

func _ready() -> void:
	_build_interface()
	_reset()

## Build native controls so keyboard switching and focus use Godot's built-in behavior.
func _build_interface() -> void:
	var margin := MarginContainer.new()
	add_child(margin)
	margin.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
	for side in ["left", "top", "right", "bottom"]:
		margin.add_theme_constant_override("margin_" + side, 16)
	var column := VBoxContainer.new()
	column.add_theme_constant_override("separation", 10)
	margin.add_child(column)
	var heading_label := _label(column, "Flight Range", 26)
	heading_label.modulate = Color("d6f5fb")
	telemetry = _label(column, "", 17)
	var layout := HBoxContainer.new()
	layout.add_theme_constant_override("separation", 16)
	layout.size_flags_vertical = Control.SIZE_EXPAND_FILL
	column.add_child(layout)
	var setup := VBoxContainer.new()
	setup.custom_minimum_size.x = 238
	setup.add_theme_constant_override("separation", 6)
	layout.add_child(setup)
	_label(setup, "Ship", 14)
	ship_picker = OptionButton.new()
	ship_picker.name = "Ship"
	for profile in FlightModel.profiles():
		ship_picker.add_item(profile.name)
	setup.add_child(ship_picker)
	_label(setup, "Trial", 14)
	trial_picker = OptionButton.new()
	trial_picker.name = "Trial"
	for trial in ["50 m approach", "250 m approach", "Reversal", "Cruise entry"]:
		trial_picker.add_item(trial)
	setup.add_child(trial_picker)
	_button(setup, "Reset trial  ·  R", _reset)
	reference_button = _button(setup, "Fly reference approach", _start_reference)
	reference_button.name = "Reference"
	cruise_button = _button(setup, "Arm cruise  ·  C", _toggle_cruise)
	setup.add_child(HSeparator.new())
	_label(setup, "Trial tuning", 16)
	reverse_setting = _setting(setup, "Reverse thrust", 10, 40, 20)
	lateral_setting = _setting(setup, "Strafe thrust", 10, 40, 15)
	floor_setting = _setting(setup, "Low-speed drag", 1, 5, 2)
	gate_setting = _setting(setup, "Cruise threshold", 90, 99, 90)
	cruise_ramp_row = VBoxContainer.new()
	setup.add_child(cruise_ramp_row)
	_label(cruise_ramp_row, "Cruise thrust ramp", 13)
	cruise_ramp_picker = OptionButton.new()
	cruise_ramp_picker.name = "CruiseRamp"
	cruise_ramp_picker.add_item("Fast · %.1f s" % FAST_RAMP_SECONDS)
	cruise_ramp_picker.add_item("Slow · %.1f s" % SLOW_RAMP_SECONDS)
	cruise_ramp_picker.select(1)
	cruise_ramp_picker.tooltip_text = "Applies on the next cruise entry"
	cruise_ramp_row.add_child(cruise_ramp_picker)
	setup.add_child(HSeparator.new())
	_label(setup, "W   Forward thrust\nA / D   Turn\nQ / E   Strafe\nS   Brake, release and press to reverse", 13)
	view = RangeView.new()
	view.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	view.size_flags_vertical = Control.SIZE_EXPAND_FILL
	layout.add_child(view)
	status = _label(column, "", 14)
	status.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	ship_picker.item_selected.connect(func(_index: int): _reset())
	trial_picker.item_selected.connect(func(_index: int): _reset())
	for setting in [reverse_setting, lateral_setting, floor_setting, gate_setting]:
		setting.value_changed.connect(func(_value: float): _reset())

func _label(parent: Control, title: String, font_size: int) -> Label:
	var label := Label.new()
	label.text = title
	label.add_theme_font_size_override("font_size", font_size)
	parent.add_child(label)
	return label

func _button(parent: Control, title: String, callback: Callable) -> Button:
	var button := Button.new()
	button.text = title
	button.pressed.connect(callback)
	parent.add_child(button)
	return button

func _setting(parent: Control, title: String, low: int, high: int, initial: int) -> SpinBox:
	var row := HBoxContainer.new()
	parent.add_child(row)
	var label := _label(row, title, 13)
	label.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	var control := SpinBox.new()
	control.min_value = low
	control.max_value = high
	control.value = initial
	control.suffix = "%"
	control.custom_minimum_size.x = 80
	row.add_child(control)
	return control

## Wait for input after every reset so an initial drifting state remains repeatable.
func _reset() -> void:
	var profile: Dictionary = FlightModel.profiles()[ship_picker.selected]
	model.configure(profile, reverse_setting.value / 100.0, lateral_setting.value / 100.0, floor_setting.value / 100.0)
	model.position = Vector2.ZERO
	model.velocity = Vector2(float(profile.equilibrium) / 2.0, 0.0) if trial_picker.selected == 2 else Vector2.ZERO
	model.heading = 0.0
	target_distance = 250.0 if trial_picker.selected == 1 else 50.0
	started = false
	elapsed = 0.0
	reference_elapsed = 0.0
	trail_elapsed = 0.0
	cruise_state = CruiseState.OFF
	reference_plan.clear()
	held.clear()
	brake_latched = false
	trail = PackedVector2Array([Vector2.ZERO])
	result = ""
	_refresh()

## Latch brake versus reverse on the S press, never on a crossing through zero.
func _input(event: InputEvent) -> void:
	if event is InputEventMouseButton and event.pressed and view != null and view.get_global_rect().has_point(event.position):
		var focused := get_viewport().gui_get_focus_owner()
		if focused != null:
			focused.release_focus()
	if not event is InputEventKey or event.echo:
		return
	var key: Key = event.physical_keycode if event.physical_keycode != KEY_NONE else event.keycode
	if key in [KEY_W, KEY_A, KEY_S, KEY_D, KEY_Q, KEY_E]:
		if event.pressed and get_viewport().gui_get_focus_owner() is LineEdit:
			return
		if key == KEY_S and event.pressed and not held.has(key):
			brake_latched = model.forward_speed() > 0.0
		if event.pressed:
			held[key] = true
			started = true
			if not reference_plan.is_empty():
				reference_plan.clear()
				result = "Manual takeover"
		else:
			held.erase(key)
			if key == KEY_S:
				brake_latched = false
		get_viewport().set_input_as_handled()
	elif event.pressed and key in [KEY_R, KEY_C] and not get_viewport().gui_get_focus_owner() is LineEdit:
		if key == KEY_R:
			_reset()
		else:
			_toggle_cruise()
		get_viewport().set_input_as_handled()

## Focus changes can swallow key releases. Neutralize momentary inputs in that case.
func _notification(what: int) -> void:
	if what == NOTIFICATION_APPLICATION_FOCUS_OUT:
		held.clear()
		brake_latched = false

func _start_reference() -> void:
	_reset()
	reference_plan = model.plan_approach(target_distance)
	started = true

## A second cruise action cancels arming or starts a coast down to maneuver speed.
func _toggle_cruise() -> void:
	if trial_picker.selected != 3:
		return
	match cruise_state:
		CruiseState.OFF:
			cruise_state = CruiseState.ARMED
			started = true
			result = ""
			_try_engage_cruise()
		CruiseState.ARMED:
			cruise_state = CruiseState.OFF
		CruiseState.CRUISING:
			cruise_state = CruiseState.DROPOUT
	_refresh()

func _physics_process(delta: float) -> void:
	if not started:
		return
	elapsed += delta
	if reference_plan.is_empty():
		_advance_manual(delta)
	else:
		_advance_reference(delta)
	if trial_picker.selected < 2 and result.is_empty() and reference_plan.is_empty():
		if model.position.distance_to(Vector2(target_distance, 0.0)) <= 3.0 and model.velocity.length() <= MANUAL_SETTLE_SPEED:
			result = "Settled at the marker in %.2f s" % elapsed
	trail_elapsed += delta
	if trail_elapsed >= 0.1:
		trail_elapsed = 0.0
		trail.append(model.position)
		if trail.size() > 600:
			trail.remove_at(0)
	_refresh()

## Split the frame at each planned phase boundary so both holds use the same model step as keyboard flight.
func _advance_reference(delta: float) -> void:
	var acceleration_end: float = reference_plan.accelerate_time
	var plan_end: float = acceleration_end + float(reference_plan.brake_time)
	var until: float = minf(reference_elapsed + delta, plan_end)
	var thrust_time: float = maxf(0.0, minf(until, acceleration_end) - reference_elapsed)
	var brake_time: float = until - reference_elapsed - thrust_time
	if thrust_time > 0.0:
		model.step(1.0, 0.0, 0.0, thrust_time)
	if brake_time > 0.0:
		model.step(-1.0, 0.0, 0.0, brake_time)
	reference_elapsed = until
	if until >= plan_end:
		model.velocity = Vector2.ZERO
		result = "Reference finished in %.2f s · error %.2f m" % [plan_end, model.position.x - target_distance]
		reference_plan.clear()
		started = false

func _axis(positive: Key, negative: Key) -> float:
	return float(held.has(positive)) - float(held.has(negative))

## Fly on ordinary thrust and drag until the armed ship meets the entry gate.
func _advance_manual(delta: float) -> void:
	var turning := _axis(KEY_D, KEY_A)
	var lateral := _axis(KEY_E, KEY_Q)
	var longitudinal := _axis(KEY_W, KEY_S)
	var braking := held.has(KEY_S) and brake_latched
	if cruise_state in [CruiseState.CRUISING, CruiseState.DROPOUT]:
		_steer_cruise_course(turning, delta)
		return
	if cruise_state == CruiseState.ARMED:
		model.step(1.0, 0.0, turning, delta)
	else:
		model.step(longitudinal, lateral, turning, delta, braking)
	_try_engage_cruise()

## Enter cruise immediately, preserving the course and speed at the gate.
func _try_engage_cruise() -> void:
	if cruise_state != CruiseState.ARMED or not model.cruise_ready(gate_setting.value / 100.0):
		return
	cruise_state = CruiseState.CRUISING
	# Capture the choice at entry so changing the picker cannot interrupt thrust mid-ramp.
	cruise_ramp_duration = FAST_RAMP_SECONDS if cruise_ramp_picker.selected == 0 else SLOW_RAMP_SECONDS
	cruise_ramp_elapsed = 0.0
	result = "Cruise engaged at %.2f s · %.0f m downrange" % [elapsed, model.position.x]

func _cruise_speed() -> float:
	return model.equilibrium_speed(CRUISE_THRUST_MULTIPLIER)

## Scale angular authority by speed so course steering stays gentle in cruise
## and grows stronger during dropout. Acceleration and drag act along the course.
func _steer_cruise_course(turning: float, delta: float) -> void:
	var profile: Dictionary = FlightModel.profiles()[ship_picker.selected]
	var threshold: float = model.equilibrium_speed() * gate_setting.value / 100.0
	var scale: float = threshold / maxf(threshold, model.velocity.length())
	var turn := turning * deg_to_rad(float(profile.turn_rate)) * scale * delta
	model.heading = wrapf(model.heading + turn, -PI, PI)
	model.velocity = model.velocity.rotated(turn / 2.0)
	if cruise_state == CruiseState.CRUISING:
		# Ease from the thrust already applied while arming. Both profiles settle
		# at the same power, and the existing drag step determines their speed.
		var ramp := smoothstep(0.0, cruise_ramp_duration, cruise_ramp_elapsed + delta / 2.0)
		model.step_cruise(lerpf(1.0, CRUISE_THRUST_MULTIPLIER, ramp), delta)
		cruise_ramp_elapsed = minf(cruise_ramp_duration, cruise_ramp_elapsed + delta)
	else:
		model.step(0.0, 0.0, 0.0, delta)
		if model.velocity.length() <= threshold:
			cruise_state = CruiseState.OFF
			result = "Maneuver speed reached · ordinary flight controls restored"
	model.velocity = model.velocity.rotated(turn / 2.0)

func _refresh() -> void:
	if view == null:
		return
	var profile: Dictionary = FlightModel.profiles()[ship_picker.selected]
	telemetry.text = "%.1f m/s speed    %+.1f m/s forward    %.1f° heading    %.1f s" % [
		model.velocity.length(), model.forward_speed(), rad_to_deg(model.heading), elapsed]
	view.ship_position = model.position
	view.ship_velocity = model.velocity
	view.ship_heading = model.heading
	view.target_position = Vector2(target_distance, 0.0)
	view.show_target = trial_picker.selected < 2
	view.trail = trail
	view.cruise_active = cruise_state in [CruiseState.CRUISING, CruiseState.DROPOUT]
	view.ship_index = ship_picker.selected
	view.queue_redraw()
	reference_button.visible = trial_picker.selected < 2
	cruise_button.visible = trial_picker.selected == 3
	cruise_ramp_row.visible = trial_picker.selected == 3
	match cruise_state:
		CruiseState.OFF: cruise_button.text = "Arm cruise  ·  C"
		CruiseState.ARMED: cruise_button.text = "Cancel full thrust  ·  C"
		CruiseState.CRUISING: cruise_button.text = "Drop out  ·  C"
		CruiseState.DROPOUT: cruise_button.text = "Dropping out"
	var detail := ""
	if not reference_plan.is_empty():
		detail = "Reference approach · planned brake at %.1f m" % float(reference_plan.brake_point)
	elif cruise_state == CruiseState.ARMED:
		detail = "Cruise armed · full forward thrust · A/D align to the runway at %.1f m/s · C cancels" % (float(profile.equilibrium) * gate_setting.value / 100.0)
	elif cruise_state == CruiseState.CRUISING:
		if cruise_ramp_elapsed < cruise_ramp_duration:
			detail = "Cruise thrust building · %.1f / %.1f s · A/D steer · C drops out" % [cruise_ramp_elapsed, cruise_ramp_duration]
		elif model.velocity.length() < _cruise_speed() * 0.99:
			detail = "Cruise accelerating toward %.0f m/s · A/D steer · C drops out" % _cruise_speed()
		else:
			detail = "%s · A/D steer · C drops out" % result
	elif cruise_state == CruiseState.DROPOUT:
		detail = "Cruise dropout · coasting under drag · A/D steer"
	elif not result.is_empty():
		detail = result
	elif trial_picker.selected < 2:
		detail = "Stop at the marker · %.1f m away" % model.position.distance_to(Vector2(target_distance, 0.0))
	elif trial_picker.selected == 2:
		detail = "Hold S to stop, then release and press S again to reverse"
	else:
		detail = "C arms cruise and applies full forward thrust · A/D steer onto the runway"
	status.text = detail
