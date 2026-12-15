# Run windowed with --accessibility always --accessibility-driver accesskit.
# Pass the isolated Godot user directory after --. The preview timeout is real time.
extends SceneTree

const HOME = "Home/Center/Content/"
const ACTIVE_CONTROLS = "Interface/Header/Content/ViewControls/"
const SAVE_NAME = "Accessibility smoke"
const PREFERENCES = "user://preferences/preferences.json"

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

# The root forwards events through the focused native window before GUI input.
func key(code):
    var event = InputEventKey.new()
    event.keycode = code
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)
    await settle()

func activate(button):
    button.grab_focus()
    await settle()
    await key(KEY_ENTER)

func joy(index, device = 0):
    var event = InputEventJoypadButton.new()
    event.button_index = index
    event.device = device
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)
    await settle()

func click(control):
    var event = InputEventMouseButton.new()
    event.button_index = MOUSE_BUTTON_LEFT
    event.position = control.get_global_rect().get_center()
    event.global_position = event.position
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)
    await settle()

func choose_option(settings, field, value):
    var selection = settings.find_child(field, true, false)
    for index in range(selection.item_count):
        if selection.get_item_text(index).contains(value):
            selection.grab_focus()
            selection.select(index)
            selection.emit_signal("item_selected", index)
            await settle()
            return true
    return check(false, field + " must offer " + value)

func selected_option(settings, field):
    var selection = settings.find_child(field, true, false)
    if selection.selected < 0: return ""
    return selection.get_item_text(selection.selected)

func verify_onboarding(main):
    var prompt = main.get_node_or_null("AccessibilityOnboarding")
    if not check(prompt is Window and prompt.visible,
        "A fresh installation must first present the accessibility prompt"): return false
    if not check(not main.is_processing() and not main.get_node("Interface").visible,
        "First-launch accessibility must wait before opening a session"): return false
    var heading = prompt.find_child("Heading", true, false)
    var open_settings = prompt.find_child("OpenSettings", true, false)
    var use_defaults = prompt.find_child("ContinueDefaults", true, false)
    if not check(prompt.gui_get_focus_owner() == heading and open_settings.visible and use_defaults.visible,
        "First launch must focus its heading and expose both explicit choices"): return false
    await key(KEY_TAB)
    if not check(prompt.gui_get_focus_owner() == open_settings,
        "Tab from the heading must reach Open Accessibility Settings first"): return false
    await key(KEY_ENTER)
    var settings = main.get_node("AccessibilitySettings")
    if not check(not prompt.visible and settings.visible and settings.gui_get_focus_owner() == settings.find_child("Preset", true, false),
        "Opening settings from onboarding must focus the first settings control"): return false
    await activate(settings.find_child("Close", true, false))
    return check(not settings.visible and main.get_node("Home").visible and not main.is_processing(),
        "Finishing onboarding through settings must return to idle Home")

