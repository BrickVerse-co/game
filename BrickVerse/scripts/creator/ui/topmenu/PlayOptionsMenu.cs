// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BrickVerse.Creator.TeamCreate;
using BrickVerse.Creator.UI.Popups;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.UI.Menus;

public partial class PlayOptionsMenu : Control
{
	private const string DefaultHeadshot =
		"https://f004.backblazeb2.com/file/brickverse-ugc-public/defaults/headshot.png";

	[Export]
	private Button _playBtn = null!;

	[Export]
	private Button _playAtCamBtn = null!;

	[Export]
	private Button _stopBtn = null!;

	[Export]
	private Button _collaborateBtn = null!;

	[Export]
	private Button _sessionBtn = null!;

	[Export]
	private HBoxContainer _sessionMembers = null!;

	[Export]
	private Button _betaFeaturesBtn = null!;

	[Export]
	private Button _notificationsBtn = null!;

	[Export]
	private TextureRect _internetStatusIcon = null!;

	[Export]
	private TextureRect _teamCreateStatusIcon = null!;

	[Export]
	private OptionButton _playerCountOption = null!;
	private bool _wasLocalTestActive;
	private bool _lastInternetState;
	private bool _lastTeamCreateState;
	private bool _lastTeamCreateConnected;
	private string _lastTeamCreateError = "";
	private bool _statusInitialized;
	private readonly System.Net.Http.HttpClient _headshotHttp = new();
	private readonly Button _clientView = CreateViewButton("Client", "monitor", new("1f6feb"));
	private readonly Button _serverView = CreateViewButton("Server", "cloud", new("238636"));

	private static Button CreateViewButton(string text, string icon, Color color)
	{
		var button = new Button
		{
			Text = text,
			Icon = GD.Load<Texture2D>($"res://assets/textures/creator/lucide/{icon}.svg"),
			TooltipText = $"Switch the playtest to the {text} view",
			ToggleMode = true,
			FocusMode = FocusModeEnum.None,
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
			CustomMinimumSize = new(78, 30),
			Visible = false,
		};
		var active = new StyleBoxFlat { BgColor = color };
		active.SetCornerRadiusAll(4);
		active.SetContentMarginAll(6);
		var idle = (StyleBoxFlat)active.Duplicate();
		idle.BgColor = new Color(color, 0.25f);
		button.AddThemeStyleboxOverride("normal", idle);
		button.AddThemeStyleboxOverride("hover", idle);
		button.AddThemeStyleboxOverride("pressed", active);
		button.AddThemeStyleboxOverride("hover_pressed", active);
		button.AddThemeConstantOverride("icon_max_width", 16);
		return button;
	}

	private void UpdateViewButtons()
	{
		EmbeddedPlaytest? test = EmbeddedPlaytest.Switchable;
		_clientView.Visible = _serverView.Visible = test != null;
		_clientView.SetPressedNoSignal(test?.IsServerView == false);
		_serverView.SetPressedNoSignal(test?.IsServerView == true);
	}
	private readonly Dictionary<string, Texture2D> _headshotCache = [];
	private string _memberSignature = "";

