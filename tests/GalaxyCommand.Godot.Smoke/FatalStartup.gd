# Run windowed from a disposable GalaxyCommandFatalStartupProject.* copy.
# Pass its isolated user data path and "retry" or "quit" after --.
extends SceneTree

const SHELL = "res://Scenes/Main.tscn"
const HOME = "Home/Center/Content"

func _initialize():
    call_deferred("run")

func check(condition, description):
    if condition: return true
    push_error(description)
    quit(1)
    return false

func settle():
    for _frame in range(8):
        await process_frame

func enter(control):
    control.grab_focus()
    await process_frame
    var input_event = InputEventKey.new()
    input_event.keycode = KEY_ENTER
    input_event.pressed = true
    root.push_input(input_event, true)
    input_event = input_event.duplicate()
    input_event.pressed = false
    root.push_input(input_event, true)
    await settle()

func write_file(path, data):
    var file = FileAccess.open(path, FileAccess.WRITE)
    if not check(file != null, "The disposable project fixture must be writable"): return false
    file.store_buffer(data)
    file.close()
    return true

func launch():
    change_scene_to_file(ProjectSettings.get_setting("application/run/main_scene"))
    await settle()

func failure_surface():
    if not check(current_scene != null, "Fatal startup must keep a recovery scene available"): return null
    var retry = current_scene.find_child("RetryStartup", true, false)
    var quit_button = current_scene.find_child("QuitStartup", true, false)
    if not check(retry is Button and retry.is_visible_in_tree()
        and retry.text == "Retry startup" and quit_button is Button
        and quit_button.is_visible_in_tree() and quit_button.text == "Quit",
        "Fatal startup must offer Retry startup and Quit"): return null
    var actions = current_scene.find_children("*", "BaseButton", true, false)
    if not check(actions.size() == 2 and root.gui_get_focus_owner() == retry,
        "Startup failure must focus Retry and expose only the two recovery actions"): return null
    if not check(root.find_child("Interface", true, false) == null
        and root.find_child("GalaxyMap", true, false) == null,
        "Fatal startup must hold no partial session or map"): return null
    return retry

func verify_failed_new_game():
    var main = current_scene
    var home = main.get_node(HOME)
    home.get_node("Menu/NewGame").emit_signal("pressed")
    await settle()
    var choices = home.get_node("Choices")
    var entries = choices.get_node("Entries")
    var index = -1
    for i in range(entries.item_count):
        if entries.get_item_text(i) == "Minimal New Game":
            index = i
            break
    if not check(index >= 0, "Retry must return to usable Home and list the built-in scenario"): return false
    var pacing = ProjectSettings.globalize_path("res://pacing-speeds.txt")
    if not check(DirAccess.rename_absolute(pacing, pacing + ".unavailable") == OK,
        "The test must be able to remove pacing data after New Game choices load"): return false
    entries.emit_signal("item_activated", index)
    await settle()
    if not check(DirAccess.rename_absolute(pacing + ".unavailable", pacing) == OK,
        "The fixture must restore pacing data"): return false
    if not check(home.get_node("Failure").visible and not main.is_processing()
        and not main.get_node("Interface").visible and not main.get_node("GalaxyMap").visible,
        "Failed New Game admission must offer recovery without publishing a session"): return false
    home.get_node("Failure/Retry").emit_signal("pressed")
    await settle()
    if home.get_node("Choices").visible:
        entries.emit_signal("item_activated", index)
        await settle()
    if not check(main.is_processing() and main.get_node("Interface").visible,
        "Repair and retry must admit a healthy New Game"): return false
    main.get_node("Interface/Header/Content/ViewControls/LeaveGame").emit_signal("pressed")
    await settle()
    main.get_node("ExitSession/Content/Discard").emit_signal("pressed")
    await settle()
    return check(current_scene != null and current_scene.has_node(HOME)
        and current_scene.get_node("Home").visible and not current_scene.is_processing(),
        "Leaving the recovered session must return to one idle Home")

func run():
    var args = OS.get_cmdline_user_args()
    var storage = ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/")
    var project = ProjectSettings.globalize_path("res://").simplify_path().trim_suffix("/")
    if not check(args.size() == 2 and args[0] == storage
        and storage.get_file().begins_with("GalaxyCommandFatalStartupSmoke.")
        and project.get_file().begins_with("GalaxyCommandFatalStartupProject."),
        "Use disposable project and user storage"): return
    var shell_file = ProjectSettings.globalize_path(SHELL)
    var original = FileAccess.get_file_as_bytes(shell_file)
    if not check(not original.is_empty() and DirAccess.rename_absolute(shell_file, shell_file + ".unavailable") == OK,
        "The test must be able to make the shell resource unavailable"): return
    await launch()
    var retry = failure_surface()
    if retry == null: return
    if args[1] == "quit":
        print("PASS: fatal startup offers Quit with no session")
        await enter(current_scene.find_child("QuitStartup", true, false))
        check(false, "Quit must terminate the game")
        return

    await enter(retry)
    retry = failure_surface()
    if retry == null: return
    if not check(DirAccess.rename_absolute(shell_file + ".unavailable", shell_file) == OK,
        "The fixture must restore the shell"): return
    await enter(retry)
    if not check(current_scene != null and current_scene.has_node(HOME)
        and current_scene.get_node("Home").visible and not current_scene.is_processing(),
        "A repaired retry must open Home without creating a session"): return

    var incomplete = original.get_string_from_utf8().replace('name="Home" parent="."', 'name="IncompleteHome" parent="."')
    if not check(incomplete != original.get_string_from_utf8(), "The fixture must remove the required Home node"): return
    if not write_file(shell_file, incomplete.to_utf8_buffer()): return
    await launch()
    retry = failure_surface()
    if retry == null: return
    if not write_file(shell_file, original): return
    await enter(retry)
    if not check(current_scene != null and current_scene.has_node(HOME),
        "Retry must recover from an incomplete Home without leaving an extra scene"): return

    var detached = original.get_string_from_utf8().replace('script = ExtResource("1_main")', "")
    if not check(detached != original.get_string_from_utf8(), "The fixture must detach the shell script"): return
    if not write_file(shell_file, detached.to_utf8_buffer()): return
    await launch()
    retry = failure_surface()
    if retry == null: return
    if not write_file(shell_file, original): return
    await enter(retry)
    if not check(current_scene != null and current_scene.has_node(HOME),
        "Retry must recover after the shell script is restored"): return
    var onboarding = current_scene.get_node("AccessibilityOnboarding")
    if onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await settle()
    if not await verify_failed_new_game(): return
    print("PASS: fatal startup Retry and failed New Game recovery")
    quit(0)
