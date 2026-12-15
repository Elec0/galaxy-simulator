# Run against an empty, isolated Godot user data directory passed after --.
extends SceneTree

const VIEW_CONTROLS = "Interface/Header/Content/ViewControls/"
const STATUS_CONTENT = "Interface/StatusPanel/Scroll/Margin/Content/"
const HOME_CONTENT = "Home/Center/Content/"
const EXPLICIT_NAME = "Manual Smoke / α"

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

func open_entry(choices, index):
    var entries = choices.get_node("Entries")
    entries.select(index)
    entries.emit_signal("item_selected", index)
    choices.get_node("Open").emit_signal("pressed")

func find_entry(entries, text):
    for index in range(entries.item_count):
        if entries.get_item_text(index) == text:
            return index
    return -1

func primary_saves():
    var files: Array[String] = []
    var directory = DirAccess.open("user://saves")
    if directory == null: return files
    for filename in directory.get_files():
        if filename.ends_with(".json") and not filename.ends_with(".backup.json"):
            files.append("user://saves".path_join(filename))
    return files

func cancel_leave(main, leave_button):
    leave_button.emit_signal("pressed")
    await settle()
    var leave = main.get_node_or_null("ExitSession")
    if not check(leave != null and leave.visible, "Leave Game must show a confirmation at the completed boundary"): return false
    leave.get_node("Content/Cancel").emit_signal("pressed")
    await settle()
    var status = main.get_node(STATUS_CONTENT + "Status")
    var captured_time = status.text.get_slice("|", 0)
    await settle()
    return check(not leave.visible and main.get_node("Interface").visible
        and main.get_node(STATUS_CONTENT + "PacingControls/PauseOrResume").text == "Resume"
        and status.text.get_slice("|", 0) == captured_time,
        "Cancelling Leave Game must retain the active session in a stable paused state")

func verify_unnamed_save(main, save_button):
    save_button.emit_signal("pressed")
    await settle()
    var save = main.get_node_or_null("SaveGame")
    if not check(save != null and save.visible, "Save Game must show the manual save form"): return ""
    var name_input = save.get_node("Content/Name")
    name_input.text = ""
    save.get_node("Content/SaveNew").emit_signal("pressed")
    await settle()
    var files = primary_saves()
    if not check(files.size() == 1, "The unnamed manual save must create one primary file"): return ""
    var saved = JSON.parse_string(FileAccess.get_file_as_string(files[0]))
    if not check(saved is Dictionary and not str(saved.get("capturedAtUtc", "")).is_empty()
        and saved.get("displayName") == saved.get("capturedAtUtc"),
        "A blank name must use the stored UTC capture timestamp"): return ""
    if not check(main.get_node("Interface").visible and not main.get_node("Home").visible,
        "Saving without leaving must retain the live session"): return ""
    return saved["displayName"]

func verify_overwrite_confirmation(main, save_button, default_name):
    var original_path = primary_saves()[0]
    var original = FileAccess.get_file_as_string(original_path)
    save_button.emit_signal("pressed")
    await settle()
    var save = main.get_node("SaveGame")
    var slots = save.get_node("Content/Slots")
    var index = find_entry(slots, default_name)
    if not check(save.visible and index >= 0, "Manual Save must offer the existing timestamp-named slot"): return false
    slots.select(index)
    slots.emit_signal("item_selected", index)
    save.get_node("Content/Overwrite").emit_signal("pressed")
    await settle()
    var confirm = main.get_node_or_null("ConfirmOverwrite")
    if not check(confirm != null and confirm.visible and FileAccess.get_file_as_string(original_path) == original,
        "Choosing a slot to overwrite must wait for explicit confirmation"): return false
    var names_target = false
    for label in confirm.find_children("*", "Label", true, false):
        if label.text.contains(default_name):
            names_target = true
            break
    if not check(names_target, "Overwrite confirmation must name the existing save"): return false
    var cancel = confirm.get_node("Content/Cancel")
    if not check(confirm.gui_get_focus_owner() == cancel, "Cancel must be the safe overwrite default"): return false
    cancel.emit_signal("pressed")
    await settle()
    if not check(not confirm.visible and FileAccess.get_file_as_string(original_path) == original,
        "Cancelling an overwrite must preserve the primary byte-for-byte"): return false
    if save.visible:
        save.get_node("Content/Cancel").emit_signal("pressed")
        await settle()
    return true

