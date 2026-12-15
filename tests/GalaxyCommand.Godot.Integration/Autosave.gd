# Run in a dedicated GalaxyCommandAutosaveSmoke user directory. Run "exercise"
# with empty storage, then "recover" in a new Godot process using the same directory.
extends SceneTree

const HOME_CONTENT = "Home/Center/Content/"
const VIEW_CONTROLS = "Interface/Header/Content/ViewControls/"
const STATUS_CONTENT = "Interface/StatusPanel/Scroll/Margin/Content/"
const AUTOSAVE_PATH = "user://saves/autosave-01.json"
const AUTOSAVE_BACKUP = "user://saves/autosave-01.backup.json"
const MANUAL_NAME = "Before autosave"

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

func wait_for(condition, seconds):
    var deadline = Time.get_ticks_msec() + int(seconds * 1000)
    while Time.get_ticks_msec() < deadline:
        if condition.call(): return true
        await create_timer(0.05).timeout
    return condition.call()

func start_home():
    var main = load("res://Scenes/Main.tscn").instantiate()
    root.add_child(main)
    current_scene = main

    await process_frame
    var onboarding = main.get_node_or_null("AccessibilityOnboarding")
    if onboarding != null and onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await process_frame
    return main

func continue_button():
    return current_scene.get_node_or_null(HOME_CONTENT + "Menu/Continue")

func configure_autosave(main):
    var settings_button = main.get_node_or_null(HOME_CONTENT + "Menu/AutosaveSettings")
    if not check(settings_button != null and settings_button.is_visible_in_tree(),
        "Home must offer Autosave Settings"): return false
    settings_button.emit_signal("pressed")
    await settle()
    var settings = main.get_node("AutosaveSettings")
    var interval = settings.get_node("Content/Interval")
    var retention = settings.get_node("Content/Retention")
    var enabled = settings.get_node("Content/Enabled")
    if not check(settings.visible and enabled.button_pressed and interval.value == 5 and retention.value == 5,
        "Autosave Settings must start enabled at five minutes and five slots"): return false
    enabled.button_pressed = false
    settings.get_node("Content/Apply").emit_signal("pressed")
    await settle()
    settings_button.emit_signal("pressed")
    await settle()
    if not check(settings.visible and not enabled.button_pressed,
        "Autosave Settings must persist an explicit disabled choice"): return false
    enabled.button_pressed = true
    interval.get_line_edit().text = "1"
    retention.get_line_edit().text = "1"
    settings.get_node("Content/Apply").emit_signal("pressed")
    await settle()
    if not check(not settings.visible, "Applying autosave preferences must return to Home"): return false
    var stored = JSON.parse_string(FileAccess.get_file_as_string("user://preferences/preferences.json"))
    var autosave = stored.get("autosave") if stored is Dictionary else null
    return check(autosave is Dictionary and autosave.get("enabled") == true
        and autosave.get("intervalMinutes") == 1 and autosave.get("retentionCount") == 1,
        "Applying the one-minute, one-slot policy must persist it: " + str(autosave))

func start_new_game(main):
    main.get_node(HOME_CONTENT + "Menu/NewGame").emit_signal("pressed")
    var choices = main.get_node(HOME_CONTENT + "Choices")
    var entries = choices.get_node("Entries")
    for index in range(entries.item_count):
        if entries.get_item_text(index) == "Minimal New Game":
            entries.select(index)
            entries.emit_signal("item_selected", index)
            choices.get_node("Open").emit_signal("pressed")
            await settle()
            return check(main.get_node("Interface").visible, "New Game must start the built-in scenario")
    return check(false, "Home must offer the validated built-in scenario")

func commit_manual_and_leave(main):
    main.get_node(VIEW_CONTROLS + "LeaveGame").emit_signal("pressed")
    await settle()
    main.get_node("ExitSession/Content/SaveAndLeave").emit_signal("pressed")
    await settle()
    main.get_node("SaveGame/Content/Name").text = MANUAL_NAME
    main.get_node("SaveGame/Content/SaveNew").emit_signal("pressed")
    await settle()
    await settle()
    return check(current_scene != null and current_scene.get_node("Home").visible,
        "Saving manually must return Home before the first autosave")

