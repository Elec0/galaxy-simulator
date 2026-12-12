# Exercises the ordinary authored preview package. No fixture overlay or runtime IDs are supplied.
extends SceneTree

const PRIMARY_STATION_NAME = "Aster Relay"

var main
var panel
var output_dir = ""
var expected_station_names: Array[String] = []
var alternate_station = ""
var expect_ship_contact = false

func _initialize():
    for argument in OS.get_cmdline_user_args():
        if argument.begins_with("--output-dir="):
            output_dir = argument.trim_prefix("--output-dir=")
        elif argument.begins_with("--expected-station="):
            expected_station_names.append(argument.trim_prefix("--expected-station="))
        elif argument == "--expect-ship-contact":
            expect_ship_contact = true
    call_deferred("_run")

func check(condition, description):
    if not condition:
        push_error(description)
        quit(1)
    return condition

func settle():
    await process_frame
    await process_frame
    await process_frame

func control(control_name):
    return panel.find_child(control_name, true, false)

func lines():
    var values: Array[String] = []
    for child in control("Lines").get_children():
        if child is RichTextLabel:
            values.append(child.get_parsed_text())
    return "\n".join(values)

func choice_labels():
    var values: Array[String] = []
    for child in control("Choices").get_children():
        if child is Button:
            values.append(child.text)
    return values

# Activate real keyboard input after native focus-follow scrolling has settled.
func activate(button):
    if not check(button != null and button is BaseButton and not button.disabled,
            "The requested preview action must exist and be enabled"): return false
    if not check(button.is_visible_in_tree(), "The requested preview action must be exposed by its section"): return false
    button.grab_focus()
    await settle()
    if not check(root.gui_get_focus_owner() == button, "Keyboard activation must reach the requested preview action"): return false
    var event = InputEventKey.new()
    event.keycode = KEY_ENTER
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)
    await settle()
    return true

func click(button):
    if not check(button is Button and button.is_visible_in_tree() and not button.disabled,
            "The pointer action must be available"): return false
    var position = button.get_global_rect().get_center()
    var event = InputEventMouseButton.new()
    event.button_index = MOUSE_BUTTON_LEFT
    event.position = position
    event.global_position = position
    event.pressed = true
    root.push_input(event, true)
    event = event.duplicate()
    event.pressed = false
    root.push_input(event, true)
    await settle()
    return true

func map_tree():
    return main.get_node("Interface/CargoPanel").find_child("MapRecords", true, false)

func inspect_record(record):
    var tree = map_tree()
    record.select(0)
    tree.emit_signal("item_selected")
    await settle()

func inspect_station(station):
    for system in map_tree().get_root().get_children():
        for group in system.get_children():
            if group.get_text(0) != "Stations": continue
            for record in group.get_children():
                if record.get_text(0).begins_with(station + ","):
                    await inspect_record(record)
                    return true
    return check(false, "The station must be inspectable from the native map tree: " + station)

func open_station_topics(station):
    if not await inspect_station(station): return false
    return await activate(main.find_child("Contact", true, false))

func start_station_conversation(topic, station):
    if not await open_station_topics(station): return false
    var topics = control("Topics")
    if not check(topics != null, "Contact must expose the inspected station's topics"): return false
    return await activate(topics.get_node_or_null(topic))

func press_choice(label):
    for button in control("Choices").get_children():
        if button is Button and button.text == label:
            if not check(not button.disabled, "Authored preview response is unavailable: " + label + " / " + button.tooltip_text): return false
            return await activate(button)
    return check(false, "Authored preview response is absent: " + label)

func pacing_button():
    return main.get_node("Interface/StatusPanel/Scroll/Margin/Content/PacingControls/PauseOrResume")

func status_text():
    return main.get_node("Interface/StatusPanel/Scroll/Margin/Content/Status").text

func activity_text():
    var records = main.get_node("Interface/StatusPanel/Scroll/Margin/Content/ActivityRecords")
    var labels: Array[String] = []
    for index in range(records.item_count):
        labels.append(records.get_item_text(index))
    return "\n".join(labels)

func screenshot(label):
    if output_dir.is_empty(): return true
    if not check(DirAccess.make_dir_recursive_absolute(output_dir) == OK, "Screenshot output directory must be writable"): return false
    await RenderingServer.frame_post_draw
    return check(root.get_texture().get_image().save_png(output_dir.path_join(label + ".png")) == OK,
        "The authored preview screenshot must be saved")

