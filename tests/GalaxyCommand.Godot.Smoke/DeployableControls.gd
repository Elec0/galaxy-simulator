# Run against a copied project with an isolated user directory. Pass -- --built-in to use Minimal New Game.
# Pass -- --built-in --controller-pointing to exercise the controller reticle path.
# For -- --built-in --wide-pointing, set the starter ship's x and y in the copied
# BuiltInContent/galaxy-command.core/minimal.json beside the game DLL to (2^50, -2^50).
extends SceneTree

const HEADER = "Interface/Header/Content/ViewControls/"
const STATUS = "Interface/StatusPanel/Scroll/Margin/Content/"
const HOME = "Home/Center/Content/"
const COORDINATE_LIMIT = 1 << 50

var main: Node
var tree: Tree
var items: OptionButton
var placement: OptionButton
var begin: Button
var x_field: LineEdit
var y_field: LineEdit
var confirm: Button
var cancel: Button
var pickup: Button
var status: Label
var inspector: Label

func _initialize():
    call_deferred("run")

func check(condition: bool, description: String) -> bool:
    if not condition:
        push_error(description)
        quit(1)
    return condition

func settle():
    for _frame in range(3):
        await process_frame

func settle_route_planning():
    await settle()
    var planning := main.find_child("OrderPlanningStatus", true, false) as Control
    var deadline := Time.get_ticks_msec() + 15000
    while planning.is_visible_in_tree() and Time.get_ticks_msec() < deadline:
        await process_frame
    check(not planning.is_visible_in_tree(), "The route must finish planning")

func press_key(code: Key, character := 0):
    var event := InputEventKey.new()
    event.keycode = code
    event.unicode = character
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)
    await settle()

func press_joy(button: JoyButton):
    var event := InputEventJoypadButton.new()
    event.button_index = button
    event.pressed = true
    root.push_input(event)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event)
    await settle_route_planning()

func hold_axis(axis: JoyAxis, value: float):
    var event := InputEventJoypadMotion.new()
    event.axis = axis
    event.axis_value = value
    root.push_input(event)
    await create_timer(0.2).timeout
    event = event.duplicate()
    event.axis_value = 0.0
    root.push_input(event)
    await settle()

func click_map(position: Vector2, button: MouseButton):
    var event := InputEventMouseButton.new()
    event.position = position
    event.global_position = position
    event.button_index = button
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)
    await settle_route_planning()

func activate(control: Button):
    control.grab_focus()
    await settle()
    await press_key(KEY_ENTER)

func type_coordinate(field: LineEdit, value: String):
    field.grab_focus()
    field.clear()
    await settle()
    for character in value:
        var code: Key = character.to_upper().unicode_at(0)
        await press_key(code, character.unicode_at(0))

func find_record(item: TreeItem, prefix: String, suffix := "") -> TreeItem:
    if item == null: return null
    var label := item.get_text(0)
    if item.is_selectable(0) and label.begins_with(prefix) and label.ends_with(suffix): return item
    for child in item.get_children():
        var record := find_record(child, prefix, suffix)
        if record != null: return record
    return null

func inspect_record(record: TreeItem):
    tree.deselect_all()
    record.select(0)
    tree.emit_signal("item_selected")
    await settle()

func options(control: OptionButton, prefix: String) -> Array[String]:
    var result: Array[String] = []
    for index in range(control.item_count):
        var item := control.get_item_text(index)
        if item.begins_with(prefix): result.append(item)
    return result

func select_option(control: OptionButton, prefix: String) -> bool:
    for index in range(control.item_count):
        if control.get_item_text(index).begins_with(prefix):
            control.select(index)
            control.emit_signal("item_selected", index)
            return true
    return check(false, "Missing option %s" % prefix)

func activity_has_order_failure(order_name: String, reason: String) -> bool:
    var records: ItemList = main.get_node(STATUS + "ActivityRecords")
    for index in range(records.item_count):
        var row := records.get_item_text(index).to_lower()
        if order_name in row and "order failed" in row and reason in row: return true
    return false