	public override void _Ready()
	{
		var playArea = GetNode<HBoxContainer>("../../../../../../../Ribbon/Layout/Play");
		foreach (Button button in new[] { _playBtn, _stopBtn, _playAtCamBtn })
		{
			button.Reparent(playArea, false);
			button.SizeFlagsVertical = SizeFlags.ShrinkCenter;
		}
		_playerCountOption.Reparent(playArea, false);
		playArea.MoveChild(_playerCountOption, 2);
		_playerCountOption.SizeFlagsVertical = SizeFlags.ShrinkCenter;
		_playBtn.CustomMinimumSize = new(78, 30);
		_stopBtn.CustomMinimumSize = new(68, 30);
		_playerCountOption.CustomMinimumSize = new(88, 30);
		_playerCountOption.AddThemeFontSizeOverride("font_size", 12);
		_playerCountOption.ClipText = true;
		_playBtn.Alignment = HorizontalAlignment.Center;
		_playBtn.IconAlignment = HorizontalAlignment.Left;
		foreach (var state in new[] { "normal", "hover", "pressed", "disabled" })
		{
			var style = (StyleBox)_playBtn.GetThemeStylebox(state, "CreatorPlay").Duplicate();
			style.ContentMarginLeft = 12;
			style.ContentMarginRight = 12;
			style.ContentMarginTop = style.ContentMarginBottom = 4;
			_playBtn.AddThemeStyleboxOverride(state, style);
		}
		_playBtn.AddThemeConstantOverride("h_separation", 6);
		int viewIndex = _stopBtn.GetIndex() + 1;
		foreach (Button button in new[] { _clientView, _serverView })
		{
			playArea.AddChild(button);
			playArea.MoveChild(button, viewIndex++);
		}
		_clientView.Pressed += () => EmbeddedPlaytest.Switchable?.SetServerView(false);
		_serverView.Pressed += () => EmbeddedPlaytest.Switchable?.SetServerView(true);
		var divider = new VSeparator { CustomMinimumSize = new(10, 30), SizeFlagsVertical = SizeFlags.ShrinkCenter };
		divider.AddThemeStyleboxOverride("separator", new StyleBoxLine { Vertical = true, Color = new Color("303136"), Thickness = 1 });
		playArea.AddChild(divider);
		playArea.MoveChild(divider, 0);
		_playBtn.Pressed += OnPlayButtonPressed;
		_playBtn.ThemeTypeVariation = "CreatorPlay";
		_playAtCamBtn.Hide();
		_playerCountOption.AddSeparator();
		_playerCountOption.AddItem("Play here", 1001);
		_playerCountOption.FitToLongestItem = false;
		_stopBtn.Pressed += OnStopButtonPressed;
		_internetStatusIcon.Texture = GD.Load<Texture2D>("res://assets/textures/creator/lucide/wifi.svg");
		_internetStatusIcon.CustomMinimumSize = new(16, 16);
		_internetStatusIcon.SizeFlagsVertical = SizeFlags.ShrinkCenter;
		_teamCreateStatusIcon.Hide();
		_sessionBtn.Hide();
		_betaFeaturesBtn.Hide();
		_notificationsBtn.Hide();
		_collaborateBtn.Pressed += OnCollaborateButtonPressed;
		_sessionBtn.Pressed += OnSessionButtonPressed;
		_betaFeaturesBtn.Pressed += OnBetaFeaturesPressed;
		CreatorNotificationCenter.Initialize(_notificationsBtn);
		_playerCountOption.ItemSelected += OnPlayerCountSelected;
		_playerCountOption.Select(0);
		_playerCountOption.Text = "1 player";

		CreatorService.Singleton.LocalTestStarted.Connect(OnLocalTestStarted);
		CreatorService.Singleton.LocalTestStopped.Connect(OnLocalTestStopped);
		SetPlayTestState(CreatorService.Singleton.LocalTestActive);
		UpdateConnectionIndicators();
		RefreshSessionMembers();
	}

	public override void _Process(double delta)
	{
		bool active = CreatorService.Singleton.LocalTestActive;
		if (active != _wasLocalTestActive)
			SetPlayTestState(active);
		UpdateViewButtons();
		UpdateConnectionIndicators();
		RefreshSessionMembers();
	}

	private void RefreshSessionMembers()
	{
		TeamCreateService? service = TeamCreateService.Instance;
		TeamCreateMember[] members = service?.Connected == true ? service.Members.ToArray() : [];
		string signature = string.Join(
			'|',
			members.Select(member => $"{member.Id}:{member.Username}:{member.HeadshotUrl}")
		);
		if (signature == _memberSignature)
			return;
		_memberSignature = signature;

		foreach (Node child in _sessionMembers.GetChildren())
			child.QueueFree();
		_sessionMembers.Visible = members.Length > 0;
		foreach (TeamCreateMember member in members)
			_sessionMembers.AddChild(CreateMemberHeadshot(member));
	}

	private Control CreateMemberHeadshot(TeamCreateMember member)
	{
		PanelContainer frame = new()
		{
			CustomMinimumSize = new Vector2(26, 26),
			TooltipText =
				member.Username
				+ (member.UserId == TeamCreateService.Instance?.LocalUserId ? " (You)" : ""),
			MouseFilter = Control.MouseFilterEnum.Stop,
			SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
		};
		StyleBoxFlat style = new()
		{
			BgColor = new Color("263342"),
			BorderColor =
				member.UserId == TeamCreateService.Instance?.LocalUserId
					? new Color("8FC6A6")
					: new Color("60758a"),
			BorderWidthLeft = 1,
			BorderWidthTop = 1,
			BorderWidthRight = 1,
			BorderWidthBottom = 1,
			CornerRadiusTopLeft = 13,
			CornerRadiusTopRight = 13,
			CornerRadiusBottomLeft = 13,
			CornerRadiusBottomRight = 13,
		};
		frame.AddThemeStyleboxOverride("panel", style);

		TextureRect image = new()
		{
			CustomMinimumSize = new Vector2(24, 24),
			Material = CreatorToolbarUserChip.CreateCircleMaskMaterial(),
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
			MouseFilter = Control.MouseFilterEnum.Ignore,
		};
		frame.AddChild(image);
		image.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		string url = NormalizeHeadshotUrl(member.HeadshotUrl);
		if (_headshotCache.TryGetValue(url, out Texture2D? texture))
			image.Texture = texture;
		else
			_ = LoadHeadshot(url, image);
		return frame;
	}

