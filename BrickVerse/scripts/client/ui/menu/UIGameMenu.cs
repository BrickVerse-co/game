// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using BrickVerse.Client.Settings;
using BrickVerse.Datamodel;
using BrickVerse.Shared.Settings;
using Godot;

namespace BrickVerse.Client.UI;

public partial class UIGameMenu : Control
{
	public enum GameMenuViewEnum { Overview, Players, Report, Settings }
	public CoreUIRoot CoreUI = null!;
	public bool IsShowing { get; private set; }
	public event Action<bool>? IsShowingChanged;
	public event Action<GameMenuViewEnum>? ViewChanged;

	private readonly Dictionary<Control, bool> _hudVisibility = new();
	private readonly Font _regular = GD.Load<Font>("res://assets/fonts/built-in/Geist-Regular.ttf");
	private readonly Font _medium = GD.Load<Font>("res://assets/fonts/built-in/Geist-Medium.ttf");
	private readonly Font _bold = GD.Load<Font>("res://assets/fonts/built-in/Geist-SemiBold.ttf");
	private PanelContainer _card = null!;
	private VBoxContainer _stack = null!;
	private Button? _focus;
	private bool _touch;
	private bool _reset;
	private bool _advanced;
	private GameMenuViewEnum? _page;
	private string _title = "";
	private bool _canReset;

	public override void _Ready()
	{
		Hide();
		var scrim = new ColorRect { Color = new Color(0, 0, 0, .49f) };
		AddChild(scrim);
		scrim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		var center = new CenterContainer();
		AddChild(center);
		center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_card = new PanelContainer();
		center.AddChild(_card);
		Resized += ResizeCard;
	}

	public override void _UnhandledInput(InputEvent input)
	{
		if (input.IsActionPressed("toggle_menu"))
		{
			GetViewport().SetInputAsHandled();
			if (_advanced) SwitchView(GameMenuViewEnum.Settings);
			else if (_reset || _page.HasValue) ShowMain();
			else ToggleMenu();
		}
		else if (IsShowing && input.IsActionPressed("toggle_leaderboard"))
		{
			GetViewport().SetInputAsHandled();
			SwitchView(GameMenuViewEnum.Players);
		}
	}

	public void ToggleMenu()
	{
		if (IsShowing) HideMenu();
		else ShowMenu();
	}

	public void ShowMenu()
	{
		if (IsShowing) return;
		var world = CoreUI.Root;
		_title = string.IsNullOrWhiteSpace(world.UniverseName)
			? (world.IsLocalTest ? "Local Playtest" : "BrickVerse Experience") : world.UniverseName;
		_touch = world.Input.IsTouchscreen;
		_canReset = CoreUI.Service.CanRespawn;
		foreach (string path in new[] { "MenuButton", "Inventory", "Chat", "HealthBar", "JumpButton", "LeaderboardOpener", "Playerlist" })
		{
			if (GetParent().GetNodeOrNull<Control>(path) is not { } hud) continue;
			if (path == "Playerlist" && !_touch) continue;
			_hudVisibility[hud] = hud.Visible;
			hud.Hide();
		}
		IsShowing = true;
		world.Input.IsMenuOpened = true;
		Show();
		ShowMain();
		IsShowingChanged?.Invoke(true);
	}

	public void HideMenu()
	{
		if (!IsShowing) return;
		IsShowing = false;
		GetViewport().GuiReleaseFocus();
		Hide();
		foreach (var (hud, visible) in _hudVisibility)
			if (IsInstanceValid(hud)) hud.Visible = visible;
		_hudVisibility.Clear();
		CoreUI.Root.Input.IsMenuOpened = false;
		IsShowingChanged?.Invoke(false);
	}

	internal static StyleBoxFlat Surface(string color, int radius, int inset = 0, string? border = null)
	{
		var style = new StyleBoxFlat { BgColor = new Color(color) };
		style.SetCornerRadiusAll(radius);
		style.SetContentMarginAll(inset);
		if (border != null)
		{
			style.BorderColor = new Color(border);
			style.SetBorderWidthAll(1);
		}
		return style;
	}