func start_scenario(scenario_name: String) -> bool:
    TranslationServer.set_locale("en")
    main = load("res://Scenes/Main.tscn").instantiate()
    root.add_child(main)
    current_scene = main
    await settle()
    var onboarding := main.get_node_or_null("AccessibilityOnboarding")
    if onboarding != null and onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await settle()
    main.get_node(HOME + "Menu/NewGame").emit_signal("pressed")
    var entries: ItemList = main.get_node(HOME + "Choices/Entries")
    for index in range(entries.item_count):
        if entries.get_item_text(index) == scenario_name:
            entries.emit_signal("item_activated", index)
            await settle()
            return check(main.get_node("Interface").visible, "The %s session must open" % scenario_name)
    return check(false, "Home must offer %s" % scenario_name)

func bind_controls() -> bool:
    tree = main.find_child("MapRecords", true, false)
    items = main.find_child("DeployableItems", true, false)
    placement = main.find_child("DeployableOrderPlacement", true, false)
    begin = main.find_child("BeginDeployment", true, false)
    x_field = main.find_child("DeploymentX", true, false)
    y_field = main.find_child("DeploymentY", true, false)
    confirm = main.find_child("ConfirmDeployment", true, false)
    cancel = main.find_child("CancelDeployment", true, false)
    pickup = main.find_child("PickupDeployable", true, false)
    status = main.get_node(STATUS + "Status")
    inspector = main.get_node(STATUS + "Inspector")
    return check(tree and items and placement and begin and x_field and y_field and confirm and cancel and pickup,
        "The active session must offer native deployable order and draft controls")

func verify_pointer_deploy_and_pickup(system: String, origin: Vector2i, inspect_on_map: bool) -> bool:
    var ship := find_record(tree.get_root(), "Ship 1,")
    if not check(ship != null, "The starting ship must be selectable in the map list"): return false
    await inspect_record(ship)
    var ordinary := options(items, "Satellite")
    if not check(ordinary.size() == 2 and ordinary[0] != ordinary[1] and options(items, "Advanced Satellite").size() == 1,
        "The focused ship must list both distinguishable Satellite instances and its Advanced Satellite"): return false
    if not check(placement.get_item_text(placement.selected).begins_with("Replace"),
        "Replace must be the initial order placement choice"): return false
    if not select_option(items, ordinary[1]): return false
    var recenter: Button = main.get_node(HEADER + "Recenter")
    recenter.emit_signal("pressed")
    await settle()
    await activate(begin)
    if not check(confirm.is_visible_in_tree() and confirm.disabled and x_field.text.is_empty() and y_field.text.is_empty(),
        "Starting a draft must require a position before confirming"): return false

    var map: Control = main.get_node("GalaxyMap")
    var pointer := map.get_global_rect().get_center() + Vector2(35, 20)
    var target := origin + Vector2i(35, -20)
    await click_map(pointer, MOUSE_BUTTON_LEFT)
    if not check(x_field.text == str(target.x) and y_field.text == str(target.y) and not confirm.disabled,
        "A placement click must stage the exact coordinates relative to the recentered ship, got %s, %s" % [x_field.text, y_field.text]): return false
    if not check(find_record(tree.get_root(), "Satellite,") == null and not status.text.contains("sensor.deploy accepted"),
        "Staging a pointer position must issue no command before explicit confirmation"): return false
    await activate(confirm)
    var satellite := find_record(tree.get_root(), "Satellite,")
    if not check(satellite != null and satellite.get_text(0).ends_with("current") and options(items, "Satellite") == [ordinary[0]],
        "Confirmation must deploy the selected exact instance and preserve the other cargo instance"): return false

    if inspect_on_map:
        await click_map(pointer, MOUSE_BUTTON_LEFT)
    else:
        await inspect_record(satellite)
    var position_label := "%s (%d, %d)" % [system, target.x, target.y]
    if not check(inspector.text.contains(position_label) and pickup.is_visible_in_tree() and not pickup.disabled,
        "The current satellite must be inspectable at the commanded position with pickup still available for the focused ship"): return false
    var system_row := find_record(tree.get_root(), system)
    if not check(system_row != null, "The current system must have a semantic map row"): return false
    await inspect_record(system_row)
    if not check(not inspector.text.contains(position_label) and pickup.disabled,
        "System inspection must clear the previous deployable pickup action"): return false
    await inspect_record(satellite)
    if not check(not pickup.disabled, "Inspecting the same satellite again must restore pickup"): return false
    begin.grab_focus()
    await settle()
    await press_joy(JOY_BUTTON_DPAD_DOWN)
    if not check(root.gui_get_focus_owner() == pickup, "Controller D-pad navigation must reach the adjacent pickup control"): return false
    await press_joy(JOY_BUTTON_A)
    var recovered := options(items, "Satellite")
    var remaining := find_record(tree.get_root(), "Satellite,")
    return check(status.text.contains("sensor.pickup accepted") and recovered.size() == 2 and ordinary[0] in recovered
        and ordinary[1] not in recovered and (remaining == null or not remaining.get_text(0).ends_with("current")),
        "Pickup must remove the live deployable and return a fresh Satellite instance to the same ship")

