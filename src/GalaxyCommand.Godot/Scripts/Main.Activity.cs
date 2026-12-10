using GalaxyCommand.Simulation;
using Godot;

namespace GalaxyCommand.GodotClient;

public partial class Main
{
	private Button _activityButton = null!;
	private Label _activityMessage = null!;
	private ItemList _activityRecords = null!;
	private bool _activityUnread;
	private bool _activityInitialized;
	private GameFactSequence? _activityInitialHistoryEnd;

	private void ConfigureActivity()
	{
		_activityButton = GetNode<Button>("Interface/Header/Content/ViewControls/ActivityFeed");
		var status = GetNode<VBoxContainer>("Interface/StatusPanel/Scroll/Margin/Content");
		_activityMessage = status.GetNode<Label>("Activity");
		_activityRecords = status.GetNode<ItemList>("ActivityRecords");
		_activityButton.Pressed += ReviewActivity;
	}

	/// <summary>Marks new disclosures or missing history without replaying an unread state on restored facts.</summary>
	private void TrackUnreadActivity(GamePresentationFactReadResult facts)
	{
		if (!_activityInitialized)
		{
			_activityInitialized = true;
			// The first capture may paginate a restored journal. Its existing
			// tail belongs in the feed but is not new activity in this visit.
			_activityInitialHistoryEnd = facts.NewestCommittedSequence;
			return;
		}

		_activityUnread |= facts.CursorGap || facts.Facts.Any(fact =>
			_activityInitialHistoryEnd is not { } initial || fact.Sequence.Value > initial.Value);
	}

	/// <summary>Refreshes the review surface on a changed fact page or locale while preserving the selected record.</summary>
	private void RefreshActivity()
	{
		RefreshActivityIndicator();
		_activityMessage.Text = UiLocalization.Text(_factHistoryTruncated ? "ui.activity.gap" : "ui.activity.empty");
		_activityMessage.Visible = _factHistoryTruncated || _recentFacts.Count == 0;
		_activityRecords.AccessibilityName = UiLocalization.Text("ui.activity.open");
		_activityRecords.AccessibilityDescription = _factHistoryTruncated ? _activityMessage.Text : "";

		bool hadFocus = _activityRecords.HasFocus();
		string? selection = _activityRecords.GetSelectedItems() is [int selected]
			? _activityRecords.GetItemMetadata(selected).AsString() : null;
		_activityRecords.Clear();
		int preservedIndex = -1;
		foreach (GamePresentationFactEnvelope fact in _recentFacts)
		{
			int index = _activityRecords.AddItem(DescribeActivityFact(fact));
			string identity = fact.Sequence.ToString();
			_activityRecords.SetItemMetadata(index, identity);
			if (identity == selection) preservedIndex = index;
		}

		_activityRecords.Visible = _activityRecords.ItemCount > 0;
		if (selection is not null && _activityRecords.Visible)
		{
			_activityRecords.Select(Math.Max(0, preservedIndex));
			if (hadFocus) _activityRecords.EnsureCurrentIsVisible();
		}
		else if (hadFocus && !_activityRecords.Visible) _activityMessage.GrabFocus();
	}

	/// <summary>Acknowledges only the currently delivered activity when the player explicitly reviews it.</summary>
	private void ReviewActivity()
	{
		_activityUnread = false;
		RefreshActivityIndicator();
		if (_activityRecords.ItemCount == 0)
		{
			_activityMessage.GrabFocus();
			return;
		}

		_activityRecords.Select(_activityRecords.ItemCount - 1);
		_activityRecords.GrabFocus();
		_activityRecords.EnsureCurrentIsVisible();
	}

	private void RefreshActivityIndicator() =>
		_activityButton.Text = UiLocalization.Text(_activityUnread ? "ui.activity.open_unread" : "ui.activity.open");
}