	internal static Label Copy(string text, int size = 14, string color = "F2F2F2", Font? font = null)
	{
		var label = new Label { Text = text, MouseFilter = MouseFilterEnum.Ignore };
		label.AddThemeFontSizeOverride("font_size", size);
		label.AddThemeColorOverride("font_color", new Color(color));
		if (font != null) label.AddThemeFontOverride("font", font);
		return label;
	}

	private Button ActionRow(Control parent, string text, Action action, bool primary = false,
		bool danger = false, string shortcut = "", bool flat = false)
	{
		var button = new Button
		{
			Text = text, Alignment = flat ? HorizontalAlignment.Left : HorizontalAlignment.Center,
			CustomMinimumSize = new(0, flat ? (_touch ? 42 : 36) : 40),
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
		};
		button.AddThemeFontOverride("font", primary ? _bold : _medium);
		button.AddThemeFontSizeOverride("font_size", _touch ? 15 : 14);
		string foreground = primary ? "181818" : danger ? "F1A1A1" : "F2F2F2";
		string background = primary ? "F2F2F2" : flat ? "00000000" : danger ? "292323" : "282828";
		foreach (string state in new[] { "normal", "hover", "pressed", "disabled" })
		{
			string fill = state == "normal" || state == "disabled" ? background
				: primary ? "DEDEDE" : state == "hover" ? "343434" : "424242";
			var box = Surface(fill, flat ? 5 : 7, 0, flat || primary ? null : danger ? "624444" : "424242");
			box.ContentMarginLeft = box.ContentMarginRight = 11;
			button.AddThemeStyleboxOverride(state, box);
			button.AddThemeColorOverride(state == "normal" ? "font_color" : "font_" + state + "_color",
				new Color(state == "disabled" ? "777777" : foreground));
		}
		button.AddThemeColorOverride("font_focus_color", new Color(foreground));
		var focus = Surface("00000000", 5, 0, "B0B0B0");
		focus.SetExpandMarginAll(2);
		if (primary) focus.BorderColor = Colors.Transparent;
		button.AddThemeStyleboxOverride("focus", focus);
		if (!_touch && shortcut.Length > 0)
		{
			var key = Copy(shortcut, 12, primary ? "555555" : "AAAAAA");
			button.AddChild(key);
			key.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterRight);
			key.Position -= new Vector2(12, 0);
		}
		button.Pressed += action;
		parent.AddChild(button);
		_focus ??= button;
		return button;
	}

	private void ResizeCard()
	{
		if (_card == null) return;
		float width = _reset ? 440 : _page.HasValue ? 710 : 340;
		float height = _reset ? 222 : _page.HasValue ? 452 : _touch ? 360 : 326;
		_card.CustomMinimumSize = new(Math.Min(width, Size.X - 24), Math.Min(height, Size.Y - 24));
	}

	private void Begin(string title, string subtitle, bool main = false)
	{
		_focus = null;
		_advanced = false;
		foreach (var child in _card.GetChildren())
		{
			_card.RemoveChild(child);
			child.QueueFree();
		}
		ResizeCard();
		_card.AddThemeStyleboxOverride("panel", Surface("181818F7", 7, main ? 11 : 18, "424242"));
		var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
		_card.AddChild(scroll);
		_stack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_stack.AddThemeConstantOverride("separation", main ? 4 : 10);
		scroll.AddChild(_stack);
		var row = new HBoxContainer();
		_stack.AddChild(row);
		var heading = Copy(title, 20, font: _bold);
		heading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		if (main) heading.Text = " " + title;
		row.AddChild(heading);
		if (main)
		{
			if (!_touch) row.AddChild(Copy("ESC    ", 12, "AAAAAA", _medium));
		}
		else
		{
			var close = ActionRow(row, "×", () =>
			{
				if (_advanced) SwitchView(GameMenuViewEnum.Settings);
				else ShowMain();
			}, flat: true);
			close.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
			close.CustomMinimumSize = new(32, 26);
			close.TooltipText = "Back to game menu";
			_focus = null;
		}
		if (subtitle.Length > 0)
		{
			var sub = Copy(main ? "  " + subtitle : subtitle, 12, "AAAAAA");
			sub.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
			_stack.AddChild(sub);
		}
	}

	private void Rule()
	{
		var line = new ColorRect { Color = new Color("363636"), CustomMinimumSize = new(0, 1) };
		var margins = new MarginContainer();
		margins.AddThemeConstantOverride("margin_left", 4);
		margins.AddThemeConstantOverride("margin_right", 4);
		margins.AddChild(line);
		_stack.AddChild(margins);
	}

	private void ShowMain()
	{
		_page = null;
		_reset = false;
		Begin("Game menu", _title, true);
		if (!_touch)
		{
			Rule();
			_stack.AddChild(new Control { CustomMinimumSize = new(0, 2) });
		}
		else _stack.AddChild(new Control { CustomMinimumSize = new(0, 4) });
		ActionRow(_stack, "Resume", HideMenu, primary: true, shortcut: "Esc", flat: true);
		ActionRow(_stack, "Players", () => SwitchView(GameMenuViewEnum.Players), shortcut: "Tab", flat: true);
		ActionRow(_stack, "Settings", () => SwitchView(GameMenuViewEnum.Settings), flat: true);
		ActionRow(_stack, _touch ? "Safety and reporting" : "Report a problem",
			() => SwitchView(GameMenuViewEnum.Report), flat: true);
		if (!_touch) Rule();
		ActionRow(_stack, "Reset character", ConfirmReset, flat: true).Disabled = !_canReset;
		ActionRow(_stack, "Leave world", () => CoreUI.Root.Entry?.LeaveGame(), danger: true, flat: true);
		FocusFirst();
	}

	private void FocusFirst()
	{
		if (!_touch && _focus != null) _focus.GrabFocus();
	}

	private void ConfirmReset()
	{
		_reset = true;
		Begin("Reset character?", "");
		var warning = Copy("Your character will respawn. Any unsaved progress in this world may be lost.", 15, "AAAAAA");
		warning.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_stack.AddChild(warning);
		_stack.AddChild(new Control { CustomMinimumSize = new(0, 38) });
		var actions = new HBoxContainer();
		actions.AddThemeConstantOverride("separation", 20);
		_stack.AddChild(actions);
		ActionRow(actions, "Cancel", ShowMain);
		ActionRow(actions, "Reset", () =>
		{
			if (!CoreUI.Service.CanRespawn) return;
			HideMenu();
			CoreUI.Root.Players.LocalPlayer?.Kill();
		}, danger: true);
		FocusFirst();
	}

	public void SwitchView(GameMenuViewEnum page)
	{
		_page = page;
		_reset = false;
		Begin(page == GameMenuViewEnum.Report ? "Safety and reporting" : page.ToString(),
			page == GameMenuViewEnum.Settings ? "Changes apply immediately" : _title);
		var body = new BoxContainer { Vertical = Size.X < 550 };
		body.AddThemeConstantOverride("separation", 20);
		var contentScroll = new ScrollContainer
		{
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
			CustomMinimumSize = new(0, Math.Max(80, _card.CustomMinimumSize.Y - 152)),
		};
		_stack.AddChild(contentScroll);
		body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		contentScroll.AddChild(body);
		var rail = new BoxContainer { Vertical = Size.X >= 550, CustomMinimumSize = new(Size.X < 550 ? 0 : 166, 0) };
		body.AddChild(rail);
		rail.AddThemeConstantOverride("separation", 6);
		if (Size.X >= 550)
			body.AddChild(new ColorRect { Color = new Color("424242"), CustomMinimumSize = new(1, 0) });
		foreach (var section in new[] { GameMenuViewEnum.Overview, GameMenuViewEnum.Players, GameMenuViewEnum.Settings, GameMenuViewEnum.Report })
		{
			var button = ActionRow(rail, section == GameMenuViewEnum.Report ? "Safety" : section.ToString(),
				() => SwitchView(section), flat: true);
			button.CustomMinimumSize = new(0, 42);
			if (Size.X < 550) button.ClipText = true;
			if (section != page) button.AddThemeColorOverride("font_color", new Color("AAAAAA"));
			if (section == page) button.AddThemeStyleboxOverride("normal", Surface("303030", 6, 10));
		}
		var content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		content.AddThemeConstantOverride("separation", 5);
		body.AddChild(content);
		if (page == GameMenuViewEnum.Settings) Settings(content);
		else if (page == GameMenuViewEnum.Players) Players(content);
		else if (page == GameMenuViewEnum.Report)
		{
			ActionRow(content, "Report this world", () =>
				OS.ShellOpen("https://brickverse.gg/report?type=universe&id=" + CoreUI.Root.WorldID))
				.Disabled = CoreUI.Root.IsLocalTest;
			ActionRow(content, "Report a player", () => SwitchView(GameMenuViewEnum.Players));
		}
		else
		{
			ActionRow(content, "Copy invite link", () =>
			{
				DisplayServer.ClipboardSet("https://brickverse.gg/worlds/" + CoreUI.Root.WorldID);
				CoreUI.NotificationCenter.FireMessage("The experience link was copied to your clipboard.", "Invite friends");
			}).Disabled = CoreUI.Root.IsLocalTest;
			ActionRow(content, "Screenshot", () => { HideMenu(); CoreUI.Root.Capture.TakePhoto(); });
			var capture = CoreUI.Root.Capture;
			ActionRow(content, capture.IsClipRecording ? "Stop clip" : "Record clip", () =>
			{
				HideMenu();
				if (capture.IsClipRecording) capture.StopClipRecording();
				else capture.StartClipRecording();
			});
			if (capture.CurrentClipPath != null)
				ActionRow(content, "Clip Studio", () => Capture.ClipStudioWindow.Open(this, "engine", capture.LastClipGameId, capture.CurrentClipPath));
		}
		var footer = new HBoxContainer();
		_stack.AddChild(footer);
		if (page == GameMenuViewEnum.Settings)
			ActionRow(footer, "All settings", AdvancedSettings, flat: true);
		footer.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
		var done = ActionRow(footer, "Done", HideMenu, primary: true);
		done.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
		done.CustomMinimumSize = new(148, 40);
		ViewChanged?.Invoke(page);
		if (!_touch) done.GrabFocus();
	}

	private void Players(VBoxContainer content)
	{
		foreach (var player in CoreUI.Root.Players.GetPlayers())
		{
			var row = new BoxContainer { Vertical = Size.X < 520 };
			content.AddChild(row);
			var name = Copy(player.Name, 14, font: _medium);
			name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
			row.AddChild(name);
			ActionRow(row, "Profile", () => OS.ShellOpen("https://brickverse.gg/users/" + player.UserID));
			if (player == CoreUI.Root.Players.LocalPlayer) continue;
			var voice = CoreUI.Root.VoiceChat;
			var mute = ActionRow(row, voice.IsPlayerMuted(player) ? "Unmute" : "Mute", () =>
			{
				voice.TogglePlayerMuted(player);
				SwitchView(GameMenuViewEnum.Players);
			});
			mute.Disabled = !player.CanVoiceChat;
			ActionRow(row, "Report", () => OS.ShellOpen("https://brickverse.gg/report?type=user&id=" + player.UserID), danger: true);
		}
	}

	private void Settings(VBoxContainer content)
	{
		var settings = ClientSettingsService.Instance;
		void Row(string title, Control control)
		{
			var row = new HBoxContainer { CustomMinimumSize = new(0, 49) };
			content.AddChild(row);
			var label = Copy(title, 14, font: _medium);
			label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
			row.AddChild(label);
			control.SizeFlagsVertical = SizeFlags.ShrinkCenter;
			row.AddChild(control);
			content.AddChild(new ColorRect { Color = new Color("424242"), CustomMinimumSize = new(0, 1) });
		}

		OptionButton Select(string title, string[] options, int index)
		{
			var select = new OptionButton { CustomMinimumSize = new(Size.X < 600 ? 110 : 208, 38) };
			select.AddThemeFontOverride("font", _regular);
			select.Alignment = HorizontalAlignment.Left;
			select.AddThemeColorOverride("font_color", new Color("AAAAAA"));
			select.AddThemeStyleboxOverride("pressed", Surface("303030", 6, 8, "555555"));
			var popup = select.GetPopup();
			popup.AddThemeStyleboxOverride("panel", Surface("181818", 6, 6, "424242"));
			popup.AddThemeStyleboxOverride("hover", Surface("303030", 4, 6));
			popup.AddThemeFontOverride("font", _regular);
			popup.AddThemeFontSizeOverride("font_size", 13);
			select.AddThemeFontSizeOverride("font_size", 13);
			select.AddThemeStyleboxOverride("normal", Surface("171717", 6, 8, "424242"));
			select.AddThemeStyleboxOverride("hover", Surface("282828", 6, 8, "555555"));
			foreach (string option in options) select.AddItem(option);
			select.Select(index);
			Row(title, select);
			return select;
		}

		var graphics = Select("Graphics quality", Enum.GetNames<GraphicsPreset>(),
			(int)settings.Get<GraphicsPreset>(SharedSettingKeys.Graphics.Preset));
		graphics.ItemSelected += index => settings.Set(SharedSettingKeys.Graphics.Preset, (GraphicsPreset)index);
		if (!_touch)
		{
			var display = Select("Display mode", ["Windowed", "Fullscreen"],
				settings.Get<bool>(SharedSettingKeys.Display.Fullscreen) ? 1 : 0);
			display.ItemSelected += index => settings.Set(SharedSettingKeys.Display.Fullscreen, index == 1);
		}
		var volume = new HBoxContainer();
		var slider = new HSlider { MaxValue = 100, Step = 1, CustomMinimumSize = new(Size.X < 600 ? 72 : 154, 0),
			Value = settings.Get<float>(ClientSettingKeys.General.MasterVolume) };
		slider.AddThemeStyleboxOverride("slider", Surface("424242", 3, 2));
		slider.AddThemeStyleboxOverride("grabber_area", Surface("F2F2F2", 3, 2));
		slider.AddThemeStyleboxOverride("grabber_area_highlight", Surface("F2F2F2", 3, 2));
		var image = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
		for (int y = 0; y < 16; y++)
			for (int x = 0; x < 16; x++)
				if (new Vector2(x - 7.5f, y - 7.5f).Length() <= 8) image.SetPixel(x, y, new Color("F2F2F2"));
		var knob = ImageTexture.CreateFromImage(image);
		slider.AddThemeIconOverride("grabber", knob);
		slider.AddThemeIconOverride("grabber_highlight", knob);
		volume.AddThemeConstantOverride("separation", 14);
		var percent = Copy(slider.Value + "%", 12, "AAAAAA");
		volume.AddChild(slider);
		volume.AddChild(percent);
		Row("Master volume", volume);
		slider.ValueChanged += value =>
		{
			percent.Text = value + "%";
			settings.Set(ClientSettingKeys.General.MasterVolume, (float)value);
		};
		var voice = CoreUI?.Root?.VoiceChat;
		var microphone = new MenuSwitch { ButtonPressed = voice?.MicrophoneEnabled == true,
			Disabled = CoreUI?.Root?.Players.LocalPlayer?.CanVoiceChat != true };
		if (voice != null) microphone.Toggled += voice.SetMicrophoneEnabled;
		Row("Voice chat", microphone);
		var motion = new MenuSwitch { ButtonPressed = settings.Get<bool>(ClientSettingKeys.General.ReducedMotion) };
		motion.Toggled += enabled => settings.Set(ClientSettingKeys.General.ReducedMotion, enabled);
		Row("Reduced motion", motion);
	}

	private void AdvancedSettings()
	{
		Begin("Settings", "Changes apply immediately");
		_advanced = true;
		var scene = GD.Load<PackedScene>("res://scenes/client/ui/menu/views/settings.tscn");
		var view = scene.Instantiate<UIMenuSettings>();
		view.Menu = this;
		view.CustomMinimumSize = new(0, 350);
		_stack.AddChild(view);
		view.ShowView();
	}
}