func verify_builtin_advanced_satellite() -> bool:
    var original := options(items, "Advanced Satellite")
    if not select_option(items, "Advanced Satellite"): return false
    await activate(begin)
    await type_coordinate(x_field, "-12")
    await type_coordinate(y_field, "34")
    await activate(confirm)
    var advanced := find_record(tree.get_root(), "Advanced Satellite,", "current")
    if not check(advanced != null and options(items, "Advanced Satellite").is_empty(),
        "The built-in Advanced Satellite must deploy using typed coordinates and leave cargo"): return false
    await inspect_record(advanced)
    if not check(inspector.text.contains("Initial System (-12, 34)") and not pickup.disabled,
        "The placed Advanced Satellite must be inspectable at the exact built-in system position"): return false
    await activate(pickup)
    var recovered := options(items, "Advanced Satellite")
    return check(status.text.contains("sensor.pickup accepted") and recovered.size() == 1 and recovered != original
        and find_record(tree.get_root(), "Advanced Satellite,", "current") == null,
        "The built-in Advanced Satellite must round trip as a fresh cargo instance")

func verify_pointing_interruptions(move: Button, move_placement: OptionButton) -> bool:
    if not select_option(move_placement, "Replace"): return false
    move.grab_focus()
    await press_joy(JOY_BUTTON_A)
    await press_joy(JOY_BUTTON_START)
    var menu: Window = main.get_node("SessionMenu")
    if not check(menu.visible, "Menu must open while pointing"): return false
    menu.find_child("Resume", true, false).emit_signal("pressed")
    await settle()
    if not check(root.gui_get_focus_owner() == move, "Resuming must restore focus to Move"): return false
    await press_joy(JOY_BUTTON_A)
    if not check(status.text.contains("QUEUE 1"), "First A after resuming must enter pointing without replacing the queue"): return false

    root.propagate_notification(Node.NOTIFICATION_WM_CLOSE_REQUEST)
    await settle()
    var exit_session: Window = main.get_node("ExitSession")
    if not check(exit_session.visible, "A desktop close request must prompt while pointing"): return false
    exit_session.get_node("Content/Cancel").emit_signal("pressed")
    await settle()
    if not check(root.gui_get_focus_owner() == move, "Cancelling quit must restore focus to Move"): return false
    await press_joy(JOY_BUTTON_A)
    await press_joy(JOY_BUTTON_B)
    return check(status.text.contains("QUEUE 1"), "Returning from quit and cancelling a new point must preserve the order queue")

