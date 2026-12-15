# Run through RunOrderPlanningIntegration.py with an isolated eight-ship preview.
extends SceneTree

const VIEW_CONTROLS = "Interface/Header/Content/ViewControls/"
const STATUS_CONTENT = "Interface/StatusPanel/Scroll/Margin/Content/"
const ORDER_PLANNING_TIMEOUT_MSEC = 15000
const MEMBERS = [Vector2(400, 240), Vector2(480, 240), Vector2(560, 240), Vector2(640, 240),
    Vector2(400, 320), Vector2(480, 320), Vector2(560, 320), Vector2(640, 320)]

var main
var status
var inspector
var frame_started_usec := 0
var longest_frame_usec := 0

func _initialize():
    call_deferred("_run")

func check(condition, description):
    if not condition:
        push_error(description)
        quit(1)
    return condition

func click(position, button, shift = false):
    var event = InputEventMouseButton.new()
    event.position = position
    event.global_position = position
    event.button_index = button
    event.shift_pressed = shift
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)

func press_escape():
    var event = InputEventKey.new()
    event.physical_keycode = KEY_ESCAPE
    event.keycode = KEY_ESCAPE
    event.pressed = true
    root.push_input(event)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event)

func advance_frame():
    await process_frame
    var now = Time.get_ticks_usec()
    longest_frame_usec = maxi(longest_frame_usec, now - frame_started_usec)
    frame_started_usec = now

func clock_text():
    return status.text.get_slice("|", 0).strip_edges()

func check_members(expect_orders):
    var summary = "Active" if expect_orders else "no current order"
    var inspected := {}
    for position in MEMBERS:
        click(position, MOUSE_BUTTON_LEFT)
        if not check(inspector.text.contains(summary), "Group member at %s must show '%s': %s" % [position, summary, inspector.text]):
            return false
        inspected[inspector.text.get_slice("|", 1).strip_edges()] = true
    if not check(inspected.size() == MEMBERS.size(), "Map inspection must follow selection for every group member"):
        return false
    return true

func select_group():
    for index in range(MEMBERS.size()):
        click(MEMBERS[index], MOUSE_BUTTON_LEFT, index > 0)

func verify_independent_orders(planning, menu):
    var held_clock = clock_text()
    var previous_longest = longest_frame_usec
    longest_frame_usec = 0
    frame_started_usec = Time.get_ticks_usec()
    # Replace and then append on the first ship so reversing the FIFO loses a waypoint.
    click(MEMBERS.front(), MOUSE_BUTTON_LEFT)
    click(Vector2(700, 420), MOUSE_BUTTON_RIGHT)
    for position in MEMBERS:
        click(position, MOUSE_BUTTON_LEFT)
        click(Vector2(740, 445), MOUSE_BUTTON_RIGHT, true)

    await advance_frame()
    if not check(planning.is_visible_in_tree() and clock_text() == held_clock,
        "Independent orders must yield to Godot before the burst completes: " + status.text): return false
    click(MEMBERS.back(), MOUSE_BUTTON_LEFT)
    if not check(status.text.contains("QUEUE 0"), "The tail of the burst must still be pending: " + status.text): return false
    press_escape()
    if not check(menu.visible and planning.is_visible_in_tree() and clock_text() == held_clock,
        "The session menu must open before the independent burst completes"): return false
    await advance_frame()
    if not check(menu.visible and clock_text() == held_clock,
        "The open menu must remain usable during independent planning"): return false
    menu.find_child("Resume", true, false).emit_signal("pressed")

    var held_frames = 2
    var deadline = Time.get_ticks_msec() + ORDER_PLANNING_TIMEOUT_MSEC
    while planning.is_visible_in_tree() and Time.get_ticks_msec() < deadline:
        if not check(clock_text() == held_clock, "Simulation advanced between independent orders"): return false
        # The appends target different ships and belong to one worker batch. The first
        # append must wait until the preceding replacement of that same ship commits.
        for position in MEMBERS:
            click(position, MOUSE_BUTTON_LEFT)
            if not check(status.text.contains("QUEUE 0"),
                "A distinct-ship append became visible before the append batch finished: " + status.text): return false
        held_frames += 1
        await advance_frame()
    if not check(not planning.is_visible_in_tree() and clock_text() == held_clock,
        "The independent burst must finish at the same simulation timestamp"): return false
    for position in MEMBERS:
        click(position, MOUSE_BUTTON_LEFT)
        if not check(status.text.contains("QUEUE 1"), "Every waypoint must survive in capture order: " + status.text): return false
    click(MEMBERS.front(), MOUSE_BUTTON_LEFT)
    if not check(status.text.contains("(60, -60)"),
        "The first ship must append to its newly replaced destination: " + status.text): return false
    await process_frame
    if not check(clock_text() != held_clock, "Simulation must resume after the independent burst"): return false
    print("INDEPENDENT_ORDER_PLANNING_VERIFIED held_frames=%d longest_frame_ms=%.3f" % [held_frames, longest_frame_usec / 1000.0])
    longest_frame_usec = previous_longest
    return true

