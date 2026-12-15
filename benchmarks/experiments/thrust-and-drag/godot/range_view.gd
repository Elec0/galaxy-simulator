extends Control
## Keeps the test ship and nearby target visible without changing flight state.

const BACKGROUND := Color("#0b131d")
const GRID := Color("#1b2c3c")
const RUNWAY := Color("#38556a")
const LABEL := Color("#a8c2d6")
const SHIP := Color("#70e4dc")
const VELOCITY := Color("#ffd18c")
const TARGET := Color("#b9a8f8")
const TRAIL := Color("#438180")

var ship_position := Vector2.ZERO
var ship_velocity := Vector2.ZERO
var ship_heading := 0.0
var target_position := Vector2.ZERO
var show_target := false
var trail := PackedVector2Array()
var cruise_active := false
var ship_index := 0


func _ready() -> void:
	mouse_filter = Control.MOUSE_FILTER_IGNORE
	clip_contents = true
	resized.connect(queue_redraw)


func _draw() -> void:
	if size.x < 20 or size.y < 20:
		return

	var center := ship_position.lerp(target_position, 0.3) if show_target else ship_position
	var scale := _view_scale()
	var offset := size * 0.5 - center * scale
	var spacing := _grid_spacing(scale)
	draw_rect(Rect2(Vector2.ZERO, size), BACKGROUND)
	_draw_grid(center, scale, offset, spacing)
	_draw_trail(scale, offset)

	if show_target:
		_draw_target(target_position * scale + offset)

	var ship_screen := ship_position * scale + offset
	_draw_velocity(ship_screen, scale)
	_draw_ship(ship_screen)
	_draw_scale(spacing, scale)


## Fits approach targets and expands the tracked area as the ship accelerates.
func _view_scale() -> float:
	var width_meters := maxf(92, ship_velocity.length() * (7.0 if cruise_active else 3.5))
	var scale := size.x / width_meters
	if show_target:
		var delta := (target_position - ship_position).abs()
		var usable := (size * 0.5 - Vector2(35, 33)).max(Vector2(12, 12))
		# The target is 70 percent of the measured separation from the camera center.
		scale = minf(scale, usable.x / maxf(delta.x * 0.7, 1.0))
		scale = minf(scale, usable.y / maxf(delta.y * 0.7, 1.0))
	return minf(scale, 6.0)


## Uses round world distances so scale labels stay readable as the camera zooms.
func _grid_spacing(scale: float) -> float:
	var estimate := 34.0 / scale
	var decade := pow(10.0, floorf(log(estimate) / log(10.0)))
	for factor in [1.0, 2.0, 5.0]:
		if factor * decade >= estimate:
			return factor * decade
	return 10.0 * decade


## Clips the grid in world space before drawing so distant cruise positions cost the same.
func _draw_grid(center: Vector2, scale: float, offset: Vector2, spacing: float) -> void:
	var half := size * 0.5 / scale
	var low := center - half
	var high := center + half
	for column in range(ceili(low.x / spacing), floori(high.x / spacing) + 1):
		var x := column * spacing * scale + offset.x
		draw_line(Vector2(x, 0), Vector2(x, size.y), GRID)
	for row in range(ceili(low.y / spacing), floori(high.y / spacing) + 1):
		var y := row * spacing * scale + offset.y
		draw_line(Vector2(0, y), Vector2(size.x, y), GRID)

	if offset.y >= 0 and offset.y <= size.y:
		draw_dashed_line(Vector2(0, offset.y), Vector2(size.x, offset.y), RUNWAY, 1.0, 8.0)
	if offset.x >= 7 and offset.x <= size.x - 7 and offset.y >= 7 and offset.y <= size.y - 7:
		var origin := Vector2(offset.x, offset.y)
		draw_circle(origin, 4, RUNWAY, false)


## Projects recorded positions without discarding the difference between heading and course.
func _draw_trail(scale: float, offset: Vector2) -> void:
	if trail.size() < 2:
		return
	var points := PackedVector2Array()
	points.resize(trail.size())
	for index in trail.size():
		points[index] = trail[index] * scale + offset
	draw_polyline(points, TRAIL, 1.6, true)


