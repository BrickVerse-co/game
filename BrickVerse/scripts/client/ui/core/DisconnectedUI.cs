// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using BrickVerse.Datamodel.Services;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;
using Code = BrickVerse.Datamodel.Services.NetworkService.DisconnectionCodeEnum;

namespace BrickVerse.Client.UI.Core;

public partial class DisconnectedUI : CanvasLayer
{
	private ClientEntry _entry = null!;
	private NetworkService? _network;
	private Button _retry = null!;
	private Label _detail = null!;
	private bool _joining;

	public override void _Ready()
	{
		Hide();
		if (GetParent() is not ClientEntry entry) return;
		_entry = entry;
		entry.NetworkEssentialsReady += ConnectNetwork;
	}

	private void ConnectNetwork()
	{
		if (_network != null) return;
		_network = _entry.NetworkService;
		_network.ClientDisconnected += OnClientDisconnected;
	}

	public override void _ExitTree()
	{
		if (_network != null) _network.ClientDisconnected -= OnClientDisconnected;
		if (_entry != null) _entry.NetworkEssentialsReady -= ConnectNetwork;
	}

	private void OnClientDisconnected(string reason, Code code)
	{
		if (!IsInsideTree() || Visible) return;
		Input.MouseMode = Input.MouseModeEnum.Visible;
		_entry.Root.Input.IsMenuOpened = true;
		bool transient = code is Code.ConnectionLost or Code.ConnectionFailure or Code.ConnectionTimeout
			or Code.ConnectTimeout or Code.StatusFetchFailure or Code.NetInstanceFailure
			or Code.WorldDataTransferInterrupted or Code.TransformSynchronizationInterrupted;
		bool reconnect = transient && !_entry.IsContained && _entry.Root.WorldID > 0;
		var backdrop = new ColorRect { Color = new Color(0, 0, 0, .56f) };
		AddChild(backdrop);
		backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		var center = new CenterContainer();
		backdrop.AddChild(center);
		center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		var card = new PanelContainer();
		center.AddChild(card);
		card.AddThemeStyleboxOverride("panel", UIGameMenu.Surface("181818F7", 7, 19, "424242"));
		void Resize() => card.CustomMinimumSize = new(Math.Min(440, center.Size.X - 24), 252);
		center.Resized += Resize;
		Resize();
		var stack = new VBoxContainer();
		stack.AddThemeConstantOverride("separation", 10);
		card.AddChild(stack);
		var header = new HBoxContainer();
		stack.AddChild(header);
		var title = UIGameMenu.Copy(transient ? "Connection lost" : "Disconnected", 20, font:
			GD.Load<Font>("res://assets/fonts/built-in/Geist-SemiBold.ttf"));
		title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		header.AddChild(title);
		var close = new Button { Text = "×", Flat = true, TooltipText = "Leave world" };
		close.Pressed += _entry.LeaveGame;
		header.AddChild(close);
		var summary = UIGameMenu.Copy(transient ? "We couldn't reach the game server." : reason, 15);
		summary.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		stack.AddChild(summary);
		_detail = UIGameMenu.Copy(transient ? "Check your connection and try again. Your world may still be running." : reason, 14, "AAAAAA");
		_detail.AutowrapMode = TextServer.AutowrapMode.WordSmart;
		_detail.Visible = transient;
		stack.AddChild(_detail);
		stack.AddChild(new Control { SizeFlagsVertical = Control.SizeFlags.ExpandFill });
		stack.AddChild(UIGameMenu.Copy("Code: " + System.Text.RegularExpressions.Regex.Replace(code.ToString(), "(?<!^)[A-Z]", "_$0").ToUpperInvariant(), 12, "AAAAAA"));
		var actions = new HBoxContainer();
		actions.AddThemeConstantOverride("separation", 20);
		stack.AddChild(actions);
		Button Action(string text, bool primary)
		{
			var button = new Button { Text = text, CustomMinimumSize = new(0, 40), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
			button.AddThemeFontOverride("font", GD.Load<Font>("res://assets/fonts/built-in/Geist-Medium.ttf"));
			button.AddThemeFontSizeOverride("font_size", 14);
			foreach (string state in new[] { "normal", "hover", "pressed" })
			{
				string color = primary ? (state == "normal" ? "F2F2F2" : "DDDDDD") : (state == "normal" ? "282828" : "343434");
				button.AddThemeStyleboxOverride(state, UIGameMenu.Surface(color, 7, 0, primary ? null : "424242"));
				button.AddThemeColorOverride(state == "normal" ? "font_color" : "font_" + state + "_color", new Color(primary ? "181818" : "F2F2F2"));
			}
			button.AddThemeColorOverride("font_focus_color", new Color(primary ? "181818" : "F2F2F2"));
			actions.AddChild(button);
			return button;
		}
		Action("Leave world", !reconnect).Pressed += _entry.LeaveGame;
		if (reconnect)
		{
			_retry = Action("Reconnect", true);
			_retry.Pressed += Reconnect;
		}
		Show();
	}

	private async void Reconnect()
	{
		if (_joining) return;
		_joining = _retry.Disabled = true;
		_detail.Text = "Requesting a new server connection…";
		try
		{
			var result = await BVAPI.RequestJoinGame(new() { PlaceID = _entry.Root.WorldID, IsBeta = true });
			if (!IsInstanceValid(this) || !IsInsideTree()) return;
			if (string.IsNullOrEmpty(result.Token)) throw new InvalidOperationException();
			if (Globals.Singleton.SwitchEntry(Globals.AppEntryEnum.Client) is ClientEntry client)
				client.Entry(new ClientEntry.ClientEntryData { Token = result.Token, ReturnToAppShell = _entry.ReturnToShell });
		}
		catch (Exception)
		{
			if (!IsInstanceValid(this) || !IsInsideTree()) return;
			_detail.Text = "Couldn’t reconnect. Check your connection and sign-in, then try again.";
			_joining = _retry.Disabled = false;
		}
	}
}
