# Run windowed with --accessibility always --accessibility-driver accesskit
# and pass -- --require-native-ax to require the platform accessibility bridge.
extends SceneTree

const MAP_TREE_NAME = "MapRecords"
const STATION_NAME = "Aster Relay"
const STATION_POSITION = Vector2(720, 300)

func _initialize():
    call_deferred("run")

func check(condition, description):
    if not condition:
        push_error(description)
        quit(1)
    return condition

func settle():
    await process_frame
    await process_frame
    await process_frame

func press_key(code):
    var event = InputEventKey.new()
    event.keycode = code
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)
    await settle()

func push_button(button, position, pressed, shift = false):
    var event = InputEventMouseButton.new()
    event.button_index = button
    event.position = position
    event.global_position = position
    event.pressed = pressed
    event.shift_pressed = shift
    root.push_input(event, true)

func click_map(position, shift = false):
    push_button(MOUSE_BUTTON_LEFT, position, true, shift)
    push_button(MOUSE_BUTTON_LEFT, position, false, shift)
    await settle()

func find_item(item, text):
    if item == null: return null
    if item.get_text(0).contains(text): return item
    for child in item.get_children():
        var found = find_item(child, text)
        if found != null: return found
    return null

func selected_text(tree):
    var row = tree.get_selected()
    return row.get_text(0) if row != null else ""

func drag_map(start, finish):
    push_button(MOUSE_BUTTON_MIDDLE, start, true)
    await process_frame
    var motion = InputEventMouseMotion.new()
    motion.position = finish
    motion.global_position = finish
    motion.relative = finish - start
    motion.button_mask = MOUSE_BUTTON_MASK_MIDDLE
    root.push_input(motion, true)
    push_button(MOUSE_BUTTON_MIDDLE, finish, false)
    await settle()

func verify_station_hit(tree, position, action):
    # A shift-click removes the selected station only if the transformed target is hittable.
    await click_map(position, true)
    if not check(selected_text(tree) == "Aster",
        "%s must make the station hittable at %v, found %s" % [action, position, selected_text(tree)]): return false
    await click_map(position)
    return check(selected_text(tree).contains(STATION_NAME),
        "Clicking the same transformed position must restore station inspection")

func verify_camera_controls(main, tree, inspector, status, pause):
    var before = status.text
    var inspection_before = inspector.text
    if not check(pause.text == "Resume", "Camera acceptance must run with the session paused"): return false

    var zoom_anchor = Vector2(500, 260)
    push_button(MOUSE_BUTTON_WHEEL_UP, zoom_anchor, true)
    await settle()
    if not check(inspector.text == inspection_before and status.text == before,
        "Wheel zoom must preserve station inspection and paused gameplay"): return false
    var zoomed_position = zoom_anchor + (STATION_POSITION - zoom_anchor) * 1.2
    if not await verify_station_hit(tree, zoomed_position, "Wheel zoom"): return false

    var drag_start = Vector2(740, 430)
    var drag_end = Vector2(650, 450)
    await drag_map(drag_start, drag_end)
    if not check(inspector.text == inspection_before and status.text == before,
        "Middle drag must preserve station inspection and paused gameplay"): return false
    if not await verify_station_hit(tree, zoomed_position + drag_end - drag_start, "Middle drag"): return false

    var recenter = main.get_node("Interface/Header/Content/ViewControls/Recenter")
    recenter.grab_focus()
    await press_key(KEY_ENTER)
    if not check(inspector.text == inspection_before and status.text == before,
        "Recenter must preserve station inspection and paused gameplay"): return false
    if not await verify_station_hit(tree, main.get_node("GalaxyMap").size / 2, "Recenter"): return false
    return check(inspector.text == inspection_before and status.text == before,
        "Wheel zoom, middle drag, and Recenter must issue no commands or facts")

func start_preview():
    var main = load("res://Scenes/Main.tscn").instantiate()
    root.add_child(main)
    current_scene = main

    await process_frame
    var onboarding = main.get_node_or_null("AccessibilityOnboarding")
    if onboarding != null and onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await process_frame
    var home = main.get_node("Home/Center/Content")
    home.get_node("Menu/NewGame").emit_signal("pressed")
    var entries = home.get_node("Choices/Entries")
    for index in range(entries.item_count):
        if entries.get_item_text(index) == "Development Visual Preview":
            entries.emit_signal("item_activated", index)
            await settle()
            return main
    check(false, "Home must offer the validated Development Visual Preview")
    return null