func verify_controller_pointing() -> bool:
    var move: Button = main.get_node_or_null(HEADER + "MoveOnMap")
    var move_placement: OptionButton = main.get_node_or_null(HEADER + "MovePlacement")
    var choose: Button = main.find_child("ChooseDeploymentOnMap", true, false)
    if not check(move and move_placement and choose,
        "Move and deployment must expose native controller pointing entry controls"): return false

    await inspect_record(find_record(tree.get_root(), "Ship 1,"))
    if not check(not move.disabled and move_placement.selected == 0,
        "System-map movement must start with Replace available for the focused ship"): return false
    var recenter: Button = main.get_node(HEADER + "Recenter")
    recenter.emit_signal("pressed")
    await settle()
    move.grab_focus()
    await press_joy(JOY_BUTTON_A)
    await hold_axis(JOY_AXIS_LEFT_X, 0.7)
    if not check(not status.text.contains("ship.move accepted"),
        "Entering and panning in pointing mode must leave the order unchanged"): return false
    await press_joy(JOY_BUTTON_A)
    if not check(status.text.contains("ship.move accepted") and status.text.contains("QUEUE 0"),
        "Choosing the reticle position must submit one replace move through normal admission"): return false
    var move_position := RegEx.create_from_string("\\(([1-9][0-9]*), 0\\)")
    if not check(move_position.search(status.text) != null,
        "The admitted move must target the new system-local coordinate under the panned reticle"): return false
    if not check(root.gui_get_focus_owner() == move,
        "Choosing a move point must restore focus to the Move control"): return false
    if not select_option(move_placement, "Append"): return false
    await press_joy(JOY_BUTTON_A)
    await hold_axis(JOY_AXIS_LEFT_Y, 0.7)
    await press_joy(JOY_BUTTON_A)
    if not check(status.text.contains("ship.move accepted") and status.text.contains("QUEUE 1"),
        "The same reticle must honor the Append choice"): return false
    if not await verify_pointing_interruptions(move, move_placement): return false

    await activate(begin)
    choose.grab_focus()
    await press_joy(JOY_BUTTON_A)
    await press_joy(JOY_BUTTON_B)
    if not check(root.gui_get_focus_owner() == choose and confirm.is_visible_in_tree()
        and confirm.disabled and x_field.text.is_empty() and y_field.text.is_empty(),
        "Cancelling reticle pointing must restore focus and keep the unmodified deployment draft"): return false
    recenter.emit_signal("pressed")
    await settle()
    await press_joy(JOY_BUTTON_A)
    await hold_axis(JOY_AXIS_RIGHT_Y, -0.75)
    await hold_axis(JOY_AXIS_LEFT_X, 0.35)
    await press_joy(JOY_BUTTON_A)
    if not check(x_field.text.is_valid_int() and int(x_field.text) > 0 and y_field.text == "0" and not confirm.disabled,
        "Panning after zoom must stage a whole system-local position to the right of the centered ship"): return false
    if not check(status.text.contains("QUEUE 1") and not status.text.contains("sensor.deploy accepted"),
        "Choosing a deployment point must leave the order queue unchanged until separately confirmed"): return false
    var staged_x := int(x_field.text)
    choose.grab_focus()
    await press_joy(JOY_BUTTON_A)
    await press_joy(JOY_BUTTON_DPAD_RIGHT)
    await press_joy(JOY_BUTTON_DPAD_UP)
    await press_joy(JOY_BUTTON_A)
    if not check(x_field.text == str(staged_x + 1) and y_field.text == "1",
        "Controller D-pad nudges must reach adjacent exact system coordinates at the current zoom"): return false
    await activate(confirm)
    return check(status.text.contains("sensor.deploy accepted") and status.text.contains("QUEUE 0"),
        "Separate deployment confirmation must submit the controller-selected position")