# Verify the native map exposes the original preview stations and the Contact dock
# exposes their four authored topics through controls the player can activate.
func verify_station_topics():
    var names: Array[String] = []
    for system in map_tree().get_root().get_children():
        for group in system.get_children():
            if group.get_text(0) != "Stations": continue
            for record in group.get_children():
                var label = record.get_text(0)
                var station = label.get_slice(",", 0)
                if not check(label.contains("current") and not label.contains("last observed"),
                        "Owned authored preview stations must show current observations"): return false
                if not check(not station.is_empty() and not names.has(station),
                        "Authored station names must be present and distinct"): return false
                names.append(station)
    if not check(names.size() == 3 and names.has(PRIMARY_STATION_NAME),
            "The authored preview must expose its three player stations including " + PRIMARY_STATION_NAME): return false
    for expected in expected_station_names:
        if not check(names.has(expected), "Expected authored station is absent: " + expected): return false
    for station in names:
        if station != PRIMARY_STATION_NAME:
            alternate_station = station
            break
    var contact = main.find_child("Contact", true, false)
    if not check(contact is Button, "The preview inspection surface must offer a native Contact action"): return false
    if not check(not contact.is_visible_in_tree() or contact.disabled,
            "Contact must be unavailable until the player inspects a contact"): return false
    if not await inspect_station(PRIMARY_STATION_NAME): return false
    var prior_pacing = pacing_button().text
    if not await click(contact): return false
    var topics = control("Topics")
    if not check(topics != null and topics.is_visible_in_tree(),
            "Clicking Contact must open the authored topics for the inspected station"): return false
    if not check(pacing_button().text == prior_pacing and not control("Current").is_visible_in_tree(),
            "Opening Contact alone must preserve pacing and leave dialogue unstarted"): return false
    var labels: Array[String] = []
    for button in topics.get_children():
        if button is Button and button.is_visible_in_tree():
            labels.append(button.text)
    labels.sort()
    if not check(labels == ["First contact welcome", "Navigate to station", "Station channel bulletin", "Station greeting"],
            "Contact must expose the four authored preview topics: " + str(labels)): return false
    if not await screenshot("preview-station-topics"): return false
    print("PREVIEW_STATION_OPTIONS ", ", ".join(names))
    return true

# A receipt from one explicit station binding must not become another station's memory.
func verify_greeting_memory():
    if not await start_station_conversation("station-greeting", PRIMARY_STATION_NAME): return false
    if not check(choice_labels().has("Introduce yourself") and not choice_labels().has("Good to hear from you again"),
            "First station contact must offer introduction"): return false
    if not await press_choice("Introduce yourself"): return false
    if not check(lines().contains("Your introduction is noted"), "Introduction must advance to its authored acknowledgement"): return false
    if not await press_choice("Thank you"): return false
    if not await start_station_conversation("station-greeting", PRIMARY_STATION_NAME): return false
    if not check(not choice_labels().has("Introduce yourself") and choice_labels().has("Good to hear from you again"),
            "Returning to the same station must use its binding-scoped memory"): return false
    if not await press_choice("Good to hear from you again"): return false
    if not check(lines().contains("We remember your introduction"), "The returning branch must render its authored line"): return false
    if not await press_choice("Until next time"): return false
    if not await start_station_conversation("station-greeting", alternate_station): return false
    if not check(choice_labels().has("Introduce yourself") and not choice_labels().has("Good to hear from you again"),
            "A new station binding must retain independent introduction memory"): return false
    if not await press_choice("Request a channel check"): return false
    if not check(lines().contains("Your message arrived"), "The alternative branch must remain independently usable"): return false
    return await press_choice("Received")

func open_pending_welcome():
    var pending = control("Pending")
    for index in range(pending.item_count):
        if pending.get_item_text(index).contains("First contact welcome"):
            pending.select(index)
            pending.emit_signal("item_selected", index)
            return await activate(control("Open"))
    return check(false, "The unresolved station welcome must remain in the pending list")

func resume_buttons():
    var conversations = control("ContactConversations")
    if not check(conversations != null, "The station dock must expose contact conversations"): return []
    return conversations.get_children().filter(func(child):
        return child is Button and child.is_visible_in_tree())