func manual_save_path():
    var directory = DirAccess.open("user://saves")
    if directory == null: return ""
    for file in directory.get_files():
        if file.ends_with(".json") and not file.ends_with(".backup.json") and not file.begins_with("autosave-"):
            var path = "user://saves".path_join(file)
            var data = JSON.parse_string(FileAccess.get_file_as_string(path))
            if data is Dictionary and data.get("displayName") == MANUAL_NAME: return path
    return ""

func verify_continue_opens_session(path):
    var button = continue_button()
    if not check(button != null and button.is_visible_in_tree(),
        "Home must offer Continue from Last Save after a commit"): return false
    var timestamp = current_scene.get_node(HOME_CONTENT + "Menu/ContinueTimestamp")
    if not check(timestamp.is_visible_in_tree() and not timestamp.text.is_empty(),
        "Continue must show the last save's capture timestamp"): return false
    var data = JSON.parse_string(FileAccess.get_file_as_string(path))
    if not check(data is Dictionary, "The expected last save must have readable checkpoint metadata"): return false
    var milliseconds = int(data["checkpoint"]["engine"]["agenda"]["currentTime"])
    var expected_time = "SIM %02d:%02d.%03d" % [floori(milliseconds / 60000.0) % 60,
        floori(milliseconds / 1000.0) % 60, milliseconds % 1000]
    button.emit_signal("pressed")
    var status = current_scene.get_node(STATUS_CONTENT + "Status")
    if not check(status.text.begins_with(expected_time), "Continue must publish the latest checkpoint's simulation time"): return false
    await settle()
    return check(current_scene.get_node("Interface").visible and not current_scene.get_node("Home").visible
        and current_scene.is_processing(), "Continue must restore a fresh active session")

func leave_without_saving():
    current_scene.get_node(VIEW_CONTROLS + "LeaveGame").emit_signal("pressed")
    await settle()
    current_scene.get_node("ExitSession/Content/Discard").emit_signal("pressed")
    await settle()
    await settle()
    return check(current_scene != null and current_scene.get_node("Home").visible and not current_scene.is_processing(),
        "Leaving without saving must stop the live session and return to Home")

func prepare_corrupted_primary():
    var primary = ProjectSettings.globalize_path(AUTOSAVE_PATH)
    var backup = ProjectSettings.globalize_path(AUTOSAVE_BACKUP)
    if not check(DirAccess.copy_absolute(primary, backup) == OK,
        "The isolated fixture must retain a valid backup before corrupting the primary"): return false
    var file = FileAccess.open(AUTOSAVE_PATH, FileAccess.WRITE)
    if not check(file != null, "The isolated primary must be writable for the corruption probe"): return false
    file.store_string("not a save")
    file.close()
    return true

func verify_autosave(manual_path):
    var main = current_scene
    var manual_bytes = FileAccess.get_file_as_bytes(manual_path)
    var pause = main.get_node(STATUS_CONTENT + "PacingControls/PauseOrResume")
    pause.emit_signal("pressed")
    await settle()
    if not check(pause.text == "Resume" and not FileAccess.file_exists(AUTOSAVE_PATH),
        "The continued session must pause before its autosave is due"): return false

    # Use the real one-minute minimum rather than accelerating authoritative time.
    print("Checking the one-minute deadline while paused")
    var wrote_while_paused = await wait_for(func(): return FileAccess.file_exists(AUTOSAVE_PATH), 61.0)
    if not check(not wrote_while_paused and pause.text == "Resume" and current_scene == main,
        "A due autosave must wait while the active session is paused"): return false
    pause.emit_signal("pressed")
    await settle()
    if not check(pause.text == "Pause" and main.is_processing(),
        "Resume must restore running pacing before the due autosave"): return false
    var wrote_after_resume = await wait_for(func(): return FileAccess.file_exists(AUTOSAVE_PATH), 5.0)
    if not check(wrote_after_resume, "Resuming must write the due autosave at a healthy completed boundary"): return false

    var auto_bytes = FileAccess.get_file_as_bytes(AUTOSAVE_PATH)
    var data = JSON.parse_string(FileAccess.get_file_as_string(AUTOSAVE_PATH))
    if not check(data is Dictionary and not str(data.get("capturedAtUtc", "")).is_empty()
        and data.get("displayName") == data.get("capturedAtUtc") and FileAccess.get_file_as_bytes(manual_path) == manual_bytes,
        "Autosave must use the UTC capture name and preserve the manual save"): return false

    main.get_node(VIEW_CONTROLS + "SaveGame").emit_signal("pressed")
    await settle()
    var save_form = main.get_node("SaveGame")
    var slots = save_form.get_node("Content/Slots")
    if not check(slots.item_count == 1 and slots.get_item_text(0) == MANUAL_NAME,
        "Manual overwrite must only list the manual slot"): return false
    save_form.get_node("Content/Cancel").emit_signal("pressed")
    await settle()

    var saves = DirAccess.open("user://saves")
    if not check(saves.create_link(ProjectSettings.globalize_path(AUTOSAVE_PATH),
        ProjectSettings.globalize_path(AUTOSAVE_BACKUP)) == OK,
        "The isolated fixture must be able to block the next autosave publication"): return false
    var notice = main.get_node(STATUS_CONTENT + "AutosaveStatus")
    print("Checking the next autosave with publication blocked")
    var showed_failure = await wait_for(func(): return notice.is_visible_in_tree() and notice.text.begins_with("Autosave failed."), 67.0)
    if not check(showed_failure
        and current_scene == main and main.get_node("Interface").visible and main.is_processing() and pause.text == "Pause"
        and FileAccess.get_file_as_bytes(AUTOSAVE_PATH) == auto_bytes
        and FileAccess.get_file_as_bytes(manual_path) == manual_bytes,
        "A failed autosave must report the failure while healthy play and both saves remain intact"): return false
    if not check(DirAccess.remove_absolute(ProjectSettings.globalize_path(AUTOSAVE_BACKUP)) == OK,
        "The isolated fixture must remove the publication blocker"): return false
    return true