func open_save_and_leave(main, leave_button):
    leave_button.emit_signal("pressed")
    await settle()
    var leave = main.get_node("ExitSession")
    if not check(leave.visible, "Leave Game must show confirmation after a manual save"): return null
    leave.get_node("Content/SaveAndLeave").emit_signal("pressed")
    await settle()
    var save = main.get_node("SaveGame")
    if not check(save.visible, "Save and Leave must open the manual save form"): return null
    return save

func cancel_save_and_leave(main, leave_button):
    var save = await open_save_and_leave(main, leave_button)
    if save == null: return false
    save.get_node("Content/Cancel").emit_signal("pressed")
    await settle()
    return check(not save.visible and main.get_node("Interface").visible
        and main.get_node(STATUS_CONTENT + "PacingControls/PauseOrResume").text == "Resume"
        and primary_saves().size() == 1, "Cancelling Save and Leave must keep the current session paused without writing")

func verify_save_and_leave(main, leave_button):
    var save = await open_save_and_leave(main, leave_button)
    if save == null: return false
    var name_input = save.get_node("Content/Name")
    name_input.text = "x".repeat(65537)
    save.get_node("Content/SaveNew").emit_signal("pressed")
    await settle()
    if not check(current_scene == main and save.visible and main.get_node("Interface").visible
        and main.get_node(STATUS_CONTENT + "PacingControls/PauseOrResume").text == "Resume"
        and save.get_node("Content/Status").text.contains("invalid or too long") and primary_saves().size() == 1,
        "A failed Save and Leave must keep the session paused and allow correction without writing"): return false
    name_input.text = EXPLICIT_NAME
    save.get_node("Content/SaveNew").emit_signal("pressed")
    await settle()
    await settle()
    if not check(current_scene != null, "Saving and leaving must retain an application scene"): return false
    return check(current_scene.get_node("Home").visible
        and not current_scene.get_node("Interface").visible and not current_scene.is_processing()
        and primary_saves().size() == 2,
        "A successful Save and Leave must create a second primary and return to Home without a live session")

func verify_load_back(default_name):
    var home = current_scene.get_node(HOME_CONTENT.trim_suffix("/"))
    home.get_node("Menu/LoadGame").emit_signal("pressed")
    var choices = home.get_node("Choices")
    var entries = choices.get_node("Entries")
    var named_index = find_entry(entries, EXPLICIT_NAME)
    if not check(find_entry(entries, default_name) >= 0 and named_index >= 0,
        "Load Game must discover both the timestamp name and the exact supplied name"): return false
    open_entry(choices, named_index)
    await settle()
    return check(current_scene.get_node("Interface").visible and not current_scene.get_node("Home").visible
        and current_scene.is_processing(), "The named save must restore through Load Game")

func verify_discard():
    var main = current_scene
    var leave_button = main.get_node(VIEW_CONTROLS + "LeaveGame")
    leave_button.emit_signal("pressed")
    await settle()
    var leave = main.get_node("ExitSession")
    if not check(leave.visible, "A restored session must still offer Leave Game"): return false
    leave.get_node("Content/Discard").emit_signal("pressed")
    await settle()
    await settle()
    return check(current_scene != null and current_scene.get_node("Home").visible
        and not current_scene.is_processing() and primary_saves().size() == 2,
        "Leaving without saving must return Home without creating another save")