func verify_wide_pointing() -> bool:
    var move: Button = main.get_node(HEADER + "MoveOnMap")
    var recenter: Button = main.get_node(HEADER + "Recenter")
    var hint: Label = main.get_node("Interface/Header/Content/NavigationHint")
    var choose: Button = main.find_child("ChooseDeploymentOnMap", true, false)
    var map: Control = main.get_node("GalaxyMap")
    await inspect_record(find_record(tree.get_root(), "Ship 1,"))
    var origin := "(%d %d)" % [COORDINATE_LIMIT, -COORDINATE_LIMIT]
    if not check(inspector.text.replace(",", "").contains(origin),
        "The wide-pointing fixture must place the ship at (+2^50, -2^50)"): return false
    recenter.emit_signal("pressed")
    await settle()
    move.grab_focus()
    await press_joy(JOY_BUTTON_A)
    if not check(hint.text.replace(",", "").contains("Point " + origin),
        "Recentering must preserve the fixture's exact coordinates"): return false
    await press_joy(JOY_BUTTON_DPAD_LEFT)
    await press_joy(JOY_BUTTON_DPAD_UP)
    var target_x := COORDINATE_LIMIT - 1
    var target_y := -COORDINATE_LIMIT + 1
    var target := "(%d %d)" % [target_x, target_y]
    if not check(hint.text.replace(",", "").contains("Point " + target),
        "D-pad must nudge by one unit on each axis at the coordinate limit. Hint: " + hint.text): return false
    await press_joy(JOY_BUTTON_A)
    if not check(status.text.contains("ship.move accepted") and status.text.replace(",", "").contains(target),
        "Move must admit the exact destination displayed while pointing"): return false

    recenter.emit_signal("pressed")
    await settle()
    var pointer := map.get_global_rect().get_center() + Vector2(-36, -24)
    await click_map(pointer, MOUSE_BUTTON_WHEEL_UP)
    var pointer_x := COORDINATE_LIMIT - 36
    var pointer_y := -COORDINATE_LIMIT + 24
    await click_map(pointer, MOUSE_BUTTON_RIGHT)
    if not check(status.text.contains("ship.move accepted") and status.text.replace(",", "").contains("(%d %d)" % [pointer_x, pointer_y]),
        "Mouse Move must retain the exact destination under cursor-centred zoom"): return false

    await activate(begin)
    await click_map(pointer, MOUSE_BUTTON_LEFT)
    if not check(x_field.text == str(pointer_x) and y_field.text == str(pointer_y),
        "Pointer placement must stage the same exact coordinate as Mouse Move"): return false

    recenter.emit_signal("pressed")
    await settle()
    choose.grab_focus()
    await press_joy(JOY_BUTTON_A)
    await press_joy(JOY_BUTTON_DPAD_LEFT)
    await press_joy(JOY_BUTTON_DPAD_UP)
    await press_joy(JOY_BUTTON_A)
    if not check(x_field.text == str(target_x) and y_field.text == str(target_y) and not confirm.disabled,
        "Deployment must stage the same one-unit destination after zoom"): return false
    await activate(confirm)
    return check(status.text.contains("sensor.deploy accepted"),
        "Deployment confirmation must submit the staged point through normal admission")

