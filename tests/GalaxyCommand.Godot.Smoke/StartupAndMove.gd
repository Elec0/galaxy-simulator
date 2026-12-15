extends SceneTree

const STATUS = "Interface/StatusPanel/Scroll/Margin/Content/Status"

func _initialize():
    call_deferred("run")

func check(condition: bool, message: String) -> bool:
    if not condition:
        push_error(message)
        quit(1)
    return condition

func click(position: Vector2, button: MouseButton):
    var event := InputEventMouseButton.new()
    event.position = position
    event.global_position = position
    event.button_index = button
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)

func run():
    if not check(change_scene_to_file(ProjectSettings.get_setting("application/run/main_scene")) == OK,
        "The configured startup scene must open"): return
    for frame in range(5): await process_frame
    var home := current_scene.get_node_or_null("Home") if current_scene != null else null
    if not check(home != null and home.visible, "Startup must reach Home"): return

    var onboarding := current_scene.get_node_or_null("AccessibilityOnboarding")
    if onboarding != null and onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await process_frame

    home.get_node("Center/Content/Menu/NewGame").emit_signal("pressed")
    var entries := home.get_node("Center/Content/Choices/Entries") as ItemList
    if not check(entries.item_count > 0 and entries.get_item_text(0) == "Minimal New Game",
        "New Game must offer the built-in scenario"): return
    entries.emit_signal("item_activated", 0)
    await process_frame
    var map := current_scene.get_node("GalaxyMap") as Control
    if not check(map.is_visible_in_tree(), "New Game must open the map"): return

    # The built-in scenario has one system and one ship, both centered when opened.
    var center := map.get_global_rect().get_center()
    click(center, MOUSE_BUTTON_LEFT)
    click(center, MOUSE_BUTTON_LEFT)
    click(center + Vector2(80, 35), MOUSE_BUTTON_RIGHT)
    var status := current_scene.get_node(STATUS) as Label
    var deadline := Time.get_ticks_msec() + 5000
    while not status.text.contains("ship.move accepted") and Time.get_ticks_msec() < deadline:
        await process_frame
    if not check(status.text.contains("ship.move accepted"), "The starter ship must accept one move: " + status.text): return
    print("PASS: startup, built-in New Game, and one ship move")
    quit(0)
