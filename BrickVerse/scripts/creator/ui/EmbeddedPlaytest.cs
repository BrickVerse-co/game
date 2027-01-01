// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using BrickVerse.Client;
using BrickVerse.Client.Settings;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Formats;
using BrickVerse.Schemas.Debugger;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.UI;

internal sealed partial class EmbeddedPlaytest : Control
{
	private readonly WorldContainer _editor;
	private readonly int _playerCount;
	private readonly List<ClientEntry> _entries = [];
	private readonly List<PlayerViewport> _players = [];
	private readonly bool _lowPower = OS.LowProcessorUsageMode;
	private readonly SubViewport.UpdateMode _editorUpdate;
	private readonly bool _editorInputDisabled;
	private readonly Input.MouseModeEnum _mouseMode = Input.MouseMode;
	private readonly GridContainer _grid = new() { Columns = 1 };
	private bool _stopped;
	private bool _loading;
	private PlayerViewport? _focused;
	internal event Action? StopRequested;

	internal EmbeddedPlaytest(WorldContainer editor, int playerCount)
	{
		_editor = editor;
		_playerCount = Math.Clamp(playerCount, 1, 4);
		_editorUpdate = editor.RenderViewport.RenderTargetUpdateMode;
		_editorInputDisabled = editor.RenderViewport.GuiDisableInput;
	}

	internal async Task StartAsync(string project, string entry, Vector3? spawn)
	{
		_editor.Playtesting = true;
		_editor.RenderViewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
		_editor.RenderViewport.GuiDisableInput = true;
		_editor.AddChild(this);
		SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		OS.LowProcessorUsageMode = false;
		_editor.TreeExiting += RequestStop;
		VisibilityChanged += OnVisibilityChanged;
		AddChild(_grid);
		_grid.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_grid.Columns = _playerCount > 1 ? 2 : 1;

		string file = Path.Combine(Path.GetTempPath(), "bv_test_" + Guid.NewGuid().ToString("N") + ".zip");
		var overlay = CreatorService.Interface.LoadOverlay;
		_loading = true;
		try
		{
			await PackedFormat.PackProjectToFile(project, file,
				overlay.CreateProgressReporter("Starting local test..."));
			if (_stopped)
				return;

			var settings = new ClientSettingsService();
			AddChild(settings);
			settings.InitPlaytest();

			// The server owns a separate physics world and never renders to the editor.
			var simulation = new SubViewport
			{
				World3D = new World3D(),
				RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
				GuiDisableInput = true,
				Size = new Vector2I(2, 2),
			};
			AddChild(simulation);
			var server = new ClientEntry();
			_entries.Add(server);
			simulation.AddChild(server);
			server.InitializePlaytest(true, Globals.TestUserIdStart, spawn);
			server.LeaveGameRequested += RequestStop;
			await DatamodelLoader.LoadWorldFile(server.Root, file, entry);
			if (_stopped)
				return;

			server.NetworkService.CreateServer(0);
			int port = server.NetworkService.NetInstance!.LocalPort;
			for (int i = 0; i < _playerCount; i++)
			{
				var client = Globals.CreateInstanceFromScene<ClientEntry>("res://scenes/client/client.tscn");
				_entries.Add(client);
				var view = new PlayerViewport(client);
				_players.Add(view);
				_grid.AddChild(view);
				client.InitializePlaytest(false, (i + 1).ToString(), null);
				client.LeaveGameRequested += RequestStop;
				view.FocusEntered += () => FocusPlayer(view);
				client.NetworkService.CreateClient("127.0.0.1", port);
			}
			_players[0].GrabFocus();
		}
		finally
		{
			_loading = false;
			if (_stopped)
				ReleaseWorlds();
			else
				overlay?.Hide();
			if (File.Exists(file))
				File.Delete(file);
		}
	}

	private void RequestStop() => StopRequested?.Invoke();

	private void FocusPlayer(PlayerViewport view)
	{
		_focused?.SetFocused(false);
		_focused = view;
		view.SetFocused(true);
	}

	private void OnVisibilityChanged()
	{
		if (!IsVisibleInTree())
		{
			_focused?.SetFocused(false);
			Input.MouseMode = Input.MouseModeEnum.Visible;
		}
		else if (_focused != null)
			_focused.GrabFocus();
	}

	internal void ApplyEmulation(MessageRuntimeDeviceEmulation state)
	{
		foreach (var view in _players)
			view.Client.Root.Input.ApplyCreatorEmulation(state);
	}

	internal void Stop()
	{
		_stopped = true;
		_editor.TreeExiting -= RequestStop;
		VisibilityChanged -= OnVisibilityChanged;
		_editor.Playtesting = false;
		_editor.RenderViewport.GuiDisableInput = _editorInputDisabled;
		_editor.RenderViewport.RenderTargetUpdateMode = _editorUpdate;
		OS.LowProcessorUsageMode = _lowPower;
		Input.MouseMode = _mouseMode;
		Hide();
		if (_loading)
			CreatorService.Interface.LoadOverlay?.Hide();
		else
			ReleaseWorlds();
		if (_editor.IsVisibleInTree())
			_editor.GrabFocus();
	}

	private void ReleaseWorlds()
	{
		// Deliver shutdown callbacks before tearing down the server's script state.
		if (_entries.Count != 0 && _entries[0].Root.IsLoaded)
			_entries[0].Root.Players.InvokeShutdownPlayerRemoved();
		for (int index = _entries.Count - 1; index >= 0; index--)
		{
			var entry = _entries[index];
			entry.LeaveGameRequested -= RequestStop;
			entry.NetworkService?.DisconnectSelf("Playtest ended");
			// UI exit handlers still need the player, stats and input services.
			entry.GetParent()?.RemoveChild(entry);
			if (!entry.Root.IsDeleted)
				entry.Root.ForceDelete();
			entry.QueueFree();
		}
		_entries.Clear();
		QueueFree();
	}
}

internal sealed partial class PlayerViewport : SubViewportContainer
{
	internal ClientEntry Client { get; }
	private readonly SubViewport _viewport;

	internal PlayerViewport(ClientEntry client)
	{
		Client = client;
		Stretch = true;
		FocusMode = FocusModeEnum.All;
		MouseFilter = MouseFilterEnum.Stop;
		SizeFlagsHorizontal = SizeFlags.ExpandFill;
		SizeFlagsVertical = SizeFlags.ExpandFill;
		_viewport = new SubViewport
		{
			World3D = new World3D(),
			HandleInputLocally = true,
			RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible,
			Msaa3D = Viewport.Msaa.Msaa4X,
			AudioListenerEnable3D = false,
		};
		AddChild(_viewport);
		_viewport.AddChild(client);
		FocusExited += () => SetFocused(false);
	}

	internal void SetFocused(bool focused)
	{
		Client.SetPlaytestFocus(focused);
		_viewport.AudioListenerEnable3D = focused;
	}

	public override bool _PropagateInputEvent(InputEvent input) => false;

	public override void _GuiInput(InputEvent input)
	{
		if (input is InputEventMouseButton { Pressed: true })
			GrabFocus();
		if (input is not InputEventKey)
			Forward(input);
	}

	public override void _UnhandledKeyInput(InputEvent input)
	{
		if (HasFocus() && !input.IsAction("stop_playtest"))
			Forward(input);
	}

	private void Forward(InputEvent input)
	{
		_viewport.PushInput(input, true);
		if (Client.IsNetEssentialsReady)
			Client.Root.Input.OnInput(input);
		AcceptEvent();
	}
}