func verify_settings(main):
    var settings_button = main.get_node(HOME + "Menu/AccessibilitySettings")
    await activate(settings_button)
    var settings = main.get_node("AccessibilitySettings")
    if not check(settings.visible and settings.gui_get_focus_owner() == settings.find_child("Preset", true, false),
        "Home settings must open with focus on the first logical control"): return false
    for _attempt in range(20):
        await key(KEY_TAB)
        var focused = settings.gui_get_focus_owner()
        if not check(focused != null and settings.is_ancestor_of(focused),
            "Settings must contain native Tab focus until dismissed"): return false

    var original = FileAccess.get_file_as_bytes(PREFERENCES)
    if not await choose_option(settings, "TextScale", "125"): return false
    var confirm = main.get_node("ConfirmAccessibility")
    var revert = confirm.find_child("Revert", true, false)
    var keep = confirm.find_child("Keep", true, false)
    if not check(confirm.visible and confirm.gui_get_focus_owner() == revert
        and FileAccess.get_file_as_bytes(PREFERENCES) == original,
        "A setting preview must focus the safe Revert action and wait before persisting"): return false
    for direction in [JOY_BUTTON_DPAD_UP, JOY_BUTTON_DPAD_LEFT, JOY_BUTTON_DPAD_DOWN, JOY_BUTTON_DPAD_RIGHT]:
        if confirm.gui_get_focus_owner() == keep: break
        await joy(direction)
    if not check(confirm.gui_get_focus_owner() == keep,
        "The native D-pad route must reach Keep from Revert"): return false
    await joy(JOY_BUTTON_A)
    var kept = FileAccess.get_file_as_bytes(PREFERENCES)
    var text_scale = settings.find_child("TextScale", true, false)
    if not check(not confirm.visible and settings.visible and selected_option(settings, "TextScale").contains("125")
        and selected_option(settings, "Preset") == "Custom" and settings.gui_get_focus_owner() == text_scale and kept != original,
        "Controller Keep must persist the value and return focus to the field that opened the preview"): return false

    if not await choose_option(settings, "TextScale", "150"): return false
    if not check(confirm.visible, "A further edit must receive its own confirmation"): return false
    await activate(confirm.find_child("Revert", true, false))
    if not check(not confirm.visible and settings.visible and selected_option(settings, "TextScale").contains("125")
        and settings.gui_get_focus_owner() == text_scale and FileAccess.get_file_as_bytes(PREFERENCES) == kept,
        "Revert must restore the previously kept value"): return false

    if not await choose_option(settings, "TextScale", "175"): return false
    if not check(confirm.visible, "The timeout probe must start with an unconfirmed preview"): return false
    var started_at = Time.get_ticks_msec()
    var expires_at = started_at + 18000
    while confirm.visible and Time.get_ticks_msec() < expires_at:
        await create_timer(0.05).timeout
    if not check(not confirm.visible and settings.visible and selected_option(settings, "TextScale").contains("125")
        and settings.gui_get_focus_owner() == text_scale and FileAccess.get_file_as_bytes(PREFERENCES) == kept
        and Time.get_ticks_msec() - started_at >= 14000,
        "An unconfirmed preview must restore the last kept value after about 15 seconds"): return false

    if not await choose_option(settings, "UiScale", "125"): return false
    if not check(confirm.visible, "Changing UI scale must require confirmation"): return false
    await activate(revert)
    if not check(selected_option(settings, "UiScale").contains("100")
        and selected_option(settings, "TextScale").contains("125"),
        "Reverting UI scale must keep the independently configured text size"): return false
    if not await choose_option(settings, "ColorVision", "Deuteranopia"): return false
    if not check(settings.visible and not confirm.visible and selected_option(settings, "ColorVision") == "Deuteranopia"
        and selected_option(settings, "TextScale").contains("125"),
        "The independent color-vision selection must apply immediately without changing the text setting"): return false
    await activate(settings.find_child("Close", true, false))
    return check(not settings.visible and root.gui_get_focus_owner() == settings_button,
        "Closing Home settings must restore focus to the button that opened it")

func verify_choice_back_focus(main):
    var menu_button = main.get_node(HOME + "Menu/NewGame")
    await activate(menu_button)
    var choices = main.get_node(HOME + "Choices")
    await activate(choices.get_node("Back"))
    return check(not choices.visible and root.gui_get_focus_owner() == menu_button and not main.is_processing(),
        "Backing out of scenario selection must return focus to New Game without opening a session")

func verify_admission_focus(main, action, entry_name):
    await activate(main.get_node(HOME + "Menu/" + action))
    var choices = main.get_node(HOME + "Choices")
    var entries = choices.get_node("Entries")
    if not check(choices.visible and root.gui_get_focus_owner() == entries,
        "The " + action + " list must receive native focus when opened"): return false
    var index = -1
    for item in range(entries.item_count):
        if entries.get_item_text(item) == entry_name:
            index = item
            break
    if not check(index >= 0, "The " + action + " list must contain " + entry_name): return false
    entries.select(index)
    entries.emit_signal("item_selected", index)
    await activate(choices.get_node("Open"))
    var tree = main.get_node("Interface/CargoPanel").find_child("MapRecords", true, false)
    return check(main.is_processing() and not main.get_node("Home").visible and root.gui_get_focus_owner() == tree,
        "Admitting a session from " + action + " must transfer native focus to the semantic map")