func verify_stale_overwrite(default_name):
    if not await verify_load_back(default_name): return false
    var main = current_scene
    await create_timer(0.1).timeout
    main.get_node(VIEW_CONTROLS + "SaveGame").emit_signal("pressed")
    await settle()
    var status = main.get_node(STATUS_CONTENT + "Status")
    var current_time = status.text.get_slice("|", 0)
    var save = main.get_node("SaveGame")
    var slots = save.get_node("Content/Slots")
    var index = find_entry(slots, default_name)
    if not check(index >= 0, "The original unnamed save must still be available to overwrite"): return false
    slots.select(index)
    slots.emit_signal("item_selected", index)
    var name_input = save.get_node("Content/Name")
    var draft = "Uncommitted draft"
    name_input.text = draft
    save.get_node("Content/Overwrite").emit_signal("pressed")
    await settle()
    var confirm = main.get_node("ConfirmOverwrite")
    if not check(confirm.visible, "The selected save must wait for overwrite confirmation"): return false

    var edited_path = ""
    var edited_bytes = ""
    for path in primary_saves():
        var source = FileAccess.get_file_as_string(path)
        var saved = JSON.parse_string(source)
        if saved is Dictionary and saved.get("displayName") == default_name:
            # Edit only the value so Godot's JSON number representation cannot affect the fixture.
            var old_name = JSON.stringify(default_name)
            var name_offset = source.find(old_name, source.find("\"displayName\""))
            if not check(name_offset >= 0, "The fixture must contain the existing display-name value"): return false
            edited_path = path
            edited_bytes = source.substr(0, name_offset) + JSON.stringify("Changed outside the game") + source.substr(name_offset + old_name.length())
            break
    if not check(not edited_path.is_empty(), "The test must find the primary selected for external editing"): return false
    var file = FileAccess.open(edited_path, FileAccess.WRITE)
    if not check(file != null, "The isolated fixture must be writable for the external-change probe"): return false
    file.store_string(edited_bytes)
    file.close()

    confirm.get_node("Content/Overwrite").emit_signal("pressed")
    await settle()
    var conflict = main.get_node_or_null("SaveConflict")
    if not check(conflict != null and conflict.visible and FileAccess.get_file_as_string(edited_path) == edited_bytes
        and main.get_node("Interface").visible,
        "Overwrite confirmation for an older revision must show the conflict and preserve the edited primary and active session"): return false
    conflict.get_node("Content/Reload").emit_signal("pressed")
    await settle()
    var refreshed_index = find_entry(slots, "Changed outside the game")
    if not check(not conflict.visible and save.visible and current_scene == main and main.get_node("Interface").visible
        and status.text.get_slice("|", 0) == current_time and refreshed_index >= 0 and name_input.text == draft
        and FileAccess.get_file_as_string(edited_path) == edited_bytes,
        "Reloading the save list must show the edit and keep the current session, name draft, and file bytes"): return false
    slots.select(refreshed_index)
    slots.emit_signal("item_selected", refreshed_index)
    if not check(name_input.text == draft, "Reselecting the refreshed slot must keep the entered name"): return false
    save.get_node("Content/Overwrite").emit_signal("pressed")
    await settle()
    if not check(confirm.visible, "The refreshed slot must still require explicit overwrite confirmation"): return false
    confirm.get_node("Content/Overwrite").emit_signal("pressed")
    await settle()
    var replacement = JSON.parse_string(FileAccess.get_file_as_string(edited_path))
    var backup_path = edited_path.trim_suffix(".json") + ".backup.json"
    return check(current_scene == main and not save.visible and not confirm.visible
        and replacement is Dictionary and replacement.get("displayName") == draft
        and FileAccess.get_file_as_string(backup_path) == edited_bytes,
        "A confirmed overwrite must write the retained name and keep the edited revision as the backup")

func run():
    TranslationServer.set_locale("en")
    var args = OS.get_cmdline_user_args()
    var actual_user_dir = ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/")
    if not check(args.size() == 1 and actual_user_dir == args[0].simplify_path().trim_suffix("/")
        and actual_user_dir.get_file().begins_with("GalaxyCommandManualSmoke."),
        "The manual save smoke must run in a dedicated GalaxyCommandManualSmoke user directory"): return
    if not check(primary_saves().is_empty(), "The isolated user directory must start without saves"): return

    var scene = load("res://Scenes/Main.tscn")
    var main = scene.instantiate()
    root.add_child(main)
    current_scene = main

    await process_frame
    var onboarding = main.get_node_or_null("AccessibilityOnboarding")
    if onboarding != null and onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await process_frame
    var home = main.get_node(HOME_CONTENT.trim_suffix("/"))
    home.get_node("Menu/NewGame").emit_signal("pressed")
    var choices = home.get_node("Choices")
    var scenario = find_entry(choices.get_node("Entries"), "Minimal New Game")
    if not check(scenario >= 0, "Home must offer the validated built-in scenario"): return
    open_entry(choices, scenario)
    await settle()

    var save_button = main.get_node_or_null(VIEW_CONTROLS + "SaveGame")
    var leave_button = main.get_node_or_null(VIEW_CONTROLS + "LeaveGame")
    if not check(save_button != null and leave_button != null,
        "The active session must expose Save Game and Leave Game"): return
    if not await cancel_leave(main, leave_button): return
    var default_name = await verify_unnamed_save(main, save_button)
    if default_name.is_empty(): return
    if not await verify_overwrite_confirmation(main, save_button, default_name): return
    if not await cancel_save_and_leave(main, leave_button): return
    if not await verify_save_and_leave(main, leave_button): return
    if not await verify_load_back(default_name): return
    if not await verify_discard(): return
    if not await verify_stale_overwrite(default_name): return

    print("PASS: manual names, safe and stale overwrite guards, leave cancellation and discard, Save and Leave, and named restore")
    quit(0)
