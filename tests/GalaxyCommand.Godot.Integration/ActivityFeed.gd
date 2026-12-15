# Run windowed against a copied project with an isolated user directory.
extends SceneTree

const VIEW_CONTROLS = "Interface/Header/Content/ViewControls/"
const STATUS_CONTENT = "Interface/StatusPanel/Scroll/Margin/Content/"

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

func settle_move_burst(main, timeout_msec):
    await settle()
    var planning = main.find_child("OrderPlanningStatus", true, false)
    var deadline = Time.get_ticks_msec() + timeout_msec
    while planning.is_visible_in_tree() and Time.get_ticks_msec() < deadline:
        await process_frame
    return check(not planning.is_visible_in_tree(), "The activity moves must finish planning")

func pointer(position, button):
    var event = InputEventMouseButton.new()
    event.position = position
    event.global_position = position
    event.button_index = button
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)

func activate(control):
    control.grab_focus()
    await settle()
    var event = InputEventKey.new()
    event.keycode = KEY_ENTER
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)
    await settle()

func save_and_reload(main):
    main.get_node(VIEW_CONTROLS + "LeaveGame").emit_signal("pressed")
    await settle()
    main.get_node("ExitSession/Content/SaveAndLeave").emit_signal("pressed")
    await settle()
    var save = main.get_node("SaveGame/Content")
    save.get_node("Name").text = "Activity history"
    save.get_node("SaveNew").emit_signal("pressed")
    await settle()
    await settle()
    var home = current_scene.get_node("Home/Center/Content")
    if not check(home.is_visible_in_tree(), "Saving and leaving must return to Home"): return null
    var continue_button = home.get_node("Menu/Continue")
    if not check(continue_button.visible, "Home must expose the saved activity fixture"): return null
    continue_button.emit_signal("pressed")
    await settle()
    return current_scene

func run():
    var args = OS.get_cmdline_user_args()
    var storage = ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/")
    if not check(args.size() == 1 and storage == args[0]
        and storage.get_file().begins_with("GalaxyCommandActivitySmoke."),
        "Use a dedicated GalaxyCommandActivitySmoke user directory"): return

    var main = load("res://Scenes/Main.tscn").instantiate()
    root.add_child(main)
    current_scene = main
    await settle()
    var onboarding = main.get_node("AccessibilityOnboarding")
    if onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await settle()

    var home = main.get_node("Home/Center/Content")
    home.get_node("Menu/NewGame").emit_signal("pressed")
    var scenarios = home.get_node("Choices/Entries")
    var preview = -1
    for index in range(scenarios.item_count):
        if scenarios.get_item_text(index) == "Development Visual Preview":
            preview = index
            break
    if not check(preview >= 0, "The validated development preview must be selectable"): return
    scenarios.emit_signal("item_activated", preview)
    await settle()

    var button = main.get_node_or_null(VIEW_CONTROLS + "ActivityFeed")
    if not check(button is Button and button.text == "Activity",
        "The session must expose a native Activity control before any event arrives"): return
    var records = main.get_node(STATUS_CONTENT + "ActivityRecords")
    if not check(not records.visible, "The new session must start without activity records"): return
    var pause = main.get_node(STATUS_CONTENT + "PacingControls/PauseOrResume")
    if pause.text == "Pause":
        pause.emit_signal("pressed")
        await settle()

    pointer(Vector2(380, 270), MOUSE_BUTTON_LEFT)
    await settle()
    pointer(Vector2(540, 400), MOUSE_BUTTON_LEFT)
    await settle()
    var focus_before = root.gui_get_focus_owner()
    pointer(Vector2(700, 430), MOUSE_BUTTON_RIGHT)
    if not await settle_move_burst(main, 15000): return
    if not check(button.text == "Activity (new)" and records.visible and records.item_count > 0
        and root.gui_get_focus_owner() == focus_before and pause.text == "Resume",
        "A disclosed command must mark Activity unread without changing focus or pacing"): return
    var command_visible = false
    for index in range(records.item_count):
        if records.get_item_text(index).contains("ship.move accepted"): command_visible = true
    if not check(command_visible, "Activity must show the disclosed command result"): return

    await activate(button)
    if not check(button.text == "Activity" and root.gui_get_focus_owner() == records and pause.text == "Resume",
        "Enter must acknowledge and focus the inline activity list without resuming the game"): return
    await settle()
    if not check(button.text == "Activity", "Refreshing the same cursor must keep Activity read"): return

    for index in range(40):
        pointer(Vector2(700 + index % 2 * 10, 430), MOUSE_BUTTON_RIGHT)
        if not await settle_move_burst(main, 15000): return
    if not check(button.text == "Activity (new)" and records.item_count == 32,
        "Later activity must rearm the indicator and stay within client retention"): return

    # More commands than the source journal retains, submitted before the
    # next read, exercise a real cursor gap through the normal command path.
    for index in range(1040):
        pointer(Vector2(700 + index % 2 * 10, 430), MOUSE_BUTTON_RIGHT)
    if not await settle_move_burst(main, 120000): return
    var message = main.get_node(STATUS_CONTENT + "Activity")
    if not check(message.visible and message.text.contains("Earlier retained facts are unavailable")
        and records.item_count == 32, "A source gap must keep its warning alongside newer retained records"): return
    for _page in range(20): await process_frame
    await activate(button)
    if not check(button.text == "Activity" and message.visible,
        "Reviewing new records must not dismiss the history gap warning"): return

    var restored = await save_and_reload(main)
    if restored == null: return
    for _page in range(20): await process_frame
    button = restored.get_node(VIEW_CONTROLS + "ActivityFeed")
    records = restored.get_node(STATUS_CONTENT + "ActivityRecords")
    message = restored.get_node(STATUS_CONTENT + "Activity")
    if not check(button.text == "Activity" and records.item_count == 32 and message.visible,
        "Restored history must remain reviewable without replaying unread state"): return
    print("PASS: unread indicator, keyboard acknowledgment, bounded activity, gap recovery, and restore")
    quit(0)