func run():
    TranslationServer.set_locale("en")
    var main = await start_preview()
    if main == null: return
    var panel = main.get_node("Interface/CargoPanel")
    var tree = panel.find_child(MAP_TREE_NAME, true, false)
    if not check(tree is Tree and tree.is_visible_in_tree(),
        "The active session must offer a native map inspection tree"): return
    if not check(not tree.accessibility_name.is_empty() and tree.focus_mode != Control.FOCUS_NONE,
        "The native map tree must expose an accessible name and accept keyboard focus"): return
    if not check(root.gui_get_focus_owner() == tree,
        "Opening the active map must place keyboard focus on the semantic tree"): return
    if OS.get_cmdline_user_args().has("--require-native-ax"):
        if not check(AccessibilityServer.is_supported(),
            "This windowed smoke requires the platform accessibility bridge"): return
        print("NATIVE_ACCESSIBILITY_BRIDGE_SUPPORTED")

    var station = find_item(tree.get_root(), STATION_NAME)
    if not check(station != null and station.get_parent() != tree.get_root() and station.is_selectable(0),
        "The observed station must have a selectable native row beneath a group"): return
    var aster = station.get_parent().get_parent()
    if not check(aster != null and aster.get_text(0).contains("Aster") and aster.is_selectable(0),
        "The station's group must belong to the selectable public Aster system"): return

    var content = main.get_node("Interface/StatusPanel/Scroll/Margin/Content")
    var pause = content.get_node("PacingControls/PauseOrResume")
    if pause.text == "Pause":
        pause.emit_signal("pressed")
        await settle()
    var inspector = content.get_node("Inspector")
    var status = content.get_node("Status")
    var view = main.get_node("Interface/Header/Content/View")
    var facts_before = status.text.get_slice("|", status.text.get_slice_count("|") - 1)

    await click_map(Vector2(380, 270))
    if not check(view.text.to_upper().contains("ASTER")
        and selected_text(tree).contains("Aster"), "A visual system click must update the semantic system selection"): return
    await click_map(STATION_POSITION)
    if not check(selected_text(tree).contains(STATION_NAME) and inspector.text.contains(STATION_NAME)
        and inspector.text.contains("current"),
        "A pointer-selected station must synchronize the semantic row and inspector"): return
    if not await verify_camera_controls(main, tree, inspector, status, pause): return

    tree.grab_focus()
    await settle()
    if not check(root.gui_get_focus_owner() == tree, "The native tree must receive keyboard focus"): return
    for direction in [KEY_UP, KEY_DOWN]:
        for _step in range(12):
            if selected_text(tree).contains("Ship"): break
            await press_key(direction)
        if selected_text(tree).contains("Ship"): break
    if not check(selected_text(tree).contains("Ship") and inspector.text.to_lower().contains("no current order"),
        "Arrow navigation must inspect a ship without issuing an order"): return
    if not check(root.gui_get_focus_owner() == tree
        and status.text.get_slice("|", status.text.get_slice_count("|") - 1) == facts_before,
        "Inspection must keep keyboard focus and leave the session's gameplay facts unchanged"): return

    var announcement = panel.find_child("MapAnnouncement", true, false)
    if not check(announcement is Label and announcement.accessibility_live == AccessibilityServer.LIVE_POLITE
        and announcement.text.contains("Ship"),
        "Explicit map selection must be offered through a polite native announcement"): return
    for _step in range(12):
        if selected_text(tree) == "Borealis": break
        await press_key(KEY_DOWN)
    if not check(selected_text(tree) == "Borealis" and view.text.to_upper().contains("BOREALIS")
        and inspector.text.contains("System Borealis") and root.gui_get_focus_owner() == tree
        and status.text.get_slice("|", status.text.get_slice_count("|") - 1) == facts_before,
        "System navigation from entity inspection must preserve tree focus without issuing a command"): return
    print("PASS: semantic map tree, synchronized inspection, paused camera controls, and no gameplay side effects")
    quit(0)
