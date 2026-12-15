# Exercises native flight controls against the authored preview. Use --fly-through
# with --fixed-fps 20 to advance the appended route without real-time waiting.
# For --coordinate-boundary, set the scratch preview courier's starting X to 1125899906842623.
extends SceneTree

var main
const SAVE_NAME = "Manual Flight Smoke"
const VIEW_CONTROLS = "Interface/Header/Content/ViewControls/"

func _initialize():
    call_deferred("_run")

func check(condition, description):
    if not condition:
        push_error(description)
        quit(1)
    return condition

func frames(count = 2):
    for index in range(count):
        await process_frame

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
    await frames()
    if button == MOUSE_BUTTON_RIGHT:
        var planning = main.find_child("OrderPlanningStatus", true, false)
        var deadline = Time.get_ticks_msec() + 15000
        while planning.is_visible_in_tree() and Time.get_ticks_msec() < deadline:
            await process_frame
        check(not planning.is_visible_in_tree(), "The clicked move must finish planning")

func key(code, pressed):
    var event = InputEventKey.new()
    event.physical_keycode = code
    event.keycode = code
    event.pressed = pressed
    root.push_input(event)

func find_row(item, fragment):
    if item.get_text(0).contains(fragment) and item.get_metadata(0) != null:
        return item
    for child in item.get_children():
        var match_row = find_row(child, fragment)
        if match_row != null:
            return match_row
    return null

func select_row(records, item):
    item.select(0)
    records.emit_signal("item_selected")
    await frames()

func verify_coordinate_boundary(pause):
    var records = main.find_child("MapRecords", true, false)
    var first_ship = find_row(records.get_root(), "Ship 1,")
    if not check(first_ship != null, "The coordinate fixture must have a player ship"): return false
    await select_row(records, first_ship)
    var inspector = main.find_child("Inspector", true, false)
    if not check(inspector.text.replace(",", "").contains("1125899906842623"),
        "The fixture must place S1 one unit from the coordinate limit"): return false

    main.find_child("TakeManualFlightControl", true, false).emit_signal("pressed")
    await frames()
    pause.emit_signal("pressed")
    await frames()
    key(KEY_W, true)
    await create_timer(1.1).timeout
    var status = main.find_child("ManualFlightStatus", true, false)
    var follow = main.find_child("FollowManualFlightShip", true, false)
    var notice = main.find_child("ManualFlightNotice", true, false)
    if not check(status.is_visible_in_tree() and status.text.contains("S1") and follow.button_pressed,
        "After reaching the limit S1 must remain piloted and followed"): return false
    if not check(pause.text == "Resume" and notice != null and notice.is_visible_in_tree()
        and notice.text.contains("coordinate limit"), "At the limit the session must pause with a reason"): return false

    var stopped = inspector.text
    if not check(stopped.replace(",", "").contains("1125899906842624"),
        "The published stop position must be at the last valid map coordinate"): return false
    pause.emit_signal("pressed")
    await create_timer(0.1).timeout
    if not check(pause.text == "Pause" and inspector.text == stopped,
        "Resuming with W held must neither move the ship nor immediately stop it again"): return false
    key(KEY_W, false)
    key(KEY_S, true)
    await create_timer(1.6).timeout
    key(KEY_S, false)
    return check(pause.text == "Pause" and inspector.text != stopped,
        "A fresh reverse input must let the player fly away from the limit")

func verify_save_and_load(pause):
    var records = main.find_child("MapRecords", true, false)
    await select_row(records, find_row(records.get_root(), "Ship 2,"))
    await click(Vector2(700, 430), MOUSE_BUTTON_RIGHT)
    pause.emit_signal("pressed")
    await frames()
    key(KEY_W, true)
    await create_timer(0.2).timeout
    key(KEY_W, false)
    await frames()
    var live_flight = main.find_child("ManualFlightStatus", true, false)
    var saved_flight = live_flight.text
    if not check(not saved_flight.contains(" 0 m/s target"), "The save fixture requires a positive throttle target"): return false

    main.get_node(VIEW_CONTROLS + "SaveGame").emit_signal("pressed")
    await frames()
    var save = main.get_node("SaveGame")
    save.get_node("Content/Name").text = SAVE_NAME
    save.get_node("Content/SaveNew").emit_signal("pressed")
    await frames(3)
    if not check(not save.visible, "The manual flight save must succeed"): return false

    main.get_node(VIEW_CONTROLS + "LeaveGame").emit_signal("pressed")
    await frames()
    main.get_node("ExitSession/Content/Discard").emit_signal("pressed")
    await frames(5)
    main = current_scene
    var home = main.get_node("Home/Center/Content")
    home.get_node("Menu/LoadGame").emit_signal("pressed")
    var entries = home.get_node("Choices/Entries")
    var named_save = -1
    for index in range(entries.item_count):
        if entries.get_item_text(index) == SAVE_NAME:
            named_save = index
            break
    if not check(named_save >= 0, "The manual flight save must be selectable in Load Game"): return false
    entries.emit_signal("item_activated", named_save)
    await frames(4)

    var restored = main.find_child("ManualFlightStatus", true, false)
    if not check(restored != null and restored.is_visible_in_tree() and restored.text == saved_flight,
        "Loading must restore the controlled ship, mode, and throttle target"): return false
    pause = main.find_child("PauseOrResume", true, false)
    if not check(pause.text == "Resume", "Loading a piloted ship must pause even if the game was saved while running"): return false
    records = main.find_child("MapRecords", true, false)
    await select_row(records, find_row(records.get_root(), "Ship 2,"))
    var inspector = main.find_child("Inspector", true, false)
    return check(inspector.text.contains("Suspended orders: 1"), "Loading must leave the piloted ship's orders suspended")