func verify_save_and_leave_focus(main):
    var save_button = main.get_node(ACTIVE_CONTROLS + "SaveGame")
    await activate(save_button)
    var save = main.get_node("SaveGame")
    var name = save.find_child("Name", true, false)
    if not check(save.visible and save.gui_get_focus_owner() == name,
        "Manual Save must focus the save-name input"): return false
    await key(KEY_ESCAPE)
    if not check(not save.visible and root.gui_get_focus_owner() == save_button,
        "Escape from Manual Save must restore focus to its opener"): return false

    var leave_button = main.get_node(ACTIVE_CONTROLS + "LeaveGame")
    await activate(leave_button)
    var leave = main.get_node("ExitSession")
    if not check(leave.visible and leave.gui_get_focus_owner() == leave.find_child("Cancel", true, false),
        "Leave Game must initially focus the safe Cancel action"): return false
    await key(KEY_ESCAPE)
    if not check(not leave.visible and root.gui_get_focus_owner() == leave_button and main.is_processing(),
        "Cancelling Leave Game must restore focus and keep the session active"): return false

    await activate(leave_button)
    await activate(leave.find_child("SaveAndLeave", true, false))
    if not check(save.visible and save.gui_get_focus_owner() == name,
        "Save and Leave must focus the name in the shared Save surface"): return false
    name.text = SAVE_NAME
    await activate(save.find_child("SaveNew", true, false))
    await settle()
    return check(current_scene != main and current_scene.get_node("Home").visible
        and not current_scene.get_node("AccessibilityOnboarding").visible and not current_scene.is_processing(),
        "Save and Leave must return to idle Home without repeating onboarding")

func verify_remapping(main):
    var map_tree = main.get_node("Interface/CargoPanel").find_child("MapRecords", true, false)
    await key(KEY_ESCAPE)
    var menu = main.get_node("SessionMenu")
    if not check(menu.visible and menu.gui_get_focus_owner() == menu.find_child("Resume", true, false),
        "The permanent Escape binding must open the active menu at Resume"): return false
    var controls = menu.find_child("Controls", true, false)
    await activate(controls)
    var bindings = main.get_node("InputBindings")
    var action = bindings.find_child("Action", true, false)
    var capture = bindings.find_child("Capture", true, false)
    var status = bindings.find_child("Status", true, false)
    if not check(bindings.visible and not menu.visible and bindings.gui_get_focus_owner() == action,
        "Opening Controls must transfer focus to the action selector"): return false

    var previous = FileAccess.get_file_as_bytes(PREFERENCES)
    await activate(capture)
    await key(KEY_UP)
    if not check(status.text.contains("reserved") and FileAccess.get_file_as_bytes(PREFERENCES) == previous,
        "Remapping must reject a reserved navigation key without persisting it"): return false
    await activate(capture)
    await key(KEY_P)
    var bound = FileAccess.get_file_as_bytes(PREFERENCES)
    if not check(status.text.contains("Bound to") and bound != previous,
        "A free shortcut must bind and persist for the selected action"): return false

    var pause_action = action.get_item_text(action.selected)
    if not await choose_option(bindings, "Action", "Galaxy"): return false
    var galaxy_action = action.get_item_text(action.selected)
    await activate(capture)
    await key(KEY_P)
    var conflict = bindings.find_child("Conflict", true, false)
    var warning = conflict.get_node("Message").text
    if not check(conflict.visible and warning.contains(pause_action) and warning.contains(galaxy_action)
        and bindings.gui_get_focus_owner() == conflict.get_node("Cancel") and FileAccess.get_file_as_bytes(PREFERENCES) == bound,
        "A conflicting shortcut must name both affected actions and await explicit confirmation"): return false
    await activate(conflict.get_node("Confirm"))
    if not check(not conflict.visible and FileAccess.get_file_as_bytes(PREFERENCES) != bound,
        "Confirm must save the conflict choice"): return false
    await activate(bindings.find_child("ResetAction", true, false))

    await joy(JOY_BUTTON_B)
    if not check(not bindings.visible and menu.visible and menu.gui_get_focus_owner() == controls,
        "The permanent controller Back binding must restore focus to Controls"): return false
    await key(KEY_ESCAPE)
    if not check(not menu.visible and root.gui_get_focus_owner() == map_tree,
        "Closing the active menu must return focus to the semantic map"): return false
    var pause = main.get_node("Interface/StatusPanel/Scroll/Margin/Content/PacingControls/PauseOrResume")
    var prior_pause = pause.text
    await key(KEY_P)
    if not check(pause.text != prior_pause, "The retained shortcut must toggle the active game's pacing"): return false
    await joy(JOY_BUTTON_START)
    return check(menu.visible and menu.gui_get_focus_owner() == menu.find_child("Resume", true, false),
        "The permanent controller Menu binding must remain available after changes")

