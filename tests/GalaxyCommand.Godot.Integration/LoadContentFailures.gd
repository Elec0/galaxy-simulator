# Run the built project from a disposable copy named GalaxyCommandLoadFailureSmokeProject.*.
# Use custom user data named GalaxyCommandLoadFailureSmoke.* and pass its absolute path after --.
extends SceneTree

const HOME = "Home/Center/Content"
const HEADER = "Interface/Header/Content/ViewControls"
const PREVIEW = "galaxy-command.preview"
const CORE = "galaxy-command.core"
const PREVIEW_SAVE = "Preview recovery smoke"
const CORE_SAVE = "Core recovery smoke"
const INVALID_CONTENT = "{load-diagnostics-private-fixture"

func _initialize():
    call_deferred("run")

func check(condition, description):
    if condition: return true
    push_error(description)
    quit(1)
    return false

func settle():
    for _frame in range(3):
        await process_frame

func activate(button):
    button.grab_focus()
    await settle()
    var event = InputEventKey.new()
    event.keycode = KEY_ENTER
    event.pressed = true
    root.push_input(event, true)
    var released = event.duplicate()
    released.pressed = false
    root.push_input(released, true)
    await settle()

func start_home():
    var main = load("res://Scenes/Main.tscn").instantiate()
    root.add_child(main)
    current_scene = main
    await settle()
    var onboarding = main.get_node("AccessibilityOnboarding")
    if onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await settle()
    return main

func find_entry(entries, text):
    for index in range(entries.item_count):
        if entries.get_item_text(index) == text: return index
    return -1

func choose(home, menu, item):
    home.get_node("Menu/" + menu).emit_signal("pressed")
    return choose_entry(home, item)

func choose_entry(home, item):
    var choices = home.get_node("Choices")
    var entries = choices.get_node("Entries")
    var index = find_entry(entries, item)
    if not check(index >= 0, "The named entry must remain available: " + item): return false
    entries.select(index)
    entries.emit_signal("item_selected", index)
    choices.get_node("Open").emit_signal("pressed")
    return true

func session_is_active(main):
    return main.get_node("Interface").visible and main.get_node("GalaxyMap").visible and main.is_processing()

func find_save(name):
    var saves = DirAccess.open("user://saves")
    if saves == null: return ""
    for file in saves.get_files():
        if not file.ends_with(".json") or file.ends_with(".backup.json"): continue
        var path = "user://saves".path_join(file)
        var document = JSON.parse_string(FileAccess.get_file_as_string(path))
        if document is Dictionary and document.get("displayName") == name: return path
    return ""

func create_save(scenario_name, save_name):
    var main = await start_home()
    if not choose(main.get_node(HOME), "NewGame", scenario_name): return ""
    await settle()
    if not check(session_is_active(main), "The fixture must start through the New Game menu"): return ""
    main.get_node(HEADER + "/SaveGame").emit_signal("pressed")
    await settle()
    var save = main.get_node("SaveGame/Content")
    save.get_node("Name").text = save_name
    save.get_node("SaveNew").emit_signal("pressed")
    await settle()
    var path = find_save(save_name)
    if not check(not path.is_empty(), "The fixture must be a real game save"): return ""
    main.queue_free()
    await settle()
    return path

func check_failure(main, save_name, package_id, guidance, backup_failure, backup_exists):
    var home = main.get_node(HOME)
    var failure = home.get_node("Failure")
    var reason = failure.get_node("Message").text
    var expected_title = "Couldn't load backup" if backup_failure else "Couldn't load save"
    return check(failure.visible and not session_is_active(main)
        and not main.get_node("Interface").visible and not main.get_node("GalaxyMap").visible
        and not main.is_processing(), "A rejected content package must not publish a session") \
        and check(home.get_node("Title").text == expected_title,
            "The heading must identify the failed save selection") \
        and check(reason.contains(save_name) and reason.contains(package_id)
            and reason.to_lower().contains(guidance.to_lower()),
            "The player must see the save, package, and specific remedy: " + reason) \
        and check(not reason.contains(ProjectSettings.globalize_path("res://"))
            and not reason.contains(INVALID_CONTENT.trim_prefix("{")),
            "The recovery message must omit machine paths and raw content") \
        and check(failure.get_node("Retry").visible and failure.get_node("Retry").text == "Retry load"
            and failure.get_node("Back").visible and failure.get_node("Back").text == "Back to saves"
            and failure.get_node("TryBackup").visible == (backup_exists and not backup_failure),
            "Retry, Back to saves, and explicit backup must follow the selected attempt")

func write_file(path, bytes):
    var file = FileAccess.open(path, FileAccess.WRITE)
    if not check(file != null, "Could not write isolated fixture " + path): return false
    file.store_buffer(bytes)
    file.close()
    return true

func check_untouched(path, bytes):
    return check(FileAccess.get_file_as_bytes(path) == bytes,
        "Failed content admission must preserve this save byte for byte: " + path)