func _draw_target(point: Vector2) -> void:
	draw_arc(point, 16, 0, TAU, 36, TARGET, 1.4, true)
	draw_line(point - Vector2(22, 0), point - Vector2(8, 0), TARGET, 1.0, true)
	draw_line(point + Vector2(8, 0), point + Vector2(22, 0), TARGET, 1.0, true)
	draw_line(point - Vector2(0, 22), point - Vector2(0, 8), TARGET, 1.0, true)
	draw_line(point + Vector2(0, 8), point + Vector2(0, 22), TARGET, 1.0, true)
	var label := "Stop target  %.1f m" % ship_position.distance_to(target_position)
	var font := get_theme_default_font()
	var width := font.get_string_size(label, HORIZONTAL_ALIGNMENT_LEFT, -1, 13).x
	var left := clampf(point.x - width * 0.5, 9, maxf(9, size.x - width - 9))
	draw_string(font, Vector2(left, maxf(17, point.y - 25)), label, HORIZONTAL_ALIGNMENT_LEFT, -1, 13, TARGET)


## Keeps very small drift visible and limits long cruise arrows to the local viewport.
func _draw_velocity(origin: Vector2, scale: float) -> void:
	var speed := ship_velocity.length()
	if speed < 0.05:
		return
	var direction := ship_velocity / speed
	var start := origin + direction * 21
	var end := start + direction * clampf(speed * scale, 9.0, minf(size.x, size.y) * 0.24)
	var normal := direction.orthogonal()
	draw_line(start, end, VELOCITY, 2.0, true)
	draw_colored_polygon(PackedVector2Array([end, end - direction * 8 + normal * 4, end - direction * 8 - normal * 4]), VELOCITY)


## Draws hull silhouettes along heading rather than the independently displayed course.
func _draw_ship(origin: Vector2) -> void:
	var hull := PackedVector2Array([Vector2(20, 0), Vector2(1, -8), Vector2(-15, -8), Vector2(-15, 8), Vector2(1, 8)])
	if ship_index == 1:
		hull = PackedVector2Array([Vector2(21, 0), Vector2(-12, -10), Vector2(-6, 0), Vector2(-12, 10)])
	var placed := PackedVector2Array()
	for point in hull:
		placed.append(origin + point.rotated(ship_heading))
	draw_colored_polygon(placed, SHIP)
	var nose := Vector2.from_angle(ship_heading)
	draw_line(origin + nose * 20, origin + nose * 34, SHIP, 1.2, true)


func _draw_scale(meters: float, scale: float) -> void:
	var font := get_theme_default_font()
	var origin := Vector2(14, size.y - 15)
	var end := origin + Vector2(meters * scale, 0)
	draw_line(origin, end, LABEL)
	for tick in [origin, end]:
		draw_line(tick - Vector2(0, 3), tick + Vector2(0, 3), LABEL)
	var label := String.num(meters, 1) + " m" if meters < 1000 else String.num(meters / 1000, 2) + " km"
	draw_string(font, origin - Vector2(0, 7), label, HORIZONTAL_ALIGNMENT_LEFT, -1, 12, LABEL)

	var velocity_width := font.get_string_size("Velocity", HORIZONTAL_ALIGNMENT_LEFT, -1, 12).x
	var heading_width := font.get_string_size("Heading", HORIZONTAL_ALIGNMENT_LEFT, -1, 12).x
	var velocity_left := size.x - velocity_width - 14
	var heading_left := velocity_left - heading_width - 16
	if heading_left > end.x + 15:
		draw_string(font, Vector2(heading_left, origin.y), "Heading", HORIZONTAL_ALIGNMENT_LEFT, -1, 12, SHIP)
		draw_string(font, Vector2(velocity_left, origin.y), "Velocity", HORIZONTAL_ALIGNMENT_LEFT, -1, 12, VELOCITY)