func verify_highest_scale_focus(main):
    var menu = main.get_node("SessionMenu")
    var accessibility = menu.find_child("Accessibility", true, false)
    await activate(accessibility)
    var settings = main.get_node("AccessibilitySettings")
    var keep = main.get_node("ConfirmAccessibility").find_child("Keep", true, false)
    if not await choose_option(settings, "TextScale", "200"): return false
    await activate(keep)
    if not await choose_option(settings, "UiScale", "150"): return false
    await activate(keep)
    if not check(settings.visible and selected_option(settings, "TextScale").contains("200")
        and selected_option(settings, "UiScale").contains("150"),
        "The highest supported text and UI scale choices must remain independently selected"): return false
    var close = settings.find_child("Close", true, false)
    for _attempt in range(20):
        if settings.gui_get_focus_owner() == close: break
        await key(KEY_TAB)
    if not check(settings.gui_get_focus_owner() == close,
        "Keyboard navigation must reach the settings Close action at the highest supported scales"): return false
    await key(KEY_ESCAPE)
    if not check(not settings.visible and menu.visible and menu.gui_get_focus_owner() == accessibility,
        "Escape from the scaled settings must return focus to Accessibility in the active menu"): return false
    await key(KEY_ESCAPE)
    var map_tree = main.get_node("Interface/CargoPanel").find_child("MapRecords", true, false)
    if not check(not menu.visible and main.is_processing() and root.gui_get_focus_owner() == map_tree,
        "Escape from the scaled active menu must restore focus to the semantic map"): return false
    var menu_button = main.get_node(ACTIVE_CONTROLS + "GameMenu")
    await click(menu_button)
    if not check(menu.visible, "The active Game Menu button must be pointer-operable at the highest supported scales"):
        return false
    await key(KEY_ESCAPE)
    return check(not menu.visible and root.gui_get_focus_owner() == menu_button,
        "Closing a menu opened with the pointer must restore focus to the menu button")

func verify_disconnect_focus(main):
    var map_tree = main.get_node("Interface/CargoPanel").find_child("MapRecords", true, false)
    map_tree.grab_focus()
    await joy(JOY_BUTTON_X, 42)
    Input.emit_signal("joy_connection_changed", 42, false)
    await settle()
    var prompt = main.get_node("ControllerDisconnected")
    var use_keyboard = prompt.find_child("Continue", true, false)
    var pause = main.get_node("Interface/StatusPanel/Scroll/Margin/Content/PacingControls/PauseOrResume")
    if not check(prompt.visible and prompt.gui_get_focus_owner() == use_keyboard and pause.text == "Resume",
        "A used controller disconnect must pause and focus the keyboard recovery action"): return false
    await activate(use_keyboard)
    return check(not prompt.visible and root.gui_get_focus_owner() == map_tree and pause.text == "Resume",
        "Keyboard recovery must restore the map focus and leave the session paused")

func run():
    TranslationServer.set_locale("en")
    var args = OS.get_cmdline_user_args()
    var storage = ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/")
    if not check(args.size() == 1 and storage == args[0].simplify_path().trim_suffix("/")
        and storage.get_file().begins_with("GalaxyCommandAccessibilitySmoke."),
        "Run this smoke only against a dedicated GalaxyCommandAccessibilitySmoke user directory"): return
    if not check(not FileAccess.file_exists(PREFERENCES),
        "The isolated directory must start without preferences"): return
    if not check(AccessibilityServer.is_supported(),
        "The windowed test requires the macOS Godot accessibility bridge"): return
    var main = load("res://Scenes/Main.tscn").instantiate()
    root.add_child(main)
    current_scene = main
    await settle()
    if not await verify_onboarding(main): return
    if not await verify_settings(main): return
    if not await verify_choice_back_focus(main): return
    if not await verify_admission_focus(main, "NewGame", "Minimal New Game"): return
    if not await verify_save_and_leave_focus(main): return
    main = current_scene
    var settings_button = main.get_node(HOME + "Menu/AccessibilitySettings")
    await activate(settings_button)
    var settings = main.get_node("AccessibilitySettings")
    if not check(settings.visible and selected_option(settings, "TextScale").contains("125")
        and selected_option(settings, "ColorVision") == "Deuteranopia",
        "Kept text and color-vision choices must survive returning to a fresh Home scene"): return
    await activate(settings.find_child("Close", true, false))
    if not await verify_admission_focus(main, "LoadGame", SAVE_NAME): return
    if not await verify_remapping(main): return
    if not await verify_highest_scale_focus(main): return
    if not await verify_disconnect_focus(main): return
    print("PASS: onboarding, 15-second visual preview, cross-surface focus, remapping, controller recovery, and input at 200% text/150% UI")
    quit(0)
