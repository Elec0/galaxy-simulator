using GalaxyCommand.Client;
using GalaxyCommand.Content;
using GalaxyCommand.Simulation;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
    private readonly Dictionary<DialogueDefinition, Button> _contactTopicButtons = [];
    private readonly Dictionary<DialogueConversationId, Button> _contactResumeButtons = [];
    private Button _contactButton = null!;
    private VBoxContainer _contactDock = null!;
    private VBoxContainer _contactConversations = null!;
    private Label _contactHeading = null!;
    private Label _contactEmpty = null!;
    private VBoxContainer _contactShipPrompt = null!;
    private Label _contactShipHeading = null!;
    private OptionButton _contactShipPicker = null!;
    private Button _contactStart = null!;
    private Button _contactCancelShip = null!;
    private ContactTarget? _inspectedContact;
    private ContactTarget? _openContact;
    private DialogueDefinition? _draftContactTopic;
    private ContactShip[] _contactShips = [];

    private sealed record ContactTarget(DialogueParticipant Participant, string Name, DialogueContactProfile Profile);
    private sealed record ContactShip(ShipId Id, QualifiedContentKey? DefinitionKey);

    private void ConfigureContactAction(VBoxContainer content)
    {
        _contactButton = AddDialogueButton(content, "ui.dialogue.contact", OpenContactDock);
        _contactButton.Name = "Contact";
        _contactButton.Visible = false;
    }

    private void ConfigureContactDock(VBoxContainer content)
    {
        _contactDock = new VBoxContainer { Name = "Topics", Visible = false };
        content.AddChild(_contactDock);
        _contactHeading = AddContactHeading(_contactDock);
        _contactConversations = new VBoxContainer { Name = "ContactConversations" };
        _contactDock.AddChild(_contactConversations);
        _contactEmpty = AddDialogueLabel(_contactDock, "ui.dialogue.contact_empty");
        _contactEmpty.FocusMode = Control.FocusModeEnum.All;
        _contactShipPrompt = new VBoxContainer { Visible = false };
        _contactDock.AddChild(_contactShipPrompt);
        _contactShipHeading = AddContactHeading(_contactShipPrompt);
        _contactShipPicker = new OptionButton { Name = "ChooseShip", FitToLongestItem = false, ClipText = true,
            FocusMode = Control.FocusModeEnum.All, AutoTranslateMode = AutoTranslateModeEnum.Disabled };
        AddCargoFocusStyle(_contactShipPicker);
        _contactShipPrompt.AddChild(_contactShipPicker);
        _contactShipPicker.AddItem("");
        _contactShipPicker.ItemSelected += _ => _contactStart.Disabled = SelectedContactShip is null;
        _contactStart = AddDialogueButton(_contactShipPrompt, "ui.dialogue.start", StartContactWithShip);
        _contactStart.Name = "StartNavigation";
        _contactCancelShip = AddDialogueButton(_contactShipPrompt, "ui.dialogue.cancel_ship", CancelContactShipPrompt);
        LocalizeContactDock();
    }

    private static Label AddContactHeading(BoxContainer parent)
    {
        var label = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart,
            AutoTranslateMode = AutoTranslateModeEnum.Disabled };
        parent.AddChild(label);
        return label;
    }

    /// <summary>Opens Contact only for a currently observed entity with a public profile.</summary>
    private ContactTarget? ResolveInspectedContact()
    {
        if (_lastInspectedRecord?.Identity is not { IsEntity: true } inspected
            || _presentation.EntitySelection.Focused is not { State: SensorObservationState.Live } observed
            || observed.EntityId.Value != inspected.Value) return null;

        QualifiedContentKey? key = observed switch
        {
            GamePresentationEntity.Ship ship => ship.View.DefinitionKey,
            GamePresentationEntity.Station station => station.View.View.DefinitionKey,
            _ => null,
        };
        if (key is null || !_session.DialogueDefinitions.TryGetContactProfile(key, out DialogueContactProfile? profile)) return null;

        return observed switch
        {
            GamePresentationEntity.Ship ship => new(new DialogueParticipant.Ship(ship.View.Id), _lastInspectedRecord.DisplayName, profile),
            GamePresentationEntity.Station station => new(new DialogueParticipant.Station(station.View.View.Id), station.View.View.Name, profile),
            _ => null,
        };
    }

    /// <summary>Clears the dock and any unsubmitted bindings when inspection changes or the contact is lost.</summary>
    private void RefreshContactInspection()
    {
        _inspectedContact = ResolveInspectedContact();
        bool wasFocused = _contactButton.HasFocus();
        _contactButton.Visible = _inspectedContact is not null;
        if (_openContact is { } open && _inspectedContact?.Participant != open.Participant) CloseContactDock();
        else if (_openContact is not null)
        {
            _openContact = _inspectedContact;
            RefreshContactConversations();
            if (_contactShipPrompt.Visible) RefreshContactShipOptions();
        }
        if (wasFocused && !_contactButton.Visible) RestoreSurfaceFocus(_mapRecords);
    }

    /// <summary>Builds the inspected contact's explicit topics in authored order without checking private start conditions.</summary>
    private void OpenContactDock()
    {
        if (_inspectedContact is not { } target) return;
        bool changed = _openContact?.Participant != target.Participant;
        _openContact = target;
        _contactDock.Show();
        _contactShipPrompt.Hide();
        _draftContactTopic = null;
        if (changed)
        {
            foreach (Button button in _contactTopicButtons.Values)
            {
                _contactDock.RemoveChild(button);
                button.QueueFree();
            }
            _contactTopicButtons.Clear();
            foreach (DialogueDefinition topic in target.Profile.Topics)
            {
                Button button = CreateContactRow(topic.Key.LocalId.Value, () => SelectContactTopic(topic));
                _contactDock.AddChild(button);
                _contactDock.MoveChild(button, _contactShipPrompt.GetIndex());
                _contactTopicButtons.Add(topic, button);
            }
        }

        RefreshContactConversations();
        LocalizeContactDock();
        FirstContactRow().GrabFocus();
    }

    /// <summary>Discards a draft and returns focus if it belonged to the closed dock.</summary>
    private void CloseContactDock()
    {
        if (_openContact is null) return;
        bool hadFocus = GetViewport().GuiGetFocusOwner() is { } focus && _contactDock.IsAncestorOf(focus);
        _openContact = null;
        _draftContactTopic = null;
        _contactShipPrompt.Hide();
        _contactDock.Hide();
        if (hadFocus) RestoreSurfaceFocus(_contactButton);
    }

    private Control FirstContactRow() => _contactConversations.GetChildren().OfType<Button>().FirstOrDefault()
        ?? (Control?)_contactDock.GetChildren().OfType<Button>().FirstOrDefault() ?? _contactEmpty;

    private static Button CreateContactRow(string name, Action pressed)
    {
        var button = new Button { Name = name, ClipText = true,
            FocusMode = Control.FocusModeEnum.All, AutoTranslateMode = AutoTranslateModeEnum.Disabled };
        AddCargoFocusStyle(button);
        button.Pressed += pressed;
        return button;
    }

    /// <summary>Offers unresolved conversations bound to the inspected target's exact authored contact role.</summary>
    private void RefreshContactConversations()
    {
        if (_openContact is not { } target) return;
        DialogueDisplayConversation[] entries = _dialogueInbox.Entries.Where(entry => entry.Contact == target.Participant).ToArray();
        _contactEmpty.Visible = target.Profile.Topics.Count == 0 && entries.Length == 0;
        if (_contactResumeButtons.Keys.SequenceEqual(entries.Select(entry => entry.Id))) return;

        Control? focus = GetViewport().GuiGetFocusOwner();
        bool replacingFocus = focus is not null && _contactConversations.IsAncestorOf(focus);
        DialogueConversationId focusedConversation = _contactResumeButtons.FirstOrDefault(pair => pair.Value == focus).Key;
        ClearDialogueChildren(_contactConversations);
        _contactResumeButtons.Clear();
        foreach (DialogueDisplayConversation entry in entries)
        {
            Button button = CreateContactRow("Resume" + Id(entry.Id.Value), () => ResumeContactConversation(entry.Id));
            SetResumeButtonLabel(button, entry);
            _contactConversations.AddChild(button);
            _contactResumeButtons.Add(entry.Id, button);
        }
        if (replacingFocus)
            RestoreSurfaceFocus(_contactResumeButtons.TryGetValue(focusedConversation, out Button? restored)
                ? restored : FirstContactRow());
    }

    /// <summary>Uses the pending-list open path after checking the current contact still owns this entry.</summary>
    private void ResumeContactConversation(DialogueConversationId id)
    {
        if (_openContact is { } target && _inspectedContact?.Participant == target.Participant
            && _dialogueInbox.Entries.FirstOrDefault(entry => entry.Id == id) is { } entry && entry.Contact == target.Participant)
            RequestOpenDialogue(id);
    }

    /// <summary>Starts a contact-only topic or opens a reversible ship selection with the focused eligible ship preselected.</summary>
    private void SelectContactTopic(DialogueDefinition topic)
    {
        if (_openContact is not { } target || _inspectedContact?.Participant != target.Participant) return;
        _draftContactTopic = null;
        _contactShipPrompt.Hide();
        if (topic.PlayerContact is not { } roles) return;
        if (roles.PlayerShipRoleId is null)
        {
            EnqueueDialogue(new StartDialogueCommand(topic.Key, [new(roles.ContactRoleId, target.Participant)]));
            return;
        }

        _draftContactTopic = topic;
        _contactShipPicker.Select(0);
        _contactShipPrompt.Show();
        RefreshContactShipOptions();
        if (_presentation.Selection.FocusedShip is { } focused)
            _contactShipPicker.Select(Array.FindIndex(_contactShips, ship => ship.Id == focused.Id) + 1);
        _contactStart.Disabled = SelectedContactShip is null;
        LocalizeContactShipHeading();
        RestoreSurfaceFocus(_contactShipPicker.Disabled ? _contactCancelShip : _contactShipPicker);
    }

    private ShipId? SelectedContactShip => _contactShipPicker.Selected > 0
        ? _contactShips[_contactShipPicker.Selected - 1].Id : null;

    /// <summary>Preserves an explicit ship choice by identity while current observations and control change.</summary>
    private void RefreshContactShipOptions()
    {
        Control? priorFocus = GetViewport().GuiGetFocusOwner();
        ContactShip[] ships = _presentation.World.Ships.Where(ship => ship.OwnedDetail?.Control.ActiveController.Matches(_player) == true)
            .OrderBy(ship => ship.Id.Value).Select(ship => new ContactShip(ship.Id, ship.DefinitionKey)).ToArray();
        if (!_contactShips.SequenceEqual(ships))
        {
            ShipId? priorShip = SelectedContactShip;
            _contactShips = ships;
            _contactShipPicker.Clear();
            _contactShipPicker.AddItem("");
            foreach (ContactShip ship in ships) _contactShipPicker.AddItem(DescribeContactShip(ship));
            _contactShipPicker.Select(Array.FindIndex(ships, ship => ship.Id == priorShip) + 1);
            LocalizeContactShipPicker();
        }

        _contactShipPicker.Disabled = ships.Length == 0;
        _contactStart.Disabled = SelectedContactShip is null;
        if ((priorFocus == _contactShipPicker && _contactShipPicker.Disabled)
            || (priorFocus == _contactStart && _contactStart.Disabled))
            RestoreSurfaceFocus(_contactShipPicker.Disabled ? _contactCancelShip : _contactShipPicker);
    }

    /// <summary>Submits both explicit bindings only while the topic, contact, and acting ship remain selected.</summary>
    private void StartContactWithShip()
    {
        if (!_contactShipPrompt.Visible || _draftContactTopic is not { PlayerContact: { PlayerShipRoleId: { } shipRole } roles } topic
            || _openContact is not { } target || _inspectedContact?.Participant != target.Participant) return;
        RefreshContactShipOptions();
        if (SelectedContactShip is not { } ship) return;
        EnqueueDialogue(new StartDialogueCommand(topic.Key,
            [new(roles.ContactRoleId, target.Participant), new(shipRole, new DialogueParticipant.Ship(ship))]));
    }

    /// <summary>Returns focus to the topic that opened the ship prompt.</summary>
    private void CancelContactShipPrompt()
    {
        DialogueDefinition? topic = _draftContactTopic;
        _draftContactTopic = null;
        _contactShipPrompt.Hide();
        if (topic is not null) _contactTopicButtons[topic].GrabFocus();
    }

    /// <summary>Closes only a dock still showing the contact that just accepted a start.</summary>
    private bool OnContactStarted(StartDialogueCommand started)
    {
        if (!_session.DialogueDefinitions.TryGet(started.DefinitionKey, out DialogueDefinition? topic)
            || topic.PlayerContact is not { } roles) return false;

        if (_openContact is { } target && started.Bindings.Any(binding => binding.RoleId == roles.ContactRoleId
            && binding.Participant == target.Participant)) CloseContactDock();
        return true;
    }

    /// <summary>Updates localized labels while retaining topic, conversation, and participant identities.</summary>
    private void LocalizeContactDock()
    {
        foreach ((DialogueDefinition topic, Button button) in _contactTopicButtons)
            button.AccessibilityName = button.Text = UiLocalization.ContentName(topic.Key, _contentNames);
        foreach (DialogueDisplayConversation entry in _dialogueInbox.Entries)
            if (_contactResumeButtons.TryGetValue(entry.Id, out Button? button)) SetResumeButtonLabel(button, entry);
        if (_openContact is { } target)
            _contactHeading.Text = UiLocalization.Text("ui.dialogue.contact_topics", ("name", target.Name));
        LocalizeContactShipHeading();
        LocalizeContactShipPicker();
        for (int i = 0; i < _contactShips.Length; i++)
            _contactShipPicker.SetItemText(i + 1, DescribeContactShip(_contactShips[i]));
    }

    private void SetResumeButtonLabel(Button button, DialogueDisplayConversation entry) =>
        button.AccessibilityName = button.Text = UiLocalization.Text("ui.dialogue.contact_resume",
            ("conversation", UiLocalization.ContentName(entry.DefinitionKey, _contentNames)), ("id", Id(entry.Id.Value)));

    private void LocalizeContactShipHeading()
    {
        if (_draftContactTopic is { } topic)
            _contactShipHeading.Text = UiLocalization.Text("ui.dialogue.ship_for_topic",
                ("topic", UiLocalization.ContentName(topic.Key, _contentNames)));
    }

    private void LocalizeContactShipPicker()
    {
        string label = UiLocalization.Text(_contactShips.Length == 0 ? "ui.dialogue.no_controlled_ship" : "ui.dialogue.choose_ship");
        _contactShipPicker.AccessibilityName = label;
        _contactShipPicker.SetItemText(0, label);
    }

    /// <summary>Uses the disclosed design name with a ship ID so vessels of the same design remain distinct.</summary>
    private string DescribeContactShip(ContactShip ship) => ship.DefinitionKey is { } key
        ? UiLocalization.Text("ui.dialogue.ship_design_instance", ("name", UiLocalization.ContentName(key, _contentNames)), ("id", Id(ship.Id.Value)))
        : UiLocalization.Text("ui.dialogue.ship", ("id", Id(ship.Id.Value)));
}