func verify_restart_recovery():
    var main = await start_home()
    var button = continue_button()
    if not check(button != null and button.is_visible_in_tree(),
        "Restart must keep the committed autosave as the Continue target after the primary is corrupted"): return false
    var timestamp = main.get_node(HOME_CONTENT + "Menu/ContinueTimestamp")
    if not check(timestamp.is_visible_in_tree() and not timestamp.text.is_empty(),
        "Restart must retain the recorded timestamp even when the last primary cannot be read"): return false
    button.emit_signal("pressed")
    await settle()
    var failure = main.get_node(HOME_CONTENT + "Failure")
    var try_backup = failure.get_node("TryBackup")
    if not check(failure.visible and try_backup.visible and not main.get_node("Interface").visible and not main.is_processing(),
        "Continue must validate the primary and wait for explicit backup approval"): return false
    try_backup.emit_signal("pressed")
    await settle()
    return check(main.get_node("Interface").visible and main.is_processing()
        and FileAccess.get_file_as_string(AUTOSAVE_PATH) == "not a save",
        "Try Backup must restore a fresh session while preserving the failed primary")

func run():
    TranslationServer.set_locale("en")
    var args = OS.get_cmdline_user_args()
    var actual_user_dir = ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/")
    if not check(args.size() == 2 and actual_user_dir == args[0].simplify_path().trim_suffix("/")
        and actual_user_dir.get_file().begins_with("GalaxyCommandAutosaveSmoke."),
        "Autosave smoke must run in an isolated GalaxyCommandAutosaveSmoke user directory"): return
    if args[1] == "recover":
        if not await verify_restart_recovery(): return
        print("PASS: Continue validates the prior primary after restart and requires explicit backup approval")
        quit(0)
        return

    if not check(args[1] == "exercise" and DirAccess.open("user://saves") == null,
        "The exercise phase must start without a save directory"): return
    var main = await start_home()
    var button = continue_button()
    if not check(button == null or not button.is_visible_in_tree(),
        "Home must hide Continue until the first save"): return
    if not await configure_autosave(main): return
    if not await start_new_game(main): return
    if not await commit_manual_and_leave(main): return
    var manual_path = manual_save_path()
    if not check(not manual_path.is_empty(), "The manual save must exist before testing Continue"): return
    if not await verify_continue_opens_session(manual_path): return
    if not await verify_autosave(manual_path): return
    if not await leave_without_saving(): return
    if not await verify_continue_opens_session(AUTOSAVE_PATH): return
    if not await leave_without_saving(): return
    if not prepare_corrupted_primary(): return

    print("PASS: autosave settings, paused deadline, continued play on write failure, and last-save restore")
    quit(0)