	private async Task LoadHeadshot(string url, TextureRect target)
	{
		try
		{
			using System.Net.Http.HttpResponseMessage response = await _headshotHttp.GetAsync(url);
			response.EnsureSuccessStatusCode();
			byte[] data = await response.Content.ReadAsByteArrayAsync();
			Image image = new();
			Error error = image.LoadPngFromBuffer(data);
			if (error != Error.Ok)
				error = image.LoadJpgFromBuffer(data);
			if (error != Error.Ok)
				error = image.LoadWebpFromBuffer(data);
			if (error != Error.Ok)
			{
				BV.PrintWarn(
					"Could not decode Team Create toolbar headshot from ",
					url,
					": ",
					error
				);
				return;
			}
			Texture2D texture = ImageTexture.CreateFromImage(image);
			_headshotCache[url] = texture;
			if (IsInstanceValid(target))
				target.Texture = texture;
		}
		catch (Exception error)
		{
			BV.PrintWarn("Could not load Team Create toolbar headshot: ", error.Message);
		}
	}

	private static string NormalizeHeadshotUrl(string url)
	{
		if (string.IsNullOrWhiteSpace(url))
			return DefaultHeadshot;
		return Uri.IsWellFormedUriString(url, UriKind.Absolute)
			? url
			: Globals.ApiEndpoint.PathJoin(url);
	}

	private void OnPlayerCountSelected(long index)
	{
		if (_playerCountOption.GetItemId((int)index) == 1001)
		{
			_playerCountOption.Select(_playerCountOption.GetItemIndex(CreatorService.Singleton.LocalTestPlayerCount));
			if (!CreatorService.Singleton.LocalTestActive)
				OnPlayAtCamPressed();
			return;
		}
		CreatorService.Singleton.LocalTestPlayerCount = (int)
			_playerCountOption.GetItemId((int)index);
		_playerCountOption.Text = _playerCountOption.GetItemText((int)index);
	}

	private void OnLocalTestStarted()
	{
		SetPlayTestState(true);
	}

	private void OnLocalTestStopped()
	{
		SetPlayTestState(false);
	}

	private void SetPlayTestState(bool active)
	{
		_wasLocalTestActive = active;
		_playBtn.Disabled = active;
		_playAtCamBtn.Disabled = active;
		_stopBtn.Disabled = !active;
		_stopBtn.Visible = true;
	}

	private void OnPlayButtonPressed()
	{
		CreatorService.Singleton.StartLocalTest();
	}

	private void OnPlayAtCamPressed()
	{
		CreatorService.Singleton.StartLocalTest(true);
	}

	private void OnStopButtonPressed()
	{
		CreatorService.Singleton.StopLocalTest();
	}

	private void OnCollaborateButtonPressed()
	{
		OnSessionButtonPressed();
	}

	public void AddAccountActions(CreatorToolbarUserChip account)
	{
		account.AddLauncherActions(
			("Notifications", () => CreatorNotificationCenter.OpenAt(account)),
			("Team Create session", OnSessionButtonPressed),
			("Beta features", OnBetaFeaturesPressed)
		);
	}

	private void OnSessionButtonPressed()
	{
		TeamCreateService? service = TeamCreateService.Instance;
		if (service == null)
		{
			service = new TeamCreateService();
			CreatorService.Interface.AddChild(service);
		}
		service.ShowSessionWindow();
	}

	private void OnBetaFeaturesPressed()
	{
		BetaFeaturesPopup popup = new();
		CreatorService.Interface.AddChild(popup);
		popup.PopupCentered();
	}

	private void UpdateConnectionIndicators()
	{
		TeamCreateService? service = TeamCreateService.Instance;
		bool internetAvailable = service?.ApiReachable == true;
		bool teamCreateEnabled = service?.TeamCreateEnabled == true;
		bool teamCreateConnected = service?.Connected == true;
		string teamCreateError = service?.LastConnectionError ?? "";
		if (
			_statusInitialized
			&& internetAvailable == _lastInternetState
			&& teamCreateEnabled == _lastTeamCreateState
			&& teamCreateConnected == _lastTeamCreateConnected
			&& teamCreateError == _lastTeamCreateError
		)
			return;

		_statusInitialized = true;
		_lastInternetState = internetAvailable;
		_lastTeamCreateState = teamCreateEnabled;
		_lastTeamCreateConnected = teamCreateConnected;
		_lastTeamCreateError = teamCreateError;
		_internetStatusIcon.SelfModulate = internetAvailable
			? new Color("8FC6A6")
			: new Color("A3A5AB");
		_internetStatusIcon.TooltipText = internetAvailable
			? "BrickVerse services are reachable"
			: "BrickVerse services are unreachable";
		_teamCreateStatusIcon.SelfModulate = teamCreateEnabled
			? new Color("8FC6A6")
			: new Color("A3A5AB");
		_teamCreateStatusIcon.TooltipText = teamCreateEnabled
			? teamCreateConnected
				? "Team Create enabled and connected"
				: "Team Create enabled; connecting"
			: !string.IsNullOrWhiteSpace(service?.LastConnectionError)
				? service.LastConnectionError
				: "Team Create disabled for this world";
	}
}
