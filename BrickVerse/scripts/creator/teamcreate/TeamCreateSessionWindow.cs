using BrickVerse.Creator.UI;
using Godot;

namespace BrickVerse.Creator.TeamCreate;

public sealed partial class TeamCreateSessionWindow : Window
{
	private readonly TeamCreateService _service;
	private readonly CollaboratorPanel _permissions = new();
	private readonly VBoxContainer _memberList = new();
	private readonly Label _status = new();
	private readonly CheckButton _showCameras = new() { Text = "Show collaborator cameras" };

	public TeamCreateSessionWindow(TeamCreateService service)
	{
		_service = service;
		Title = "Collaboration";
		Visible = false;
		Borderless = true;
		Exclusive = true;
		Transient = true;
		Theme = BrickVerse.Datamodel.Creator.CreatorService.Interface.Theme;
		Size = new(640, 600);
		MinSize = new(510, 420);
		CloseRequested += Hide;

		MarginContainer margin = new();
		margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		margin.AddThemeConstantOverride("margin_left", 18);
		margin.AddThemeConstantOverride("margin_top", 18);
		margin.AddThemeConstantOverride("margin_right", 18);
		margin.AddThemeConstantOverride("margin_bottom", 18);
		var surface = new PanelContainer();
		AddChild(surface);
		surface.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		var style = new StyleBoxFlat { BgColor = new Color("191A1D"), BorderColor = new Color("37383C") };
		style.SetBorderWidthAll(1);
		surface.AddThemeStyleboxOverride("panel", style);
		surface.AddChild(margin);

		VBoxContainer layout = new();
		layout.AddThemeConstantOverride("separation", 12);
		margin.AddChild(layout);

		Label title = new() { Text = "Collaboration", ThemeTypeVariation = "CreatorSection" };
		title.AddThemeFontSizeOverride("font_size", 20);
		var header = new HBoxContainer();
		layout.AddChild(header);
		title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		header.AddChild(title);
		var close = new Button { ThemeTypeVariation = "CreatorIconButton", TooltipText = "Close", Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/x.svg") };
		close.Pressed += Hide;
		header.AddChild(close);
		layout.AddChild(new Label { Text = "Manage members and live editing permissions.", ThemeTypeVariation = "CreatorMutedLabel" });
		layout.AddChild(new HSeparator());
		layout.AddChild(new Label { Text = "Live session", ThemeTypeVariation = "CreatorDockHeaderLabel" });
		var session = new PanelContainer();
		var card = new StyleBoxFlat { BgColor = new Color("131416"), BorderColor = new Color("303136"), ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 10, ContentMarginBottom = 10 };
		card.SetBorderWidthAll(1);
		card.SetCornerRadiusAll(5);
		session.AddThemeStyleboxOverride("panel", card);
		layout.AddChild(session);
		var sessionRow = new HBoxContainer();
		session.AddChild(sessionRow);
		_status.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		_status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		sessionRow.AddChild(_status);
		HBoxContainer controls = new();
		controls.AddThemeConstantOverride("separation", 8);
		Button stopFollowing = new()
		{
			Text = "Detach Camera",
			TooltipText = "Stop following a collaborator camera",
		};
		stopFollowing.Pressed += _service.StopFollowing;
		controls.AddChild(stopFollowing);
		Button reconnect = new()
		{
			Text = "Reconnect",
			TooltipText = "Leave and rejoin this Team Create session",
		};
		reconnect.Pressed += _service.Reconnect;
		sessionRow.AddChild(reconnect);
		_reconnect = reconnect;
		Button disconnect = new()
		{
			Text = "Leave session",
			TooltipText = "Disconnect until you reconnect manually",
		};
		disconnect.Pressed += _service.Disconnect;
		sessionRow.AddChild(disconnect);
		_disconnect = disconnect;

		_showCameras.Toggled += _service.SetCameraAvatarsVisible;
		controls.AddChild(_showCameras);

		var tabs = new TabContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
		layout.AddChild(tabs);
		tabs.AddChild(_permissions);
		var live = new VBoxContainer { Name = "Cameras" };
		tabs.AddChild(live);
		live.AddChild(controls);
		VisibilityChanged += () =>
		{
			if (Visible) _permissions.Open(BrickVerse.Datamodel.World.Current?.UniverseID ?? 0);
		};

		Label usersTitle = new() { Text = "Connected collaborators" };
		usersTitle.AddThemeFontSizeOverride("font_size", 15);
		live.AddChild(usersTitle);
		ScrollContainer scroll = new() { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
		scroll.AddChild(_memberList);
		_memberList.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		live.AddChild(scroll);
		layout.AddChild(new HSeparator());
		var footer = new HBoxContainer();
		layout.AddChild(footer);
		footer.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
		var done = new Button { Text = "Done", ThemeTypeVariation = "CreatorPrimaryButton", CustomMinimumSize = new(84, 32) };
		done.Pressed += Hide;
		footer.AddChild(done);
	}

	private readonly Button _reconnect;
	private readonly Button _disconnect;

	public void Refresh()
	{
		_reconnect.Visible = !_service.Connected;
		_disconnect.Visible = _service.Connected;
		_status.Modulate = _service.Connected ? new Color("91C9AC") : new Color("A3A5AB");
		_showCameras.SetPressedNoSignal(_service.ShowCameraAvatars);
		_status.Text = _service.Connected
			? $"Connected via private relay • {_service.Members.Count} user(s)"
			: "Session disconnected";
		foreach (Node child in _memberList.GetChildren())
			child.QueueFree();

		foreach (TeamCreateMember member in _service.Members)
		{
			bool isLocalMember = member.UserId == _service.LocalUserId;
			HBoxContainer row = new();
			row.AddThemeConstantOverride("separation", 8);
			Label name = new()
			{
				Text = "●  " + member.Username,
				SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			};
			if (isLocalMember)
				name.Text += " (You)";
			row.AddChild(name);
			Button follow = new()
			{
				Text = _service.FollowedMemberId == member.Id ? "Following" : "View Camera",
				Disabled = member.Camera == null || isLocalMember,
				TooltipText = "Attach the Creator camera to this collaborator's latest camera",
			};
			string memberId = member.Id;
			follow.Pressed += () => _service.FollowMember(memberId);
			row.AddChild(follow);
			_memberList.AddChild(row);
		}

		if (_service.Members.Count == 0)
			_memberList.AddChild(new Label { Text = "No collaborators are currently connected." });
	}
}
