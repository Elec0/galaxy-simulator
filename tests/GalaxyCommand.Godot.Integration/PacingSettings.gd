# Run against a copied Godot project with an isolated user directory.
extends SceneTree

const HOME = "Home/Center/Content/"
const PREFERENCES = "user://preferences/preferences.json"
const OFFSCREEN = "player-asset-offscreen-combat-started"
const INFORMATION = "informational-dialogue-foregrounded"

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

func open_pacing(main):
    var settings = main.get_node_or_null(HOME + "Menu/Settings")
    if not check(settings != null and settings.is_visible_in_tree(), "Home must offer player settings"): return null
    settings.emit_signal("pressed")
    await settle()
    var pacing = main.get_node("GeneralSettings").find_child("Pacing", true, false)
    if not check(pacing != null and pacing.is_visible_in_tree(), "Settings must offer a pacing category"): return null
    pacing.emit_signal("pressed")
    await settle()
    var window = main.get_node_or_null("PacingSettings")
    if not check(window != null and window.visible, "Selecting Pacing must open its settings"): return null
    return window

func field(window, field_name):
    return window.find_child(field_name, true, false)

func stored():
    return JSON.parse_string(FileAccess.get_file_as_string(PREFERENCES))

func option_index(control, label):
    for index in range(control.item_count):
        if control.get_item_text(index) == label: return index
    return -1

func change_option(control, label):
    var index = option_index(control, label)
    if not check(index >= 0, "Missing pacing action: " + label): return false
    control.select(index)
    control.emit_signal("item_selected", index)
    return true

func exercise():
    var main = await start_home()
    var preferences = stored()
    # Godot parses JSON numbers as floats; keep the typed store's integer fields intact.
    preferences["schemaVersion"] = int(preferences["schemaVersion"])
    for key in ["brightnessPercent", "textScalePercent", "uiScalePercent"]:
        preferences["accessibility"][key] = int(preferences["accessibility"][key])
    preferences["pacing"]["eventPacingOverrides"] = [{"category": OFFSCREEN, "kind": "cap", "multiplier": 999}]
    preferences["smokeExtra"] = {"retained": true}
    var file = FileAccess.open(PREFERENCES, FileAccess.WRITE)
    file.store_string(JSON.stringify(preferences))
    file.close()

    var window = await open_pacing(main)
    if window == null: return false
    var pause = field(window, "PauseOnDialogue")
    var informational = field(window, "InformationalDialogue")
    var offscreen = field(window, "OffscreenCombat")
    var manual_flight = field(window, "ManualFlightSpeedCap")
    if not check(manual_flight != null and manual_flight.get_item_text(manual_flight.selected) == "1x",
        "Manual flight cap must default to 1x"): return false
    if not check(pause.button_pressed and informational.get_item_text(informational.selected) == "Ignore",
        "Response-required dialogue should pause by default and informational dialogue should be ignored"): return false
    if not check(offscreen.get_item_text(offscreen.selected).contains("999")
        and field(window, "Status").text.contains("unavailable"),
        "An unavailable saved speed cap must remain identifiable while using the category default"): return false
    if not check(option_index(informational, "Cap at 30x") >= 0
        and option_index(informational, "Cap at 999x") < 0,
        "Selectable caps must come from the validated speed ladder"): return false
    pause.button_pressed = false
    if not change_option(informational, "Cap at 2x"): return false
    if not change_option(manual_flight, "5x"): return false
    field(window, "Apply").emit_signal("pressed")
    await settle()
    var data = stored()
    var pacing = data.get("pacing")
    var actions = pacing.get("eventPacingOverrides")
    return check(not pacing.get("pauseWhenResponseRequiredDialogueOpens")
        and actions.has({"category": INFORMATION, "kind": "cap", "multiplier": 2.0})
        and actions.has({"category": OFFSCREEN, "kind": "cap", "multiplier": 999.0})
        and pacing.get("manualFlightSpeedCap") == 5.0
        and data.get("smokeExtra") == {"retained": true},
        "Applying pacing settings must preserve an unrelated unavailable cap and other preference categories: " + str(data))

