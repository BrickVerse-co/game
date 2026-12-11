using System;
using System.Threading;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;

namespace BrickVerse.Client.UI.Capture;

public sealed partial class ClipStudioWindow : Window
{
	private static ClipStudioWindow? _open;
	private readonly CancellationTokenSource _lifetime = new();
	private Node? _cef;
	private bool _ownsCef;
	private Node? _browser;
	private string _url = "";
	private string? _recording;
	private Label _status = null!;

	internal static void Open(Node owner, string source, string? game, string? recording)
	{
		if (IsInstanceValid(_open))
		{
			_open!.GrabFocus();
			return;
		}
		string url = Globals.MainEndpoint.PathJoin("/feed/clips?create=1&source=" + source
			+ (game != null ? "&game=" + Uri.EscapeDataString(game) : ""));
		var window = new ClipStudioWindow { _url = url, _recording = recording, Title = "BrickVerse Clip Studio", Size = new Vector2I(1150, 760) };
		_open = window;
		owner.AddChild(window);
		window.PopupCenteredClamped();
	}

	public override async void _Ready()
	{
		CloseRequested += QueueFree;
		var content = new VBoxContainer();
		AddChild(content);
		content.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		var bar = new HBoxContainer();
		content.AddChild(bar);
		if (_recording != null)
		{
			var reveal = new Button { Text = "Show saved MP4" };
			reveal.Pressed += () => OS.ShellShowInFileManager(_recording);
			bar.AddChild(reveal);
		}
		var external = new Button { Text = "Open in browser" };
		external.Pressed += () => OS.ShellOpen(_url);
		bar.AddChild(external);
		_status = new Label { Text = "Preparing Clip Studio…" };
		content.AddChild(_status);
		var surface = new TextureRect
		{
			SizeFlagsVertical = Control.SizeFlags.ExpandFill,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.Scale,
			MouseFilter = Control.MouseFilterEnum.Stop,
			FocusMode = Control.FocusModeEnum.All,
		};
		content.AddChild(surface);
		try
		{
			if (!ClassDB.ClassExists("GdCEF"))
			{
				string manifest = await ForgeCefInstaller.EnsureInstalledAsync(_ => { }, _lifetime.Token);
				if (_lifetime.IsCancellationRequested) return;
				GDExtensionManager.LoadExtension(manifest);
			}
			if (!ClassDB.ClassExists("GdCEF"))
				throw new InvalidOperationException("gdCEF is unavailable.");
#if CREATOR
			_cef = BrickVerse.Creator.UI.ForgeTab.SharedCef;
#endif
			if (!IsInstanceValid(_cef))
			{
			_cef = ClassDB.Instantiate("GdCEF").AsGodotObject() as Node
				?? throw new InvalidOperationException("gdCEF could not start.");
			AddChild(_cef);
			var options = new Godot.Collections.Dictionary { ["remote_debugging_port"] = 0, ["log_severity"] = "warning" };
			if (!_cef.Call("initialize", options).AsBool())
				throw new InvalidOperationException("The embedded browser is unavailable.");
			_ownsCef = true;
			}
			_browser = _cef.Call("create_browser", _url, surface,
				new Godot.Collections.Dictionary { ["javascript"] = true, ["frame_rate"] = 30 }).AsGodotObject() as Node
				?? throw new InvalidOperationException("The embedded browser could not open Clip Studio.");
			_browser.Connect("on_page_loaded", Callable.From<long, Node>((_, browser) =>
			{
				string address = browser.Call("get_url").AsString();
				if (!Uri.TryCreate(address, UriKind.Absolute, out var page) ||
					page.GetLeftPart(UriPartial.Authority) != new Uri(_url).GetLeftPart(UriPartial.Authority))
					browser.Call("load_url", _url);
			}));
			surface.GuiInput += input => Forward(input, surface);
			surface.Resized += () =>
			{
				if (surface.Size.X > 0 && surface.Size.Y > 0)
					_browser?.Call("resize", surface.Size);
			};
			_status.Hide();
		}
		catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
		catch (Exception error)
		{
			if (!_lifetime.IsCancellationRequested)
				_status.Text = error.Message + " Use Open in browser to continue.";
		}
	}

	private void Forward(InputEvent input, TextureRect surface)
	{
		if (_browser == null) return;
		if (input is InputEventMouseMotion motion)
			_browser.Call("set_mouse_moved", (long)motion.Position.X, (long)motion.Position.Y);
		else if (input is InputEventMouseButton button)
		{
			surface.GrabFocus();
			if (button.ButtonIndex == MouseButton.Left)
				_browser.Call(button.Pressed ? "set_mouse_left_down" : "set_mouse_left_up");
			else if (button.Pressed && button.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
				_browser.Call("set_mouse_wheel_vertical", button.ButtonIndex == MouseButton.WheelUp ? 2L : -2L,
					button.ShiftPressed, button.CtrlPressed, button.AltPressed);
		}
		else if (input is InputEventKey key && surface.HasFocus())
			_browser.Call("set_key_pressed", (long)(key.Unicode != 0 ? key.Unicode : (uint)key.Keycode),
				key.Pressed, key.ShiftPressed, key.AltPressed, key.CtrlPressed || key.MetaPressed);
	}

	public override void _ExitTree()
	{
		_lifetime.Cancel();
		if (IsInstanceValid(_browser) && _browser!.HasMethod("close"))
			_browser.Call("close");
		if (_ownsCef && IsInstanceValid(_cef))
			_cef!.Call("shutdown");
		_open = null;
	}
}
