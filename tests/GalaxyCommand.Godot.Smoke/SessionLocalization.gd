extends SceneTree

func _initialize():
    call_deferred("run")

func check(condition, description):
    if not condition:
        push_error(description)
        quit(1)
    return condition

func run():
    var translation = Translation.new()
    translation.locale = "fr"
    translation.add_message("ui.map.view_galaxy", "Carte galactique")
    translation.add_message("ui.map.recenter", "Recentrer")
    translation.add_message("ui.pacing.pause", "Mettre en pause")
    translation.add_message("ui.pacing.resume", "Reprendre")
    translation.add_message("ui.pacing.paused", "Pause locale à {speed}×")
    translation.add_message("ui.activity.empty", "Aucun événement visible")
    TranslationServer.add_translation(translation)

    var main = load("res://Scenes/Main.tscn").instantiate()
    root.add_child(main)
    current_scene = main
    await process_frame
    var onboarding = main.get_node_or_null("AccessibilityOnboarding")
    if onboarding != null and onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await process_frame
    TranslationServer.set_locale("fr")
    var home = main.get_node("Home/Center/Content")
    home.get_node("Menu/NewGame").emit_signal("pressed")
    var entries = home.get_node("Choices/Entries")
    var scenario_found = false
    for index in range(entries.item_count):
        if entries.get_item_text(index) == "Development Visual Preview":
            entries.emit_signal("item_activated", index)
            scenario_found = true
            break
    if not check(scenario_found, "Home must expose the validated preview scenario"): return
    await process_frame

    var header = main.get_node("Interface/Header/Content")
    var content = main.get_node("Interface/StatusPanel/Scroll/Margin/Content")
    if not check(header.get_node("View").text == "Carte galactique",
        "The map header must use the selected catalog"): return
    if not check(header.get_node("ViewControls/Recenter").text == "Recentrer",
        "The scene's map action must use the selected catalog"): return
    if not check(content.get_node("Activity").text == "Aucun événement visible",
        "The activity's empty state must use the selected catalog"): return
    var pause = content.get_node("PacingControls/PauseOrResume")
    if pause.text == "Mettre en pause":
        pause.emit_signal("pressed")
        await process_frame
        await process_frame
    if not check(pause.text == "Reprendre"
        and content.get_node("PacingControls/State").text.begins_with("Pause locale à "),
        "Pacing controls and their typed state must use the selected catalog"): return
    if not check(content.get_node("PacingControls/Slower").text == "Slower",
        "An untranslated key must fall back to English"): return

    TranslationServer.set_locale("en")
    await process_frame
    await process_frame
    if not check(current_scene == main and pause.text == "Resume"
        and header.get_node("View").text == "GALAXY"
        and header.get_node("ViewControls/Recenter").text == "Recenter",
        "A runtime locale refresh must keep the paused session and update the shell"): return

    print("PASS: catalog-driven map header, controls, activity, pacing, and live English fallback")
    quit(0)