func recover():
    var main = await start_home()
    var window = await open_pacing(main)
    if window == null: return false
    var pause = field(window, "PauseOnDialogue")
    var informational = field(window, "InformationalDialogue")
    var offscreen = field(window, "OffscreenCombat")
    var manual_flight = field(window, "ManualFlightSpeedCap")
    if not check(not pause.button_pressed and informational.get_item_text(informational.selected) == "Cap at 2x",
        "A fresh Godot process must restore both saved pacing choices"): return false
    if not check(manual_flight != null and manual_flight.get_item_text(manual_flight.selected) == "5x",
        "A fresh Godot process must restore the saved manual flight cap"): return false
    pause.button_pressed = true
    var unchanged = FileAccess.get_file_as_bytes(PREFERENCES)
    field(window, "Reset").emit_signal("pressed")
    await settle()
    var confirmation = main.get_node("ConfirmPreferenceReset")
    field(confirmation, "Cancel").emit_signal("pressed")
    await settle()
    if not check(window.visible and pause.button_pressed
        and FileAccess.get_file_as_bytes(PREFERENCES) == unchanged,
        "Cancelling the reset must keep the current draft and stored preferences"): return false
    field(window, "Reset").emit_signal("pressed")
    await settle()
    field(confirmation, "Reset").emit_signal("pressed")
    await settle()
    var data = stored()
    var pacing = data.get("pacing")
    return check(window.visible and pause.button_pressed and informational.get_item_text(informational.selected) == "Ignore"
        and offscreen.get_item_text(offscreen.selected) == "Pause"
        and manual_flight.get_item_text(manual_flight.selected) == "1x"
        and pacing.get("pauseWhenResponseRequiredDialogueOpens") and pacing.get("eventPacingOverrides").is_empty()
        and data.get("smokeExtra") == {"retained": true},
        "Reset Pacing must restore only its category and keep the player's other preferences")

func inspect_aster_station(main):
    var tree = field(main.get_node("Interface/CargoPanel"), "MapRecords")
    for system in tree.get_root().get_children():
        if system.get_text(0) != "Aster": continue
        for group in system.get_children():
            if group.get_text(0) != "Stations": continue
            for record in group.get_children():
                if not record.get_text(0).begins_with("Aster Relay,"): continue
                record.select(0)
                tree.emit_signal("item_selected")
                await settle()
                return true
    return check(false, "Aster Relay must be inspectable from the native map tree")

func open_conversation(main, panel, topic):
    var contact = field(main, "Contact")
    if not check(contact is Button and contact.is_visible_in_tree() and not contact.disabled,
            "The inspected station must offer Contact"): return false
    contact.emit_signal("pressed")
    await settle()
    var topics = field(panel, "Topics")
    var button = topics.get_node_or_null(topic) if topics != null else null
    if not check(button is Button and button.is_visible_in_tree() and not button.disabled,
            "The inspected station must offer the requested topic: " + topic): return false
    button.emit_signal("pressed")
    await settle()
    return true

func verify_policy():
    var main = await start_home()
    main.get_node(HOME + "Menu/NewGame").emit_signal("pressed")
    var scenarios = main.get_node(HOME + "Choices/Entries")
    var preview = option_index(scenarios, "Development Visual Preview")
    if not check(preview >= 0, "New Game must offer the authored development preview"): return false
    scenarios.emit_signal("item_activated", preview)
    await settle()
    var pacing = main.get_node("Interface/StatusPanel/Scroll/Margin/Content/PacingControls")
    for button in pacing.get_node("Presets").get_children():
        if button.text == "5x": button.emit_signal("pressed")
    await settle()
    var panel = main.get_node("Interface/DialoguePanel")
    if not await inspect_aster_station(main): return false
    if not await open_conversation(main, panel, "station-greeting"): return false
    if not check(pacing.get_node("PauseOrResume").text == "Pause"
        and pacing.get_node("State").text.contains("5x")
        and field(panel, "Choices").get_child_count() > 0,
        "Response-required dialogue must remain running at the selected speed after disabling its automatic pause"): return false
    field(panel, "Close").emit_signal("pressed")
    await settle()
    if not await open_conversation(main, panel, "channel-bulletin"): return false
    return check(pacing.get_node("PauseOrResume").text == "Pause" and pacing.get_node("State").text.contains("2x"),
        "Informational dialogue must apply its saved 2x cap at a completed boundary")

func run():
    var args = OS.get_cmdline_user_args()
    var actual = ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/")
    if not check(args.size() == 2 and args[0].simplify_path().trim_suffix("/") == actual
        and actual.get_file().begins_with("GalaxyCommandPacingSmoke."),
        "Pacing smoke requires an isolated GalaxyCommandPacingSmoke user directory"): return
    if args[1] == "exercise":
        if not await exercise(): return
    elif args[1] == "policy":
        if not await verify_policy(): return
    elif args[1] == "recover":
        if not await recover(): return
    else:
        check(false, "Expected exercise, policy or recover")
        return
    print("PASS: pacing preferences ", args[1])
    quit(0)