# Rejected repeat starts cannot replace the original unresolved conversation identity.
func verify_once_binding_welcome():
    if not await start_station_conversation("station-welcome", PRIMARY_STATION_NAME): return false
    if not check(lines().contains("Safe travels"), "First welcome must start from authored content"): return false
    if not await activate(control("Close")): return false
    var pending = control("Pending")
    if not check(pending.item_count == 1, "Closing the welcome must suspend exactly one conversation"): return false
    var original_pending_label = pending.get_item_text(0)
    if not await start_station_conversation("station-welcome", PRIMARY_STATION_NAME): return false
    if not check(control("Result").text.contains("This conversation is unavailable right now.") and control("Close").disabled,
            "The same binding must reject a repeat start with disclosure-safe feedback"): return false
    if not check(control("Pending").item_count == 1 and control("Pending").get_item_text(0) == original_pending_label,
            "A rejected repeat must preserve the existing pending identity"): return false
    if not check(not status_text().contains("dialogue-repeatability")
        and not control("Result").text.contains("dialogue-repeatability") and not activity_text().contains("dialogue-repeatability"),
        "The dock, status, and activity must omit the private rejection code"): return false
    if not await open_station_topics(alternate_station): return false
    if not check(resume_buttons().is_empty(), "Another station must not offer the first station's suspended welcome"): return false
    if not await open_station_topics(PRIMARY_STATION_NAME): return false
    var matching = resume_buttons()
    if not check(matching.size() == 1 and matching[0].text.contains("First contact welcome"),
            "The same station must offer Resume for its unresolved welcome"): return false
    if not await activate(matching[0]): return false
    if not check(lines().contains("Safe travels") and pending.item_count == 0,
            "Contact Resume must reopen the original welcome node"): return false
    if not await activate(control("Close")): return false
    if not check(control("Pending").get_item_text(0) == original_pending_label,
            "Closing a resumed welcome must retain the same conversation identity"): return false
    if not await open_pending_welcome(): return false
    if not await press_choice("Acknowledge welcome"): return false
    if not await open_station_topics(PRIMARY_STATION_NAME): return false
    if not check(resume_buttons().is_empty(), "Completed conversations must not be offered as Resume at their contact"): return false
    if not await start_station_conversation("station-welcome", PRIMARY_STATION_NAME): return false
    if not check(control("Result").text.contains("This conversation is unavailable right now."),
            "Completed once-binding welcome must still reject reuse with disclosure-safe feedback"): return false
    if not await start_station_conversation("station-welcome", alternate_station): return false
    if not check(lines().contains("Safe travels"), "Another station binding must have its own welcome eligibility"): return false
    return await press_choice("Acknowledge welcome")

func verify_bulletin():
    if not check(pacing_button().text == "Pause", "The informational lane begins while running"): return false
    if not await start_station_conversation("channel-bulletin", PRIMARY_STATION_NAME): return false
    if not check(lines().contains("Station bulletin") and lines().contains("No response required."),
            "The completed rich-text bulletin must remain available for display"): return false
    if not check(control("Choices").get_child_count() == 0 and pacing_button().text == "Pause",
            "A purely informational bulletin must not acquire a response pause"): return false
    if not await screenshot("preview-station-bulletin"): return false
    return await activate(control("Close"))

# Select the same user-visible ship through the existing native map inspection list.
func inspect_preview_ship(system_name, ship_name):
    for system in map_tree().get_root().get_children():
        if system.get_text(0) != system_name: continue
        for group in system.get_children():
            if group.get_text(0) != "Ships": continue
            for record in group.get_children():
                if not record.get_text(0).begins_with(ship_name + ","): continue
                await inspect_record(record)
                var view = main.get_node("Interface/Header/Content/View").text
                return check(view.to_upper().contains("SYSTEM " + system_name.to_upper()),
                    "The semantic map tree must open the inspected ship's system: " + view)
    return check(false, "The authored ship must remain available through the existing map controls: " + ship_name)

func choose_ship(picker, ship_name):
    for index in range(picker.item_count):
        if picker.get_item_text(index) == ship_name:
            picker.select(index)
            picker.emit_signal("item_selected", index)
            await settle()
            return true
    return check(false, "The picker must offer the controlled ship: " + ship_name)

func verify_navigation_ship_prompt():
    if not await start_station_conversation("station-navigation", PRIMARY_STATION_NAME): return false
    var picker = control("ChooseShip")
    var start = control("StartNavigation")
    if not check(picker is OptionButton and picker.is_visible_in_tree() and start is Button
        and start.is_visible_in_tree() and start.disabled and not control("Current").is_visible_in_tree(),
        "Without a selected ship, navigation must wait for the player to choose one"): return false
    if not await choose_ship(picker, "Preview Courier (Ship 1)"): return false
    if not await activate(start): return false
    if not check(lines().contains("Shall we set a course for this station?") and not picker.is_visible_in_tree(),
            "Submitting the chosen ship must start the station navigation topic"): return false
    return await press_choice("Keep current orders")

