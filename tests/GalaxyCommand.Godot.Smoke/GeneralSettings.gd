# Use a fresh isolated Godot user directory and pass its path after --.
extends SceneTree

const PREFERENCES = "user://preferences/preferences.json"
const MENU = "Home/Center/Content/Menu/"

func _initialize():
    call_deferred("run")

func check(condition, description):
    if not condition:
        push_error(description)
        quit(1)
    return condition

func press(container, name):
    container.find_child(name, true, false).emit_signal("pressed")

func key(code):
    var event = InputEventKey.new()
    event.keycode = code
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)
    await process_frame
    await process_frame

func activate(button):
    button.grab_focus()
    await process_frame
    await key(KEY_ENTER)

func read_preferences():
    return JSON.parse_string(FileAccess.get_file_as_string(PREFERENCES))

func run():
    var args = OS.get_cmdline_user_args()
    if not check(args.size() in [1, 2] and ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/") == args[0],
        "Use an isolated preferences directory"): return
    if not check(not FileAccess.file_exists(PREFERENCES), "Use a fresh preferences directory"): return
    var scene = load("res://Scenes/Main.tscn")
    var main = scene.instantiate()
    root.add_child(main)
    if args.size() == 2 and not check(TranslationServer.get_locale() == args[1].trim_prefix("--locale="),
        "The temporary language override must apply on startup"): return
    var onboarding = main.get_node("AccessibilityOnboarding")
    press(onboarding, "ContinueDefaults")
    if not check(main.has_node(MENU + "Settings"), "Home must provide general settings"): return
    await activate(main.get_node(MENU + "Settings"))
    var settings = main.get_node("GeneralSettings")
    var language = settings.find_child("Language", true, false)
    if not check(settings.visible and settings.gui_get_focus_owner() == language
        and language.get_item_text(0) == "Automatic" and language.get_item_text(1) == "English",
        "Settings must focus language and offer the shipped locale"): return
    language.select(1)
    language.emit_signal("item_selected", 1)
    if not check(read_preferences().localization.locale == "en", "An explicit locale must be stored"): return
    if args.size() == 2 and not check(TranslationServer.get_locale() == args[1].trim_prefix("--locale="),
        "A stored choice must leave the temporary override active"): return
    main.free()

    main = scene.instantiate()
    root.add_child(main)
    press(main.get_node(MENU), "Settings")
    settings = main.get_node("GeneralSettings")
    language = settings.find_child("Language", true, false)
    if not check(language.selected == 1, "The selected language must survive reopening the scene"): return
    press(settings, "ResetLanguage")
    var confirmation = main.get_node("ConfirmPreferenceReset")
    await key(KEY_ESCAPE)
    if not check(not confirmation.visible and settings.visible, "Escape must cancel reset and return to settings"): return
    if not check(read_preferences().localization.locale == "en", "Cancel must preserve the preference"): return
    press(settings, "ResetLanguage")
    press(confirmation, "Reset")
    if not check(not read_preferences().has("localization") and read_preferences().accessibility.onboardingCompleted,
        "A category reset must preserve unrelated preferences"): return

    press(settings, "Close")
    press(main.get_node(MENU), "AutosaveSettings")
    var autosave = main.get_node("AutosaveSettings")
    autosave.find_child("Enabled", true, false).button_pressed = false
    press(autosave, "Apply")
    if not check(not read_preferences().autosave.enabled, "Autosave fixture must persist a nondefault choice"): return
    press(main.get_node(MENU), "Settings")
    press(settings, "ResetAutosave")
    press(confirmation, "Reset")
    if not check(not read_preferences().has("autosave") and read_preferences().has("accessibility"),
        "Reset Autosave must preserve unrelated preferences"): return

    press(settings, "Close")
    press(main.get_node(MENU), "AccessibilitySettings")
    var accessibility = main.get_node("AccessibilitySettings")
    var preset = accessibility.find_child("Preset", true, false)
    preset.select(3)
    preset.emit_signal("item_selected", 3)
    press(main.get_node("ConfirmAccessibility"), "Keep")
    press(accessibility, "Close")
    press(main.get_node(MENU), "Settings")
    press(settings, "ResetAccessibility")
    if not check(confirmation.find_child("Cancel", true, false).text == "Revert",
        "An accessibility reset that changes scale must offer Revert"): return
    press(confirmation, "Cancel")
    if not check(read_preferences().accessibility.textScalePercent == 200,
        "Reverting the reset must preserve the previous accessibility preference"): return
    press(settings, "ResetAccessibility")
    press(confirmation, "Reset")
    if not check(not read_preferences().has("accessibility"), "Keeping the reset must clear the accessibility category"): return
    main.free()

    DirAccess.make_dir_recursive_absolute("user://saves")
    var file = FileAccess.open("user://saves/preserved.json", FileAccess.WRITE)
    file.store_string("save marker")
    file.close()
    file = FileAccess.open(PREFERENCES, FileAccess.WRITE)
    file.store_string('{"schemaVersion":999}')
    file.close()
    main = scene.instantiate()
    root.add_child(main)
    onboarding = main.get_node("AccessibilityOnboarding")
    if onboarding.visible: press(onboarding, "ContinueDefaults")
    press(main.get_node(MENU), "Settings")
    settings = main.get_node("GeneralSettings")
    if not check(settings.find_child("Language", true, false).disabled
        and read_preferences().schemaVersion == 999, "An unsupported store must be preserved until reset"): return
    press(settings, "ResetAll")
    press(main.get_node("ConfirmPreferenceReset"), "Reset")
    if not check(read_preferences().schemaVersion == 1 and not read_preferences().has("accessibility")
        and not settings.find_child("Language", true, false).disabled
        and FileAccess.get_file_as_string("user://saves/preserved.json") == "save marker",
        "Reset All must restore settings without modifying save storage"): return
    print("PASS: language selection and persistence, preference reset and invalid-store recovery")
    quit()