func verify_failure(save_name, package_id, guidance, primary, primary_bytes,
        content_path, restore_bytes, backup = "", backup_bytes = PackedByteArray()):
    var main = await start_home()
    if not choose(main.get_node(HOME), "LoadGame", save_name): return false
    await settle()
    var has_backup = not backup.is_empty()
    if not check_failure(main, save_name, package_id, guidance, false, has_backup): return false
    var failure = main.get_node(HOME + "/Failure")
    if has_backup:
        await activate(failure.get_node("TryBackup"))
        if not check_failure(main, save_name, package_id, guidance, true, true): return false
        if not check_untouched(backup, backup_bytes): return false
    else:
        failure.get_node("Back").emit_signal("pressed")
        await settle()
        if not check(main.get_node(HOME + "/Choices").visible and not session_is_active(main),
            "Back to saves must leave the player in the save list"): return false
        if not choose_entry(main.get_node(HOME), save_name): return false
        await settle()
        if not check_failure(main, save_name, package_id, guidance, false, false): return false
    if not check_untouched(primary, primary_bytes): return false
    if restore_bytes.is_empty():
        if not check(DirAccess.rename_absolute(content_path + ".unavailable", content_path) == OK,
            "Restoring the package directory must succeed"): return false
    elif not write_file(content_path, restore_bytes):
        return false
    var expected_primary = primary_bytes
    if has_backup:
        # A broken primary proves that Retry remains on the chosen backup.
        expected_primary = "{".to_utf8_buffer()
        if not write_file(primary, expected_primary): return false
    await activate(failure.get_node("Retry"))
    if not check(session_is_active(main), "Retry must re-read repaired content and restore the selected file"): return false
    if not check_untouched(primary, expected_primary): return false
    if has_backup:
        if not check_untouched(backup, backup_bytes): return false
        if not write_file(primary, primary_bytes): return false
    main.queue_free()
    await settle()
    print("PASS: " + guidance)
    return true

func run():
    var args = OS.get_cmdline_user_args()
    var storage = ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/")
    var project = ProjectSettings.globalize_path("res://").simplify_path().trim_suffix("/")
    if not check(args.size() == 1 and storage == args[0].simplify_path().trim_suffix("/")
        and storage.get_file().begins_with("GalaxyCommandLoadFailureSmoke.")
        and project.get_file().begins_with("GalaxyCommandLoadFailureSmokeProject."),
        "Use isolated project output and user storage before mutating package fixtures"): return

    var preview_save = await create_save("Development Visual Preview", PREVIEW_SAVE)
    if preview_save.is_empty(): return
    var core_save = await create_save("Minimal New Game", CORE_SAVE)
    if core_save.is_empty(): return
    var preview_bytes = FileAccess.get_file_as_bytes(preview_save)
    var core_bytes = FileAccess.get_file_as_bytes(core_save)
    var backup = preview_save.trim_suffix(".json") + ".backup.json"

    var output_path = project.path_join(".godot/mono/temp/bin/Debug")
    var preview_package = output_path.path_join("DevelopmentContent").path_join(PREVIEW)
    if not check(DirAccess.rename_absolute(preview_package, preview_package + ".unavailable") == OK,
        "The temporary preview package must be removable"): return
    if not await verify_failure(PREVIEW_SAVE, PREVIEW, "Restore that content", preview_save,
        preview_bytes, preview_package, PackedByteArray()): return
    if not write_file(backup, preview_bytes): return

    var preview_definitions = preview_package.path_join("definitions.json")
    var original_preview = FileAccess.get_file_as_bytes(preview_definitions)
    var compatible_text = original_preview.get_string_from_utf8()
    var incompatible_text = compatible_text.replace('"sensorRadiusMeters": 10000', '"sensorRadiusMeters": 10001')
    if not check(compatible_text != incompatible_text, "The fixture must change a used gameplay definition"): return
    if not write_file(preview_definitions, incompatible_text.to_utf8_buffer()): return
    if not await verify_failure(PREVIEW_SAVE, PREVIEW, "Restore compatible content", preview_save,
        preview_bytes, preview_definitions, original_preview, backup, preview_bytes): return

    if not write_file(preview_definitions, INVALID_CONTENT.to_utf8_buffer()): return
    if not await verify_failure(PREVIEW_SAVE, PREVIEW, "reinstall the affected add-on", preview_save,
        preview_bytes, preview_definitions, original_preview, backup, preview_bytes): return

    var core_package = output_path.path_join("BuiltInContent").path_join(CORE)
    if not check(DirAccess.rename_absolute(core_package, core_package + ".unavailable") == OK,
        "The temporary built-in package must be removable"): return
    if not await verify_failure(CORE_SAVE, CORE, "Restore that content", core_save,
        core_bytes, core_package, PackedByteArray()): return
    var core_definitions = core_package.path_join("definitions.json")
    var original_core = FileAccess.get_file_as_bytes(core_definitions)
    if not write_file(core_definitions, INVALID_CONTENT.to_utf8_buffer()): return
    if not await verify_failure(CORE_SAVE, CORE, "Repair the game installation", core_save,
        core_bytes, core_definitions, original_core): return

    var preview_scenario = preview_package.path_join("visual-preview.json")
    var original_scenario = FileAccess.get_file_as_bytes(preview_scenario)
    if not write_file(preview_scenario, INVALID_CONTENT.to_utf8_buffer()): return
    if not await verify_failure(PREVIEW_SAVE, PREVIEW, "Check the installed copy", preview_save,
        preview_bytes, preview_scenario, original_scenario, backup, preview_bytes): return

    print("PASS: specific and fallback content diagnostics and repaired retries")
    quit(0)
