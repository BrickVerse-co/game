// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Threading;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Utils;

// One CEF process per application. Each view owns only its browser and texture.
internal sealed partial class EmbeddedBrowser : VBoxContainer
{
	private static Node? _runtime;
	private readonly CancellationTokenSource _lifetime = new();
	private readonly TextureRect _surface = new()
	{
		SizeFlagsVertical = SizeFlags.ExpandFill,
		ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
		StretchMode = TextureRect.StretchModeEnum.Scale,
		MouseFilter = MouseFilterEnum.Stop,
		FocusMode = FocusModeEnum.All,
	};
	private readonly Label _status = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
	private Button _stop = null!;
	private bool _starting;
	private bool _loading;
	private string _retryUrl = "";
	private ulong _started;
	private string _home = "";
	private string _origin = "";
	private int _fps;
	private bool _clipboard;
	internal Node? Browser { get; private set; }
	internal event Action<Node>? Created;
	internal event Action<Node>? Loaded;
	internal event Action<Node, Uri>? TrustedPageLoaded;
	internal event Action? Navigating;
	internal Func<Uri, bool>? AllowNavigation { get; set; }

	internal void Configure(string home, int fps, bool clipboard = false)
	{
		_home = home;
		_origin = new Uri(home).GetLeftPart(UriPartial.Authority);
		_fps = fps;
		_clipboard = clipboard;
		SizeFlagsVertical = SizeFlags.ExpandFill;
		SizeFlagsHorizontal = SizeFlags.ExpandFill;
	}