func verify_fly_through(pause):
    var follow = main.find_child("FollowManualFlightShip", true, false)
    var release = main.find_child("ReleaseManualFlightControl", true, false)
    var inspector = main.find_child("Inspector", true, false)
    var status = main.find_child("Status", true, false)
    follow.button_pressed = false
    await frames()
    await click(Vector2(700, 430), MOUSE_BUTTON_RIGHT)
    await click(Vector2(720, 450), MOUSE_BUTTON_RIGHT, true)
    if not check(inspector.text.contains("Suspended orders: 2"), "Shift append must remain suspended under manual control"): return false

    release.emit_signal("pressed")
    await frames()
    if not check(status.text.contains("QUEUE 1"), "Release must start the two-node route: " + status.text): return false
    pause.emit_signal("pressed")
    for index in range(1_900):
        await process_frame
        if status.text.contains("QUEUE 0"): break
    if not check(status.text.contains("QUEUE 0") and status.text.contains("Active") and status.text.contains("in flight"),
        "The intermediate move must promote its successor in flight: " + status.text): return false

    for index in range(1_900):
        await process_frame
        if status.text.contains("Completed"): break
    return check(status.text.contains("Completed") and status.text.contains("stationary"),
        "The final move must complete at rest: " + status.text)

func _run():
    TranslationServer.set_locale("en")
    var arguments = OS.get_cmdline_user_args()
    var boundary = arguments.size() == 1 and arguments[0] == "--coordinate-boundary"
    var fly_through = arguments.size() == 1 and arguments[0] == "--fly-through"
    if not arguments.is_empty() and not boundary and not fly_through:
        var actual = ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/")
        if not check(arguments.size() == 1 and actual == arguments[0].simplify_path().trim_suffix("/")
            and actual.get_file().begins_with("GalaxyCommandManualFlightSmoke."),
            "Save/load coverage requires the exact dedicated GalaxyCommandManualFlightSmoke directory"): return
        var saves = DirAccess.open("user://saves")
        if not check(saves == null or saves.get_files().is_empty(), "The manual flight smoke profile must start without saves"): return
    main = load("res://Scenes/Main.tscn").instantiate()
    root.add_child(main)
    current_scene = main

    await frames()
    var onboarding = main.get_node_or_null("AccessibilityOnboarding")
    if onboarding != null and onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await frames()
    var home = main.get_node("Home/Center/Content")
    home.get_node("Menu/NewGame").emit_signal("pressed")
    var scenarios = home.get_node("Choices/Entries")
    var preview = -1
    for index in range(scenarios.item_count):
        if scenarios.get_item_text(index) == "Development Visual Preview":
            preview = index
            break
    if not check(preview >= 0, "The development preview must be selectable"): return
    scenarios.emit_signal("item_activated", preview)
    await frames()

    var pause = main.find_child("PauseOrResume", true, false)
    if pause.text == "Pause":
        pause.emit_signal("pressed")
        await frames()
    if boundary:
        if not await verify_coordinate_boundary(pause): return
        print("MANUAL_FLIGHT_BOUNDARY_VERIFIED paused with control, follow, and recovery")
        quit(0)
        return
    await click(Vector2(380, 270), MOUSE_BUTTON_LEFT)
    await click(Vector2(540, 400), MOUSE_BUTTON_LEFT)
    var take = main.find_child("TakeManualFlightControl", true, false)
    if not check(take != null and take.is_visible_in_tree() and not take.disabled, "Selecting an owned ship must offer Take Control"): return
    await click(Vector2(700, 430), MOUSE_BUTTON_RIGHT)
    take.emit_signal("pressed")
    await frames()
    if fly_through:
        if not await verify_fly_through(pause): return
        print("MAP_ROUTE_VERIFIED intermediate fly-through and final stop")
        quit(0)
        return

    var flight = main.find_child("ManualFlightStatus", true, false)
    var follow = main.find_child("FollowManualFlightShip", true, false)
    var mode = main.find_child("ManualFlightMode", true, false)
    var release = main.find_child("ReleaseManualFlightControl", true, false)
    if not check(flight.is_visible_in_tree() and flight.text.contains("S1") and flight.text.contains("Momentary"), "Flight must identify the controlled ship and its mode"): return
    if not check(follow.button_pressed, "The camera must follow by default"): return
    var cruise = main.find_child("ToggleManualCruise", true, false)
    if not check(cruise != null and cruise.is_visible_in_tree() and not cruise.disabled,
        "The piloted ship must offer cruise arming"): return
    cruise.emit_signal("pressed")
    await frames()
    if not check(cruise.text == "Cancel Cruise Arming", "The cruise button must arm the piloted ship"): return
    key(KEY_C, true)
    key(KEY_C, false)
    await frames()
    if not check(cruise.text == "Arm Cruise", "A fresh C press must cancel cruise arming"): return
    follow.button_pressed = false
    await frames()
    if not check(flight.is_visible_in_tree(), "Disabling follow must retain manual control"): return
    var inspector = main.find_child("Inspector", true, false)
    await click(Vector2(700, 430), MOUSE_BUTTON_RIGHT)
    if not check(inspector.text.contains("Suspended orders: 1"), "Right-click must replace the suspended orders"): return
    await click(Vector2(720, 450), MOUSE_BUTTON_RIGHT, true)
    if not check(inspector.text.contains("Suspended orders: 2"), "Shift-right-click must append a suspended order"): return
    if not check(flight.is_visible_in_tree(), "Map move and append must retain manual control"): return

    mode.emit_signal("pressed")
    await frames()
    if not check(flight.text.contains("Throttle") and flight.text.contains("target"), "Throttle mode must display its target speed"): return
    var previous_target = flight.text
    key(KEY_W, true)
    pause.emit_signal("pressed")
    await create_timer(0.1).timeout
    if not check(flight.text == previous_target, "A W press held through unpause must leave the previous target intact"): return
    key(KEY_W, false)
    key(KEY_W, true)
    await create_timer(0.3).timeout
    if not check(flight.text != previous_target, "A fresh W press after unpause must raise the throttle target"): return
    if not check(main.find_child("Status", true, false).text.contains("in flight"),
        "The session status must report a moving manually piloted ship as in flight"): return
    key(KEY_W, false)
    key(KEY_X, true)
    await frames()
    key(KEY_X, false)
    if not check(flight.text.contains("0 m/s"), "X must reset the throttle target"): return
    pause.emit_signal("pressed")
    await frames()

    var records = main.find_child("MapRecords", true, false)
    var second_ship = find_row(records.get_root(), "Ship 2,")
    if not check(second_ship != null, "The preview must have a second inspectable ship"): return
    await select_row(records, second_ship)
    if not check(flight.text.contains("S1"), "Inspecting another ship must leave the current ship piloted"): return
    if not check(take.is_visible_in_tree() and take.text == "Switch Control", "Another eligible ship must offer a direct switch"): return
    follow.button_pressed = true
    pause.emit_signal("pressed")
    await frames()
    key(KEY_W, true)
    await create_timer(0.1).timeout
    take.emit_signal("pressed")
    await create_timer(0.1).timeout
    if not check(flight.text.contains("S2") and flight.text.contains(" 0 m/s target"),
        "Switch Control must transfer without carrying the held W input to the new ship"): return
    var view = main.get_node("Interface/Header/Content/View")
    if not check(view.text.contains("Borealis"), "The follow camera must frame the newly piloted system"): return
    key(KEY_W, false)
    pause.emit_signal("pressed")
    await frames()
    var first_ship = find_row(records.get_root(), "Ship 1,")
    if not check(first_ship != null, "The released ship must remain inspectable"): return
    await select_row(records, first_ship)
    if not check(inspector.text.contains("Active"), "Switching must resume the prior ship's valid orders"): return
    if not arguments.is_empty():
        if not await verify_save_and_load(pause): return
        flight = main.find_child("ManualFlightStatus", true, false)
        release = main.find_child("ReleaseManualFlightControl", true, false)
        print("MANUAL_FLIGHT_SAVE_VERIFIED restored paused with target and suspended orders")
    release.emit_signal("pressed")
    await frames()
    if not check(not flight.is_visible_in_tree(), "Release Control must dismiss the active flight panel"): return
    print("MANUAL_FLIGHT_VERIFIED take, cruise arming, follow, map orders, throttle inputs, switch, release")
    quit(0)
