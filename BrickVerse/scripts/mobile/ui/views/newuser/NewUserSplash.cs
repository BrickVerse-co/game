// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using BrickVerse.Mobile.Utils;
using BrickVerse.Formats;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Mobile.UI;

public partial class NewUserSplash : Control
{
	[Export]
	private Button _registerBtn = null!;

	[Export]
	private Button _loginBtn = null!;

	[Export]
	private Button _closeBtn = null!;

	public override void _Ready()
	{
		_registerBtn.Pressed += OnRegisterPressed;
		_loginBtn.Pressed += OnLoginPressed;
		_closeBtn.Pressed += OnClosePressed;
		_closeBtn.Visible = false;
		GetNode<Label>("BuildInfo").Text =
			$"BrickVerse {ProjectSettings.GetSetting("application/config/version", "1.0.0")}  •  © {System.DateTime.UtcNow.Year} Meta Games LLC";
	}

	private void OnClosePressed()
	{
		OS.Alert("Sign in or create an account to use BrickVerse Mobile.", "Sign in required");
	}

	public void ShowSplash()
	{
		if (ClientExportRuntime.LoginGameName is string game)
		{
			if (_gameCard == null) BuildGameCard(game);
			Visible = true;
			Modulate = Colors.White;
			_gameLogin?.GrabFocus();
			return;
		}
		GetNode<AnimationPlayer>("AnimPlay").Play("appear");
	}

	private PanelContainer? _gameCard;
	private Button? _gameLogin;

	private void BuildGameCard(string game)
	{
		foreach (var node in GetChildren())
			if (node is Control control) control.Hide();
		AddThemeStyleboxOverride("panel", Surface("101113", "101113", 0, 0));
		var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
		AddChild(scroll);
		scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		var center = new CenterContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
		scroll.AddChild(center);
		_gameCard = new PanelContainer();
		center.AddChild(_gameCard);
		_gameCard.AddThemeStyleboxOverride("panel", Surface("1A1B1E", "33363B", 12, 26));
		var stack = new VBoxContainer();
		stack.AddThemeConstantOverride("separation", 14);
		_gameCard.AddChild(stack);
		void ResizeCard() => _gameCard.CustomMinimumSize = new(Mathf.Clamp(Size.X - 48, 210, 456), 0);
		Resized += ResizeCard;
		ResizeCard();

		Label Copy(string text, int size, string color, bool strong = false)
		{
			var label = new Label
			{
				Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart,
				HorizontalAlignment = HorizontalAlignment.Center,
			};
			label.AddThemeFontOverride("font", GD.Load<Font>("res://assets/fonts/Montserrat-" +
				(strong ? "SemiBold" : "Regular") + ".ttf"));
			label.AddThemeFontSizeOverride("font_size", size);
			label.AddThemeColorOverride("font_color", new Color(color));
			label.AddThemeConstantOverride("line_spacing", 4);
			stack.AddChild(label);
			return label;
		}
		var mark = new TextureRect
		{
			Texture = GD.Load<Texture2D>("res://assets/textures/logo/logo.png"),
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
			CustomMinimumSize = new(44, 44), SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
		};
		stack.AddChild(mark);
		Copy("BrickVerse", 15, "BBCBE6", true);
		string title = game.Trim().Replace('\n', ' ').Replace('\r', ' ');
		Copy(title.Length == 0 ? "Sign in to play" : "Play " + title, 24, "F1F2F4", true).MaxLinesVisible = 3;
		Copy("BrickVerse.gg Cloudworks runs this game’s online servers. Your account identifies you in multiplayer and lets you join other players.", 14, "C2C5CC");
		Button ActionButton(string text, bool primary, System.Action pressed)
		{
			var button = new Button { Text = text, CustomMinimumSize = new(0, 42) };
			button.AddThemeFontSizeOverride("font_size", 14);
			foreach (string state in new[] { "normal", "hover", "pressed" })
			{
				string fill = primary ? state == "normal" ? "E7EBF1" : "C6D6ED"
					: state == "normal" ? "222429" : "30353D";
				button.AddThemeStyleboxOverride(state, Surface(fill, primary ? fill : "393D44", 6, 6));
				button.AddThemeColorOverride(state == "normal" ? "font_color" : "font_" + state + "_color",
					new Color(primary ? "151719" : "EEF0F3"));
			}
			var focus = Surface("00000000", "9CB6DA", 8, 0);
			focus.SetExpandMarginAll(3);
			button.AddThemeStyleboxOverride("focus", focus);
			button.AddThemeColorOverride("font_focus_color", new Color(primary ? "151719" : "EEF0F3"));
			button.Pressed += pressed;
			stack.AddChild(button);
			return button;
		}
		_gameLogin = ActionButton("Sign in with BrickVerse", true, OnLoginPressed);
		ActionButton("Create a free account", false, OnRegisterPressed);
		Copy("Sign-in opens on BrickVerse. Return here when you’re done.", 12, "A0A5B0");
		var exit = new Button { Text = "Exit game", Flat = true };
		exit.AddThemeFontSizeOverride("font_size", 13);
		exit.Pressed += () => Globals.Singleton.Quit();
		stack.AddChild(exit);
	}

	private static StyleBoxFlat Surface(string fill, string edge, int radius, int inset)
	{
		var style = new StyleBoxFlat { BgColor = new Color(fill), BorderColor = new Color(edge) };
		style.SetCornerRadiusAll(radius);
		style.SetBorderWidthAll(1);
		style.SetContentMarginAll(inset);
		return style;
	}

	private void OnRegisterPressed()
	{
		BVMobileAuthAPI.StartMobileAuth(register: true);
	}

	private void OnLoginPressed()
	{
		BVMobileAuthAPI.StartMobileAuth(register: false);
	}
}
