# Run in a window with a dedicated GalaxyCommandOverlaySmoke user data directory.
extends SceneTree

const HEADER = "Interface/Header/Content/"
const STATUS = "Interface/StatusPanel/Scroll/Margin/Content/"
const MENU = "Home/Center/Content/Menu"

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

func find_station(item):
    if item.get_text(0).contains("Aster Relay"): return item
    for child in item.get_children():
        var match_item = find_station(child)
        if match_item != null: return match_item
    return null

func run():
    var storage = ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/")
    if not check(storage.get_file().begins_with("GalaxyCommandOverlaySmoke."),
        "Run with isolated preferences"): return
    var main = load("res://Scenes/Main.tscn").instantiate()
    root.add_child(main)
    current_scene = main
    await settle()
    var onboarding = main.get_node("AccessibilityOnboarding")
    if onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
    main.get_node(MENU + "/NewGame").emit_signal("pressed")
    var entries = main.get_node("Home/Center/Content/Choices/Entries")
    for index in range(entries.item_count):
        if entries.get_item_text(index) == "Development Visual Preview":
            entries.emit_signal("item_activated", index)
            break
    await settle()
    if not check(main.get_node("Interface").visible, "The preview session must open"): return
    var pause = main.get_node(STATUS + "PacingControls/PauseOrResume")
    if pause.text == "Pause":
        pause.emit_signal("pressed")
        await settle()
    var panel = main.get_node("Interface/CargoPanel")
    var toggle = panel.find_child("ObservationOverlay", true, false)
    var legend = panel.find_child("ObservationOverlayLegend", true, false)
    if not check(toggle is CheckButton and legend is Label,
        "The map must expose a native observation overlay toggle and legend"): return
    if not check(not toggle.button_pressed and not legend.visible,
        "The overlay must be opt-in"): return
    var coverage = panel.find_child("SensorCoverageOverlay", true, false)
    var coverage_summary = panel.find_child("SensorCoverageSummary", true, false)
    if not check(coverage is CheckButton and coverage_summary is Label,
        "The map must expose a native sensor coverage toggle and summary"): return
    if not check(coverage.button_pressed and not coverage_summary.visible,
        "Sensor coverage must default to enabled and show its summary only in system view"): return

    var tree = panel.find_child("MapRecords", true, false)
    var station = find_station(tree.get_root())
    if not check(station != null, "The preview must contain the observed relay"): return
    station.select(0)
    tree.emit_signal("item_selected")
    await settle()
    var inspector = main.get_node(STATUS + "Inspector")
    var status = main.get_node(STATUS + "Status")
    var view = main.get_node(HEADER + "View")
    var before = status.text
    var inspection = inspector.text
    if not check(inspection.contains("Aster Relay") and not view.text.to_lower().contains("galaxy"),
        "Selecting the station must open its system and inspector"): return
    if not check(coverage.button_pressed and coverage_summary.is_visible_in_tree()
        and coverage_summary.text == "Coverage sources in this system (1)",
        "Entering a system must show its player sensor coverage by default"): return

    await activate(toggle)
    if not check(toggle.button_pressed and legend.is_visible_in_tree()
        and legend.text.contains("Current") and legend.text.contains("Stale")
        and legend.text.contains("Confirmed missing"), "Keyboard activation must turn on the system observation overlay"): return
    if not check(root.gui_get_focus_owner() == toggle and tree.get_selected() == station
        and inspector.text == inspection and status.text == before,
        "Toggling the overlay must preserve focus, selection, and paused simulation state"): return

    await activate(coverage)
    if not check(not coverage.button_pressed and not coverage_summary.visible and legend.visible,
        "Keyboard activation must turn off sensor coverage independently"): return
    await activate(coverage)
    if not check(coverage.button_pressed and coverage_summary.is_visible_in_tree()
        and coverage_summary.text == "Coverage sources in this system (1)",
        "Keyboard activation must report the preview system's player sensor source"): return
    if not check(root.gui_get_focus_owner() == coverage and tree.get_selected() == station
        and inspector.text == inspection and status.text == before and toggle.button_pressed,
        "Sensor coverage must preserve focus, selection, observation cues, and paused simulation state"): return

    main.get_node(HEADER + "ViewControls/Galaxy").emit_signal("pressed")
    await settle()
    if not check(toggle.button_pressed and not legend.visible, "Galaxy view must keep the local choice and hide the system overlay"): return
    if not check(coverage.button_pressed and not coverage_summary.visible,
        "Galaxy view must keep the local choice and hide system sensor coverage"): return
    tree.deselect_all()
    station.select(0)
    tree.emit_signal("item_selected")
    await settle()
    if not check(legend.visible, "Returning to a system must restore the overlay"): return
    if not check(coverage_summary.visible, "Returning to a system must restore sensor coverage"): return
    await activate(coverage)
    if not check(not coverage.button_pressed and not coverage_summary.visible and legend.visible,
        "Turning off sensor coverage must keep the independent observation overlay"): return
    await activate(toggle)
    if not check(not toggle.button_pressed and not legend.visible and inspector.text.contains("current"),
        "Turning off the overlay must keep baseline observation inspection"): return
    print("PASS: default sensor coverage, opt-in observation cues, keyboard toggles, map navigation, and unchanged gameplay")
    quit(0)
