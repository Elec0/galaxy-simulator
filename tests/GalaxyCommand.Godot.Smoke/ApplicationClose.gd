# Run in windowed Godot with a dedicated GalaxyCommandCloseSmoke.* user data directory.
# Pass its absolute path and a phase after --. Run home, discard, save, and restore in separate processes.
extends SceneTree

const HOME = "Home/Center/Content/"
const STATUS = "Interface/StatusPanel/Scroll/Margin/Content/"
const SAVE_NAME = "Application close smoke"

func _initialize():
    call_deferred("run")

func check(condition, description):
    if not condition:
        push_error(description)
        quit(1)
    return condition

func settle():
    for _frame in range(3):
        await process_frame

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

func request_close():
    # Deliver the same notification Godot propagates for a root-window close.
    root.propagate_notification(Node.NOTIFICATION_WM_CLOSE_REQUEST)
    await settle()

func assert_exits(action, description):
    print("EXPECT EXIT: " + description)
    await activate(action)
    check(false, description + " must exit the process")

func primary_saves():
    var paths: Array[String] = []
    var directory = DirAccess.open("user://saves")
    if directory == null: return paths
    for file in directory.get_files():
        if file.ends_with(".json") and not file.ends_with(".backup.json"):
            paths.append("user://saves".path_join(file))
    return paths

func start_home():
    if not check(change_scene_to_file(ProjectSettings.get_setting("application/run/main_scene")) == OK,
        "The configured application entry must load"): return null
    for _frame in range(12):
        await process_frame
        if current_scene != null and current_scene.has_node("AccessibilityOnboarding"): break
    var main = current_scene
    if not check(main != null and main.has_node("AccessibilityOnboarding"),
        "The configured entry must hand off to Home"): return null
    var onboarding = main.get_node("AccessibilityOnboarding")
    if onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await settle()
    return main

func start_game(main):
    var home = main.get_node(HOME.trim_suffix("/"))
    home.get_node("Menu/NewGame").emit_signal("pressed")
    var entries = home.get_node("Choices/Entries")
    for index in range(entries.item_count):
        if entries.get_item_text(index) == "Minimal New Game":
            entries.emit_signal("item_activated", index)
            await settle()
            return check(main.is_processing() and main.get_node("Interface").visible,
                "The authored game must start before testing application close")
    return check(false, "Home must offer Minimal New Game")

func simulation_time(main):
    return main.get_node(STATUS + "Status").text.get_slice("|", 0)

func verify_initial_close(main):
    var opener = root.gui_get_focus_owner()
    await request_close()
    var leave = main.get_node("ExitSession")
    var cancel = leave.get_node("Content/Cancel")
    var time = simulation_time(main)
    await settle()
    if not check(leave.visible and leave.title == "Quit Galaxy Command" and leave.gui_get_focus_owner() == cancel
        and not main.is_processing() and time == simulation_time(main),
        "A close request must stop at a completed boundary and focus Cancel on the quit confirmation"): return false
    await activate(cancel)
    var pause = main.get_node(STATUS + "PacingControls/PauseOrResume")
    if not check(not leave.visible and main.is_processing() and main.get_node("Interface").visible
        and not main.get_node("Home").visible and pause.text == "Resume" and time == simulation_time(main)
        and root.gui_get_focus_owner() == opener and primary_saves().is_empty(),
        "Cancel must preserve the same paused session, restore focus, and write no save"): return false
    print("PASS: Cancelling application close preserves the paused session")
    await request_close()
    return check(leave.visible and leave.title == "Quit Galaxy Command",
        "Close after cancelling must offer the quit confirmation again")

func save_and_exit(main, leave):
    await activate(leave.get_node("Content/SaveAndLeave"))
    var save = main.get_node("SaveGame")
    if not check(save.visible and not leave.visible and not main.is_processing(),
        "Saving from the quit confirmation must open the normal paused manual-save form"): return
    var name_input = save.get_node("Content/Name")
    name_input.text = SAVE_NAME
    var save_button = save.get_node("Content/SaveNew")

    var blocker = FileAccess.open("user://saves", FileAccess.WRITE)
    if not check(blocker != null, "The test must be able to block the new save directory"): return
    blocker.close()
    await activate(save_button)
    if not check(save.visible and main.get_node("Interface").visible and not main.is_processing()
        and save.get_node("Content/Status").text.contains("couldn't save your progress")
        and name_input.text == SAVE_NAME and primary_saves().is_empty(),
        "A failed write must keep the paused session, entered name, and retryable save form"): return
    if not check(DirAccess.remove_absolute("user://saves") == OK,
        "The test must be able to remove the save directory blocker"): return
    print("PASS: Failed Save and Leave preserves the paused session and retry")
    await assert_exits(save_button, "Save and Leave after a successful write")

func restore_and_exit(main):
    var saves = primary_saves()
    if not check(saves.size() == 1, "Save and Leave must publish exactly one primary before exiting"): return
    var document = JSON.parse_string(FileAccess.get_file_as_string(saves[0]))
    if not check(document is Dictionary and document.get("displayName") == SAVE_NAME,
        "The committed primary must carry the chosen name"): return
    var continue_button = main.get_node(HOME + "Menu/Continue")
    if not check(continue_button.visible, "The next launch must discover the committed save"): return
    await activate(continue_button)
    if not check(main.is_processing() and main.get_node("Interface").visible
        and not main.get_node("Home").visible, "Continue must restore the save from the previous process"): return
    print("PASS: Continue restores the save committed on application close")
    var leave = main.get_node("ExitSession")
    await request_close()
    if not check(leave.visible, "The restored session must support application close"): return
    await assert_exits(leave.get_node("Content/Discard"), "Discarding the restored session")

func run():
    var args = OS.get_cmdline_user_args()
    var storage = ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/")
    if not check(args.size() == 2 and args[0].simplify_path().trim_suffix("/") == storage
        and storage.get_file().begins_with("GalaxyCommandCloseSmoke."), "Run against isolated close-smoke storage"): return
    var phase = args[1]
    if not check(phase in ["discard", "save", "restore", "home"], "Unknown application-close phase"): return
    if phase in ["discard", "save"] and not check(primary_saves().is_empty(),
        "The discard phase must not leave a save behind"): return
    var main = await start_home()
    if main == null: return
    if phase == "home":
        print("EXPECT EXIT: Closing from Home")
        await request_close()
        check(false, "Closing from Home must exit without a session confirmation")
        return
    if phase == "restore":
        await restore_and_exit(main)
        return
    if not await start_game(main) or not await verify_initial_close(main): return
    var leave = main.get_node("ExitSession")
    if phase == "discard":
        await assert_exits(leave.get_node("Content/Discard"), "Leave without saving")
    else:
        await save_and_exit(main, leave)