# Recenter follows the selected ship. Pan through ordinary map input to expose
# the station's complete exterior label beside the existing cargo surface.
func pan_for_station_screenshot():
    var start = Vector2(740, 430)
    var finish = Vector2(460, 410)
    var button = InputEventMouseButton.new()
    button.button_index = MOUSE_BUTTON_MIDDLE
    button.position = start
    button.global_position = start
    button.pressed = true
    root.push_input(button, true)
    await process_frame
    var motion = InputEventMouseMotion.new()
    motion.position = finish
    motion.global_position = finish
    motion.relative = finish - start
    motion.button_mask = MOUSE_BUTTON_MASK_MIDDLE
    root.push_input(motion, true)
    button = button.duplicate()
    button.position = finish
    button.global_position = finish
    button.pressed = false
    root.push_input(button, true)
    await settle()

func verify_station_navigation():
    if not await inspect_preview_ship("Borealis", "Ship 2"): return false
    if not expect_ship_contact:
        if not check(not main.find_child("Contact", true, false).is_visible_in_tree(),
                "A ship without an authored profile must not offer Contact"): return false
    if not await start_station_conversation("station-navigation", PRIMARY_STATION_NAME): return false
    var station_row = map_tree().get_selected().get_text(0)
    var station_id = station_row.get_slice(",", 1).strip_edges().trim_prefix("record ")
    var picker = control("ChooseShip")
    var start = control("StartNavigation")
    if not check(picker is OptionButton and picker.is_visible_in_tree() and picker.selected >= 0
        and picker.get_item_text(picker.selected) == "Preview Courier (Ship 2)" and start is Button and not start.disabled
        and not control("Current").is_visible_in_tree(),
        "Navigation must preselect the focused eligible ship and allow confirmation before starting"): return false
    if not await choose_ship(picker, "Preview Courier (Ship 1)"): return false
    if not await activate(start): return false
    if not check(lines().contains("Shall we set a course for this station?") and not picker.is_visible_in_tree(),
            "Navigation must start after confirming the replacement ship"): return false
    if not check(pacing_button().text == "Resume", "The response-required station course request must pause in foreground"): return false
    if not await press_choice("Set course for this station"): return false
    if not check(lines().contains("Navigation request accepted.") and pacing_button().text == "Resume",
            "The accepted move and acknowledgement node must retain one continuous dialogue pause"): return false
    if not await inspect_preview_ship("Aster", "Ship 1"): return false
    var inspector = main.get_node("Interface/StatusPanel/Scroll/Margin/Content/Inspector").text
    if not check(station_id.is_valid_int() and inspector.contains("Active entity " + station_id),
            "The replacement ship's ordinary move order must target the inspected station: " + inspector): return false
    await pan_for_station_screenshot()
    if not await screenshot("preview-stations-and-navigation"): return false
    if not await press_choice("Close channel"): return false
    return check(control("Close").disabled and pacing_button().text == "Pause",
        "The separate acknowledgement must end dialogue and release only its automatic pause")

# A staged test package can add a public topic to the design shared by both ships.
func verify_ship_contact():
    for ship in [["Aster", "Ship 1"], ["Borealis", "Ship 2"]]:
        if not await inspect_preview_ship(ship[0], ship[1]): return false
        if not await activate(main.find_child("Contact", true, false)): return false
        var topics = control("Topics")
        var fixture = topics.get_node_or_null("smoke-ship-contact") if topics != null else null
        if not await activate(fixture): return false
        if not check(lines().contains("Ship contact fixture reached the inspected ship."),
                "Ships with the same profiled design must each expose and start its public topic"): return false
        if not await activate(control("Close")): return false
    return true

func _run():
    TranslationServer.set_locale("en")
    TranslationServer.pseudolocalization_enabled = false
    main = load("res://Scenes/Main.tscn").instantiate()
    root.add_child(main)

    await process_frame
    var onboarding = main.get_node_or_null("AccessibilityOnboarding")
    if onboarding != null and onboarding.visible:
        onboarding.find_child("ContinueDefaults", true, false).emit_signal("pressed")
        await process_frame
    var home = main.get_node("Home/Center/Content")
    home.get_node("Menu/NewGame").emit_signal("pressed")
    var scenarios = home.get_node("Choices/Entries")
    var preview = -1
    for index in range(scenarios.item_count):
        if scenarios.get_item_text(index) == "Development Visual Preview":
            preview = index
            break
    if not check(preview >= 0, "The validated development preview must be selectable from Home"): return
    scenarios.emit_signal("item_activated", preview)
    await settle()
    panel = main.get_node("Interface/DialoguePanel")
    if not await verify_station_topics(): return
    if not await verify_navigation_ship_prompt(): return
    if not await verify_greeting_memory(): return
    if not await verify_once_binding_welcome(): return
    if not await verify_bulletin(): return
    if not await verify_station_navigation(): return
    if expect_ship_contact:
        if not await verify_ship_contact(): return
    print("PASS: station Contact topics, exact-contact resume, binding memory, disclosure-safe rejection, bulletin and both navigation entry paths")
    quit(0)