func verify_coordinate_draft_and_queue() -> bool:
    var map: Control = main.get_node("GalaxyMap")
    await click_map(map.get_global_rect().get_center() + Vector2(80, 45), MOUSE_BUTTON_RIGHT)
    if not check(status.text.contains("ship.move accepted"), "Normal right-click must still buffer movement outside the draft"): return false
    if not select_option(items, "Advanced Satellite"): return false
    if not select_option(placement, "Append"): return false
    await activate(begin)
    await type_coordinate(x_field, "-95")
    if not check(confirm.disabled, "One coordinate must be insufficient to submit a deployment"): return false
    await type_coordinate(y_field, "x")
    if not check(confirm.disabled, "Invalid coordinate text must keep confirmation disabled"): return false
    await type_coordinate(y_field, "-26")
    if not check(not confirm.disabled, "Signed coordinates must be enterable using the keyboard"): return false
    await activate(confirm)
    if not check(status.text.contains("sensor.deploy accepted") and status.text.contains("QUEUE 1")
        and find_record(tree.get_root(), "Advanced Satellite,") == null and options(items, "Advanced Satellite").size() == 1,
        "Append must queue exact deploy intent behind the active move without consuming cargo yet"): return false

    if not select_option(placement, "Replace"): return false
    await activate(begin)
    await press_key(KEY_ESCAPE)
    if not check(not confirm.is_visible_in_tree() and status.text.contains("QUEUE 1"),
        "Escape must cancel the local draft without changing the admitted queue"): return false
    await activate(begin)
    await press_joy(JOY_BUTTON_B)
    if not check(not confirm.is_visible_in_tree() and status.text.contains("QUEUE 1"),
        "The controller cancel button must cancel only the local draft"): return false
    await activate(begin)
    await activate(cancel)
    if not check(not confirm.is_visible_in_tree() and status.text.contains("QUEUE 1"),
        "The visible cancel control must cancel only the local draft"): return false

    var other_ship := find_record(tree.get_root(), "Ship 2,")
    if not check(other_ship != null, "The other player-owned preview ship must be selectable"): return false
    await activate(begin)
    await inspect_record(other_ship)
    if not check(not confirm.is_visible_in_tree(), "Changing acting ships must invalidate the previous placement draft"): return false
    await inspect_record(find_record(tree.get_root(), "Ship 1,"))
    if not select_option(items, "Advanced Satellite"): return false
    await activate(begin)
    await type_coordinate(x_field, "-90")
    await type_coordinate(y_field, "-25")
    await activate(confirm)
    var advanced := find_record(tree.get_root(), "Advanced Satellite,")
    if not check(advanced != null and status.text.contains("sensor.deploy accepted") and status.text.contains("QUEUE 0")
        and options(items, "Advanced Satellite").is_empty(), "Replace must discard the move and queued draft and deploy the available item"): return false
    await inspect_record(advanced)
    if not check(inspector.text.contains("Aster (-90, -25)"), "Typed coordinates must become the authoritative deployed position"): return false

    await inspect_record(find_record(tree.get_root(), "Ship 2,"))
    await inspect_record(find_record(tree.get_root(), "Advanced Satellite,"))
    return check(not pickup.is_visible_in_tree() or pickup.disabled,
        "An observed satellite in another system must not offer pickup for the focused ship")

func verify_out_of_range_approach(pause: Button) -> bool:
    await inspect_record(find_record(tree.get_root(), "Ship 1,"))
    if not select_option(items, "Satellite") or not select_option(placement, "Replace"): return false
    await activate(begin)
    await type_coordinate(x_field, "2600")
    await type_coordinate(y_field, "-40")
    await activate(confirm)
    if not check(status.text.contains("sensor.deploy accepted") and status.text.contains("Active")
        and find_record(tree.get_root(), "Satellite,", "current") == null and options(items, "Satellite").size() == 2,
        "Out-of-range placement must admit an approach order and leave the inventory untouched while paused"): return false

    # Both orders can reference the same exact item until the first one executes.
    if not select_option(placement, "Append"): return false
    await activate(begin)
    await type_coordinate(x_field, "2600")
    await type_coordinate(y_field, "-40")
    await activate(confirm)
    if not check(status.text.contains("sensor.deploy accepted") and status.text.contains("QUEUE 1")
        and not activity_has_order_failure("deployment", "required item is unavailable"),
        "The second deployment must be accepted before the item is consumed"): return false

    var activity: Button = main.get_node(HEADER + "ActivityFeed")
    await activate(activity)
    if not check(activity.text == "Activity", "Reviewing Activity must acknowledge the command receipts before advancing"): return false

    var presets: Container = main.get_node(STATUS + "PacingControls/Presets")
    var fast: Button = presets.get_child(presets.get_child_count() - 1)
    fast.emit_signal("pressed")
    if pause.text == "Resume": pause.emit_signal("pressed")
    var deadline := Time.get_ticks_msec() + 8000
    var satellite: TreeItem
    while Time.get_ticks_msec() < deadline:
        await process_frame
        satellite = find_record(tree.get_root(), "Satellite,", "current")
        if satellite != null and status.text.contains("QUEUE 0"): break
    if pause.text == "Pause": pause.emit_signal("pressed")
    if not check(satellite != null and options(items, "Satellite").size() == 1 and status.text.contains("QUEUE 0"),
        "Advancing the approach must deploy once, consume exactly one item, and resolve both orders"): return false
    await settle()
    if not check(activity_has_order_failure("deployment", "required item is unavailable") and activity.text == "Activity (new)",
        "An accepted deployment that later fails must show its localized reason and mark Activity unread"): return false
    await inspect_record(satellite)
    return check(inspector.text.contains("Aster (2,600, -40)"),
        "Approach must preserve the fixed destination even though the acting ship moved. Inspector: " + inspector.text)