	public override void _Ready()
	{
		var bar = new HBoxContainer { CustomMinimumSize = new(0, 32) };
		AddChild(bar);
		Button ControlButton(string text, string tip, Action action)
		{
			var button = new Button { Text = text, TooltipText = tip, FocusMode = FocusModeEnum.None };
			if (HasThemeStylebox("normal", "CreatorRailButton"))
			{
				button.ThemeTypeVariation = "CreatorIconButton";
				button.CustomMinimumSize = new(32, 30);
				button.Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/" +
					(text == "Refresh" ? "rotate-cw" : text == "Home" ? "house" : "square") + ".svg");
				button.Text = "";
			}
			button.Pressed += action;
			bar.AddChild(button);
			return button;
		}
		ControlButton("Refresh", "Reload this page (Ctrl+R or F5)", () => Navigate(false));
		ControlButton("Home", "Return to the start page", () => Navigate(true));
		_stop = ControlButton("Stop", "Stop loading", Stop);
		var address = new Label
		{
			Text = new Uri(_home).Host, SizeFlagsHorizontal = SizeFlags.ExpandFill,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			HorizontalAlignment = HorizontalAlignment.Right,
		};
		address.ThemeTypeVariation = "CreatorMutedLabel";
		bar.AddChild(address);
		AddChild(_status);
		AddChild(_surface);
		_surface.GuiInput += Forward;
		_surface.Resized += Resize;
		VisibilityChanged += SyncVisibility;
		Callable.From(Start).CallDeferred();
	}

	private static Node Runtime(Window root)
	{
		if (IsInstanceValid(_runtime)) return _runtime!;
		var cef = ClassDB.Instantiate("GdCEF").AsGodotObject() as Node
			?? throw new InvalidOperationException("Browser runtime unavailable.");
		root.AddChild(cef);
		if (!cef.Call("initialize", new Godot.Collections.Dictionary
			{
				["enable_media_stream"] = true, ["remote_debugging_port"] = 0, ["log_severity"] = "warning",
			}).AsBool())
		{
			string error = cef.Call("get_error").AsString();
			cef.QueueFree();
			throw new InvalidOperationException(error);
		}
		_runtime = cef;
		void Shutdown()
		{
			Globals.BeforeQuit -= Shutdown;
			if (_runtime != cef) return;
			_runtime = null;
			if (IsInstanceValid(cef)) cef.Call("shutdown");
		}
		Globals.BeforeQuit += Shutdown;
		cef.TreeExiting += Shutdown;
		return cef;
	}

	private async void Start()
	{
		if (_starting || !IsInsideTree() || _lifetime.IsCancellationRequested) return;
		_starting = true;
		ShowStatus("Preparing browser…");
		try
		{
			if (!ClassDB.ClassExists("GdCEF"))
			{
				string manifest = await ForgeCefInstaller.EnsureInstalledAsync(progress =>
					Callable.From(() =>
					{
						if (_starting && !_lifetime.IsCancellationRequested && progress.HasValue)
							ShowStatus($"Downloading browser… {progress.Value:P0}");
					}).CallDeferred(), _lifetime.Token);
				if (_lifetime.IsCancellationRequested) return;
				if (!ClassDB.ClassExists("GdCEF")) GDExtensionManager.LoadExtension(manifest);
			}
			if (!ClassDB.ClassExists("GdCEF")) throw new InvalidOperationException("gdCEF unavailable.");
			var runtime = Runtime(GetTree().Root);
			BeginLoad();
			Browser = runtime.Call("create_browser", _home, _surface, new Godot.Collections.Dictionary
			{
				["javascript"] = true, ["javascript_access_clipboard"] = _clipboard, ["frame_rate"] = _fps,
			}).AsGodotObject() as Node ?? throw new InvalidOperationException("Browser creation failed.");
			Browser.Connect("on_page_loaded", Callable.From<long, Node>(PageLoaded));
			Browser.Connect("on_page_failed_loading", Callable.From<long, string, Node>(PageFailed));
			Created?.Invoke(Browser);
			_stop.Disabled = false;
			SyncVisibility();
		}
		catch (Exception ex)
		{
			if (!_lifetime.IsCancellationRequested)
			{
				CloseBrowser();
				Fail("Couldn’t start the browser. Select Refresh to retry.");
				GD.PushWarning(ex.Message);
			}
		}
		finally { _starting = false; }
	}

	private void ShowStatus(string message)
	{
		_status.Text = message;
		_status.Visible = message.Length != 0;
		_stop.Disabled = !IsInstanceValid(Browser);
	}

	private void BeginLoad()
	{
		_loading = true;
		_started = Time.GetTicksMsec();
		_surface.Show();
		Navigating?.Invoke();
		ShowStatus("Loading…");
	}

	private void Fail(string message)
	{
		_loading = false;
		ShowStatus(message);
	}

	private void Navigate(bool home)
	{
		if (_starting) return;
		if (!IsInstanceValid(Browser)) { Start(); return; }
		var browser = Browser!;
		string current = browser.Call("get_url").AsString();
		string target = home ? _home : Allowed(current) ? current : _retryUrl;
		if (!Allowed(target)) target = _home;
		BeginLoad();
		if (home || current != target || !browser.HasMethod("reload") || !browser.Call("reload").AsBool())
			browser.Call("load_url", target);
	}

	private bool Allowed(string address) => Uri.TryCreate(address, UriKind.Absolute, out var page)
		&& page.UserInfo.Length == 0
		&& (page.GetLeftPart(UriPartial.Authority) == _origin || AllowNavigation?.Invoke(page) == true);

	private void Stop()
	{
		if (!IsInstanceValid(Browser)) return;
		Browser!.Call("stop_loading");
		Fail("Loading stopped. Select Refresh to retry.");
	}

	public override void _Process(double delta)
	{
		if (_loading && Time.GetTicksMsec() - _started > 30000 && _status.Text == "Loading…")
			ShowStatus("Still loading. Select Refresh or Home to try again.");
	}

	private void PageLoaded(long status, Node browser)
	{
		if (browser != Browser || _lifetime.IsCancellationRequested) return;
		string address = browser.Call("get_url").AsString();
		if (Allowed(address)) _retryUrl = address;
		if (status < 200 || status >= 400)
		{
			Fail($"Page unavailable ({status}). Select Refresh to retry.");
			return;
		}
		if (!Allowed(address))
		{
			Fail("Navigation left this service. Select Home to return.");
			_surface.Hide();
			return;
		}
		_loading = false;
		ShowStatus("");
		_surface.Show();
		TrustedPageLoaded?.Invoke(browser, new Uri(address));
		if (new Uri(address).GetLeftPart(UriPartial.Authority) == _origin)
			Loaded?.Invoke(browser);
	}

	private void PageFailed(long code, string message, Node browser)
	{
		if (browser != Browser || code == -3 || _lifetime.IsCancellationRequested) return;
		string address = browser.Call("get_url").AsString();
		if (Allowed(address)) _retryUrl = address;
		Fail($"Connection failed ({code}). Select Refresh to retry.");
	}

	private void SyncVisibility()
	{
		if (!IsInstanceValid(Browser)) return;
		bool visible = IsVisibleInTree();
		if (Browser!.HasMethod("set_hidden")) Browser.Call("set_hidden", !visible);
		else if (Browser.HasMethod("set_visible")) Browser.Call("set_visible", visible);
		if (visible) Callable.From(Resize).CallDeferred();
		else if (_surface.HasFocus()) _surface.ReleaseFocus();
	}

	private void Resize()
	{
		if (IsInstanceValid(Browser) && _surface.Size.X > 0 && _surface.Size.Y > 0)
			Browser!.Call("resize", _surface.Size);
	}

	private void Forward(InputEvent input)
	{
		if (!IsInstanceValid(Browser)) return;
		var browser = Browser!;
		if (input is InputEventMouseMotion motion)
			browser.Call("set_mouse_moved", (long)motion.Position.X, (long)motion.Position.Y);
		else if (input is InputEventMouseButton mouse)
		{
			_surface.GrabFocus();
			if (mouse.Pressed && mouse.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
				browser.Call("set_mouse_wheel_vertical", mouse.ButtonIndex == MouseButton.WheelUp ? 2L : -2L,
					mouse.ShiftPressed, mouse.CtrlPressed, mouse.AltPressed);
			else if (mouse.ButtonIndex is MouseButton.Left or MouseButton.Right or MouseButton.Middle)
				browser.Call("set_mouse_" + mouse.ButtonIndex.ToString().ToLowerInvariant() + (mouse.Pressed ? "_down" : "_up"));
		}
		else if (input is InputEventKey key && _surface.HasFocus())
		{
			if (key.Keycode == Key.F5 || (key.CtrlPressed && key.Keycode == Key.R))
			{
				if (key.Pressed && !key.Echo) Navigate(false);
				_surface.AcceptEvent();
				return;
			}
			browser.Call("set_key_pressed", (long)(key.Unicode != 0 ? key.Unicode : (uint)key.Keycode),
				key.Pressed, key.ShiftPressed, key.AltPressed, key.CtrlPressed || key.MetaPressed);
		}
	}

	private void CloseBrowser()
	{
		var browser = Browser;
		Browser = null;
		if (IsInstanceValid(browser) && IsInstanceValid(_runtime) && browser!.HasMethod("close"))
			browser.Call("close");
	}

	public override void _ExitTree()
	{
		_lifetime.Cancel();
		VisibilityChanged -= SyncVisibility;
		CloseBrowser();
	}
}
