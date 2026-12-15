# An optional argument names an isolated user data directory containing a
# current "Albireo / α" save captured at 4500 ms and a corrupt
# broken-smoke-slot.json with a valid sibling backup of that same save.
extends SceneTree

func _initialize():
    call_deferred("run")

func check(condition, description):
    if not condition:
        push_error(description)
        quit(1)
    return condition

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

func verify_load(scene, use_backup):
    var main = scene.instantiate()
    root.add_child(main)

    await process_frame
    var onboarding = main.get_node_or_null("AccessibilityOnboarding")
    if onboarding != null and onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await process_frame
    var home = main.get_node("Home")
    var map = main.get_node("GalaxyMap")
    var interface = main.get_node("Interface")
    var content = home.get_node("Center/Content")
    var choices = content.get_node("Choices")
    content.get_node("Menu/LoadGame").emit_signal("pressed")
    var entries = choices.get_node("Entries")
    var name = "broken-smoke-slot" if use_backup else "Albireo / α"
    var index = find_entry(entries, name)
    if not check(index >= 0, "Load Game must show the fixture's stored name or identify the unreadable slot"): return false
    if not check(not map.visible and not main.is_processing(), "Discovering saves must not start a session"): return false

    open_entry(choices, index)
    if use_backup:
        var failure = content.get_node("Failure")
        var backup = failure.get_node("TryBackup")
        if not check(failure.visible and backup.visible and home.visible and not interface.visible and not main.is_processing(),
            "A broken primary must offer an explicit backup without publishing a session"): return false
        backup.emit_signal("pressed")

    if not check(not home.visible and map.visible and interface.visible and main.is_processing(),
        "A validated save must publish the active session"): return false
    var galaxy = interface.get_node("Header/Content/ViewControls/Galaxy")
    if not check(galaxy.visible, "A scenario-backed save must restore its Galaxy view"): return false
    var status = interface.get_node("StatusPanel/Scroll/Margin/Content/Status")
    if not check(status.text.contains("SIM 00:04.500"),
        "Load Game must publish the checkpoint's simulation time"): return false
    main.queue_free()
    await process_frame
    return true

func run():
    TranslationServer.set_locale("en")
    var args = OS.get_cmdline_user_args()
    if not check(args.size() <= 1, "Pass only the isolated user data directory when testing saves"): return
    if args.size() == 1:
        var actual_user_dir = ProjectSettings.globalize_path("user://").simplify_path().trim_suffix("/")
        if not check(actual_user_dir == args[0].simplify_path().trim_suffix("/"),
            "Save smoke test must run against the expected isolated user data directory"): return

    var scene = load("res://Scenes/Main.tscn")
    var main = scene.instantiate()
    root.add_child(main)

    await process_frame
    var onboarding = main.get_node_or_null("AccessibilityOnboarding")
    if onboarding != null and onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await process_frame
    var home = main.get_node_or_null("Home")
    var map = main.get_node("GalaxyMap")
    var interface = main.get_node("Interface")
    if not check(home != null and home.visible, "Startup must open Home"): return
    if not check(not map.visible and not interface.visible and not main.is_processing(),
        "Home must not publish or advance a session"): return

    var menu = home.get_node("Center/Content/Menu")
    var choices = home.get_node("Center/Content/Choices")
    var entries = choices.get_node("Entries")
    menu.get_node("NewGame").emit_signal("pressed")
    if not check(entries.item_count > 0 and entries.get_item_text(0) == "Minimal New Game",
        "New Game must list the validated built-in scenario"): return
    if not check(not map.visible and not main.is_processing(), "Listing scenarios must not start a session"): return

    open_entry(choices, 0)
    await process_frame
    if not check(not home.visible and map.visible and interface.visible and main.is_processing(),
        "A successful New Game must publish the active session"): return
    print("PASS: Home and validated New Game")
    main.queue_free()
    await process_frame

    if args.size() == 1:
        if not await verify_load(scene, false): return
        if not await verify_load(scene, true): return
        print("PASS: named Load Game and explicit backup")
    quit(0)