func verify_queued_pickup_failure(pause: Button) -> bool:
    await inspect_record(find_record(tree.get_root(), "Ship 1,"))
    var recenter: Button = main.get_node(HEADER + "Recenter")
    recenter.emit_signal("pressed")
    await settle()
    var map: Control = main.get_node("GalaxyMap")
    await click_map(map.get_global_rect().get_center() + Vector2(120, 0), MOUSE_BUTTON_RIGHT)
    if not check(status.text.contains("ship.move accepted"), "A move must hold both pickup orders while paused"): return false

    await inspect_record(find_record(tree.get_root(), "Satellite,", "current"))
    if not select_option(placement, "Append"): return false
    for queue_size in [1, 2]:
        await activate(pickup)
        if not check(status.text.contains("sensor.pickup accepted") and status.text.contains("QUEUE %d" % queue_size),
            "Both pickup orders must be accepted while the target remains available"): return false

    var activity: Button = main.get_node(HEADER + "ActivityFeed")
    await activate(activity)
    if not check(activity.text == "Activity", "Reviewing Activity must acknowledge the pickup receipts before advancing"): return false

    pause.emit_signal("pressed")
    var deadline := Time.get_ticks_msec() + 8000
    while Time.get_ticks_msec() < deadline:
        await process_frame
        if find_record(tree.get_root(), "Satellite,", "current") == null and status.text.contains("QUEUE 0"): break
    if pause.text == "Pause": pause.emit_signal("pressed")
    if not check(find_record(tree.get_root(), "Satellite,", "current") == null and options(items, "Satellite").size() == 2
        and status.text.contains("QUEUE 0"), "The first pickup must recover one item and invalidate the second order"): return false

    await settle()
    return check(activity_has_order_failure("pickup", "target removed") and activity.text == "Activity (new)",
        "An accepted pickup that loses its target must show its localized reason and mark Activity unread")

func run():
    if not check(ProjectSettings.get_setting("application/config/use_custom_user_dir", false),
        "Run this test against a copy configured with an isolated user directory"): return
    var builtin := "--built-in" in OS.get_cmdline_user_args()
    if not await start_scenario("Minimal New Game" if builtin else "Development Visual Preview") or not bind_controls(): return
    var pause: Button = main.get_node(STATUS + "PacingControls/PauseOrResume")
    if pause.text == "Pause":
        pause.emit_signal("pressed")
        await settle()
    if not check(pause.text == "Resume", "Pause must hold movement while verifying command order"): return
    if builtin:
        if "--wide-pointing" in OS.get_cmdline_user_args():
            if not await verify_wide_pointing(): return
            print("PASS: exact controller Move and deployment plus cursor-centred pointer placement at the coordinate limit")
            quit(0)
            return
        if "--controller-pointing" in OS.get_cmdline_user_args():
            if not await verify_controller_pointing(): return
            print("PASS: controller reticle move, append, cancel and deployment")
            quit(0)
            return
        if not await verify_pointer_deploy_and_pickup("Initial System", Vector2i.ZERO, true): return
        if not await verify_builtin_advanced_satellite(): return
        print("PASS: built-in Satellite and Advanced Satellite deployment and pickup")
    else:
        if not await verify_pointer_deploy_and_pickup("Aster", Vector2i(-100, -40), false): return
        if not await verify_coordinate_draft_and_queue(): return
        if not await verify_out_of_range_approach(pause): return
        if not await verify_queued_pickup_failure(pause): return
        print("PASS: pointer and keyboard deployment, controller pickup, exact items and positions, approach, replace, append, draft cancellation, and Activity failure reasons")
    quit(0)
