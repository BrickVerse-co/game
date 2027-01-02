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
using World = BrickVerse.Datamodel.World;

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
	private bool _serverView;
	private PlayerViewport? _focused;
	private PlayerViewport? _server;
	private static EmbeddedPlaytest? _active;
	internal event Action? StopRequested;

	/// <summary>True while a playtest Client view owns the keyboard.</summary>
	internal static bool InputCaptured =>
		_active != null && _active._players.Exists(view => view.Captured);

	/// <summary>The visible playtest, once both of its views can be switched between.</summary>
	internal static EmbeddedPlaytest? Switchable =>
		_active is { _loading: false, _stopped: false } test && test.IsVisibleInTree() ? test : null;

	internal bool IsServerView => _serverView;

	/// <summary>The runtime world of the visible playtest's current Client or Server view.</summary>
	internal static bool TryGetViewedWorld(out World? world)
	{
		world = _active is { } test && test.IsVisibleInTree() ? test.ViewedWorld : null;
		return world is { IsDeleted: false };
	}

	private World? ViewedWorld =>
		_serverView ? _server?.Client.Root : _focused?.Client.Root;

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
		_active = this;
		_editor.World.CreatorContext.Selections.DeselectAll();

		var layout = new VBoxContainer();
		AddChild(layout);
		layout.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		layout.AddChild(_grid);
		_grid.SizeFlagsVertical = SizeFlags.ExpandFill;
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

			// The server owns a separate physics world and only renders in the Server view.
			var server = new ClientEntry();
			_entries.Add(server);
			_server = new PlayerViewport(server, isServer: true) { Visible = false };
			_server.CaptureRequested += Capture;
			layout.AddChild(_server);
			server.InitializePlaytest(true, Globals.TestUserIdStart, spawn);
			// Set before loading so loaded objects can be picked in the Server view.
			server.Root.LiveViewport = _server;
			server.LeaveGameRequested += RequestStop;
			await DatamodelLoader.LoadWorldFile(server.Root, file, entry);
			if (_stopped)
				return;

			server.NetworkService.CreateServer(0);
			var context = Globals.LoadInstance<CreatorContextService>(server.Root);
			context.NetworkParent = server.Root;
			context.Freelook.GDNode3D.GlobalTransform =
				_editor.World.CreatorContext.Freelook.Camera3D.GlobalTransform;
			server.Root.Environment.CurrentCamera = context.Freelook;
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
				view.CaptureRequested += Capture;
				client.NetworkService.CreateClient("127.0.0.1", port);
			}
			_players[0].GrabFocus();
			Capture(_players[0]);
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

	internal void SetServerView(bool server)
	{
		if (_serverView == server || _server == null || _stopped)
			return;
		ReleaseInput();
		_serverView = server;
		_grid.Visible = !server;
		_server.Visible = server;
		// Drop the old view's game focus and held keys now, so a later frame of the hidden
		// world cannot override the mouse mode chosen by the new one.
		foreach (ClientEntry entry in _entries)
		{
			if (entry.IsNetEssentialsReady && (entry.Root.LiveViewport != null) != server)
				entry.Root.Input.TryFocusCamera();
		}
		ShowViewedWorld();
		// Wait for the container to be laid out before routing input to it.
		Callable.From(CaptureViewed).CallDeferred();
	}

	private void CaptureViewed()
	{
		PlayerViewport? view = _serverView ? _server : _focused;
		if (_stopped || view == null || !view.IsVisibleInTree())
			return;
		view.GrabFocus();
		Capture(view);
	}

	private void Capture(PlayerViewport view)
	{
		foreach (PlayerViewport other in _players)
		{
			if (other != view)
				other.SetCaptured(false);
		}
		view.SetCaptured(true);

		if (view == _server || view == _focused)
			return;
		_focused?.SetAudible(false);
		_focused = view;
		view.SetAudible(true);
		ShowViewedWorld();
	}

	private void ReleaseInput()
	{
		foreach (PlayerViewport view in _players)
			view.SetCaptured(false);
		Input.MouseMode = Input.MouseModeEnum.Visible;
	}

	private void ShowViewedWorld()
	{
		if (!_stopped && TryGetViewedWorld(out World? world))
			Explorer.Singleton.ShowLive(world!);
	}

	private void OnVisibilityChanged()
	{
		if (!IsVisibleInTree())
		{
			ReleaseInput();
			_focused?.SetAudible(false);
			Explorer.Singleton.ShowEditor();
		}
		else if (_focused != null)
		{
			_focused.SetAudible(true);
			// Deferred: returning to the tab also re-selects the edited world.
			Callable.From(() =>
			{
				if (_stopped)
					return;
				ShowViewedWorld();
				CaptureViewed();
			}).CallDeferred();
		}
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
		if (_active == this)
			_active = null;
		foreach (ClientEntry entry in _entries)
			Explorer.Singleton.HideLive(entry.Root);
		Explorer.Singleton.ShowEditor();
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
	private readonly bool _isServer;

	/// <summary>
	/// Whether this view owns the keyboard. Tracked separately from GUI focus, which Godot
	/// removes from this control as soon as a text field inside the game takes focus.
	/// </summary>
	internal bool Captured { get; private set; }
	internal event Action<PlayerViewport>? CaptureRequested;

	internal PlayerViewport(ClientEntry client, bool isServer = false)
	{
		Client = client;
		_isServer = isServer;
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
	}

	public override void _EnterTree() => GetViewport().GuiFocusChanged += OnGuiFocusChanged;

	public override void _ExitTree() => GetViewport().GuiFocusChanged -= OnGuiFocusChanged;

	private void OnGuiFocusChanged(Control control)
	{
		if (control != this)
			SetCaptured(false);
	}

	// The Server view behaves like the editor viewport and never captures input.
	internal void SetCaptured(bool captured)
	{
		if (_isServer)
			return;
		Captured = captured;
		Client.SetPlaytestFocus(captured);
	}

	internal void SetAudible(bool audible) => _viewport.AudioListenerEnable3D = audible;

	public override bool _PropagateInputEvent(InputEvent input) => false;

	// Runs before GUI and shortcut handling, so a captured game consumes keys ahead of the Creator.
	public override void _Input(InputEvent input)
	{
		if (!IsVisibleInTree())
			return;

		bool mouseLocked = Captured && Input.MouseMode == Input.MouseModeEnum.Captured;
		if (mouseLocked && input is InputEventMouse mouse)
		{
			var centered = (InputEventMouse)mouse.Duplicate();
			centered.Position = Size / 2;
			Forward(centered);
			GetViewport().SetInputAsHandled();
			return;
		}

		// Server view input arrives through _GuiInput and _UnhandledKeyInput like the editor's.
		if (_isServer)
			return;

		if (
			input is InputEventMouseButton
			{
				Pressed: true,
				ButtonIndex: MouseButton.Left or MouseButton.Right or MouseButton.Middle,
			} button
		)
		{
			if (!GetGlobalRect().HasPoint(button.Position))
				SetCaptured(false);
			else if (!Captured)
			{
				GrabFocus();
				CaptureRequested?.Invoke(this);
			}
			return;
		}

		if (
			Captured
			&& input is InputEventKey or InputEventJoypadButton or InputEventJoypadMotion
			&& !input.IsAction("stop_playtest")
		)
		{
			Forward(input);
			GetViewport().SetInputAsHandled();
		}
	}

	public override void _GuiInput(InputEvent input)
	{
		if (_isServer && input is InputEventMouseButton { Pressed: true })
			GrabFocus();
		if (_isServer || input is not (InputEventKey or InputEventJoypadButton or InputEventJoypadMotion))
			Forward(input);
	}

	public override void _UnhandledKeyInput(InputEvent input)
	{
		if (_isServer && IsVisibleInTree())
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