func verify_deferred_modal(planning, button_name, window_name, destination, append_destination = null):
    select_group()
    click(destination, MOUSE_BUTTON_RIGHT)
    if append_destination != null:
        click(MEMBERS.front(), MOUSE_BUTTON_LEFT)
        click(append_destination, MOUSE_BUTTON_RIGHT, true)
    await process_frame
    if not check(planning.is_visible_in_tree(), "The deferred %s test must start preparing another group" % button_name): return false
    var held_clock = clock_text()
    var button = main.get_node(VIEW_CONTROLS + button_name)
    if not check(not button.disabled, "%s must remain accessible during preparation" % button_name): return false
    button.emit_signal("pressed")
    var modal = main.get_node(window_name)
    if not check(not modal.visible and planning.is_visible_in_tree() and clock_text() == held_clock,
        "%s must wait for the completed group boundary without blocking application updates" % button_name): return false

    var deadline = Time.get_ticks_msec() + ORDER_PLANNING_TIMEOUT_MSEC
    while not modal.visible and Time.get_ticks_msec() < deadline:
        if planning.is_visible_in_tree() and not check(clock_text() == held_clock,
            "The requested %s action must preserve the clock while planning" % button_name): return false
        await process_frame
    var last_command = "ship.move-group accepted" if append_destination == null else "ship.move accepted"
    if not check(modal.visible and not planning.is_visible_in_tree() and status.text.contains(last_command),
        "%s must open after the captured moves are accepted: %s" % [button_name, status.text]): return false
    if append_destination != null and not check(status.text.contains("QUEUE 1"),
        "Save must wait for the independent append after the group replacement: " + status.text): return false
    modal.get_node("Content/Cancel").emit_signal("pressed")
    await process_frame
    return check(not modal.visible, "%s must still be cancellable after it opens" % button_name)

func _run():
    TranslationServer.set_locale("en")
    main = load("res://Scenes/Main.tscn").instantiate()
    root.add_child(main)
    await process_frame
    var onboarding = main.get_node_or_null("AccessibilityOnboarding")
    if onboarding != null and onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await process_frame
    var home = main.get_node("Home/Center/Content")
    home.get_node("Menu/NewGame").emit_signal("pressed")
    var scenarios = home.get_node("Choices/Entries")
    var preview = -1
    for index in range(scenarios.item_count):
        if scenarios.get_item_text(index) == "Development Visual Preview":
            preview = index
            break
    if not check(preview >= 0, "The copied preview must be available"): return
    scenarios.emit_signal("item_activated", preview)
    await process_frame
    await process_frame
    status = main.get_node(STATUS_CONTENT + "Status")
    inspector = main.get_node(STATUS_CONTENT + "Inspector")
    var pause = main.get_node(STATUS_CONTENT + "PacingControls/PauseOrResume")
    var pace = main.get_node(STATUS_CONTENT + "PacingControls/State")
    if pause.text == "Resume":
        pause.emit_signal("pressed")
        await process_frame
        await process_frame
    click(Vector2(380, 270), MOUSE_BUTTON_LEFT)
    if not check(status.text.contains("SYSTEM Aster") and status.text.contains("SHIPS 8"),
        "The fixture must contain eight visible fleet members in Aster: " + status.text): return
    if not check_members(false): return
    select_group()

    var held_clock = clock_text()
    var previous_pace = pace.text
    frame_started_usec = Time.get_ticks_usec()
    click(Vector2(710, 430), MOUSE_BUTTON_RIGHT)
    await advance_frame()
    var planning = main.find_child("OrderPlanningStatus", true, false)
    if not check(planning != null and planning.is_visible_in_tree(),
        "The group move should still be preparing after a rendered frame: " + status.text): return
    if not check(clock_text() == held_clock, "Planning must hold the simulation timestamp"): return
    if not check_members(false): return

    press_escape()
    var menu = main.get_node("SessionMenu")
    if not check(menu.visible and planning.is_visible_in_tree() and clock_text() == held_clock,
        "The menu must open before the group is committed, while simulation time is held"): return
    await advance_frame()
    await advance_frame()
    if not check(menu.visible and clock_text() == held_clock,
        "The open menu must remain usable while group planning continues"): return
    menu.find_child("Resume", true, false).emit_signal("pressed")
    if not check(not menu.visible and clock_text() == held_clock,
        "Closing the menu must restore the map without advancing the held clock"): return

    var held_frames = 3
    # Fixed simulation delta does not control when route workers finish in wall time.
    var deadline = Time.get_ticks_msec() + ORDER_PLANNING_TIMEOUT_MSEC
    while planning.is_visible_in_tree() and Time.get_ticks_msec() < deadline:
        if not check(clock_text() == held_clock, "The clock advanced before the group committed"): return
        if not check_members(false): return
        held_frames += 1
        await advance_frame()
    if not check(not planning.is_visible_in_tree() and clock_text() == held_clock and status.text.contains("ship.move-group accepted"),
        "The accepted command must become visible at the held timestamp: " + status.text): return
    if not check_members(true): return
    await process_frame
    if not check(clock_text() != held_clock and pause.text == "Pause" and pace.text == previous_pace,
        "Simulation must resume at its prior running speed"): return
    if not await verify_deferred_modal(planning, "SaveGame", "SaveGame", Vector2(690, 410), Vector2(740, 445)): return
    if not await verify_deferred_modal(planning, "LeaveGame", "ExitSession", Vector2(730, 410)): return
    pause.emit_signal("pressed")
    await process_frame
    await process_frame
    if not check(pause.text == "Pause", "The independent burst must begin with time running"): return
    if not await verify_independent_orders(planning, menu): return
    print("ORDER_PLANNING_VERIFIED held_frames=%d longest_frame_ms=%.3f" % [held_frames, longest_frame_usec / 1000.0])
    quit(0)
