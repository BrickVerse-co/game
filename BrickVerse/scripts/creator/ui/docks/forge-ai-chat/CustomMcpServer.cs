using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Collections.Generic;
using BrickVerse.Datamodel.Creator;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace BrickVerse.Creator.UI;

/// <summary>Loopback Streamable HTTP MCP endpoint for external developer tools.</summary>
public sealed partial class CustomMcpServer : Control
{
	private sealed record PendingRequest(string Body, ForgeMcpServer Server, CancellationToken Token,
		TaskCompletionSource<string?> Completion);
	private readonly ConcurrentDictionary<string, ForgeMcpServer> _sessions = new();
	private readonly Queue<string> _activity = new();
	private bool _readOnly;
	private string _startError = "";
	private Window? _window;
	private ItemList? _log;
	private Label? _world;
	private CheckBox? _inspectOnly;

	private static CustomMcpServer? _instance;
	private readonly ConcurrentQueue<PendingRequest> _requests = new();
	private ForgeMcpServer _legacy = new();
	private string _token = "";
	private HttpListener? _listener;
	private CancellationTokenSource? _lifetime;
	private Task? _listenTask;
	private int _port;
	private Label? _status;
	private LineEdit? _url;
	private TextEdit? _config;
	private string _configText = "";
	private CheckButton? _reveal;
	private OptionButton? _clientFormat;

	internal static bool Running => _instance?._listener?.IsListening == true;
	internal static int SessionCount => _instance?._sessions.Count ?? 0;

	public static void Open()
	{
		if (_instance == null || !IsInstanceValid(_instance))
		{
			_instance = new CustomMcpServer { Name = "CustomMcpServer" };
			Menu.Singleton.AddChild(_instance);
		}
		_instance.ShowWindow();
	}

	public override void _Ready()
	{
		Visible = false;
		SetProcess(true);
	}

	public override void _Process(double delta)
	{
		for (int count = 0; count < 4 && _requests.TryDequeue(out var request); count++)
			if (!request.Token.IsCancellationRequested) HandleOnMainThread(request);
		if (IsInstanceValid(_world))
		{
			string project = CreatorService.CurrentSession?.Metadata.ProjectName ?? "Open a world to use Creator tools";
			string text = $"{project}    ·    {_sessions.Count} sessions";
			if (_world!.Text != text) _world.Text = text;
		}
	}

	private async void HandleOnMainThread(PendingRequest request)
	{
		try
		{
			string? reply = await request.Server.HandleAsync(request.Body, this, request.Token);
			request.Completion.TrySetResult(reply);
			if (request.Token.IsCancellationRequested) return;
			using var json = JsonDocument.Parse(request.Body);
			var root = json.RootElement;
			if (!root.TryGetProperty("method", out var operation) || operation.ValueKind != JsonValueKind.String) return;
			string method = operation.GetString() ?? "";
			if (method == "tools/call" && root.TryGetProperty("params", out var parameters) &&
				parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("name", out var tool) &&
				tool.ValueKind == JsonValueKind.String) method = tool.GetString() ?? "";
			if (method.Length > 70) method = method[..70];
			string outcome = "OK";
			if (reply != null)
			{
				using var result = JsonDocument.Parse(reply);
				if (result.RootElement.TryGetProperty("error", out _) ||
					(result.RootElement.TryGetProperty("result", out var value) &&
					value.TryGetProperty("isError", out var error) && error.ValueKind == JsonValueKind.True))
					outcome = "Failed";
			}
			string line = $"{DateTime.Now:HH:mm:ss}    {outcome}    {method}";
			_activity.Enqueue(line);
			if (_activity.Count > 100) _activity.Dequeue();
			if (IsInstanceValid(_log))
			{
				_log!.AddItem(line);
				if (_log.ItemCount > 100) _log.RemoveItem(0);
				_log.Select(_log.ItemCount - 1);
				_log.EnsureCurrentIsVisible();
			}
		}
		catch (Exception error)
		{
			request.Completion.TrySetException(error);
		}
	}

	private void ShowWindow()
	{
		if (IsInstanceValid(_window))
		{
			_window!.GrabFocus();
			return;
		}
		var window = new Window
		{
			Title = "Creator MCP", Size = new(800, 550), MinSize = new(520, 380),
			Transient = true, Theme = CreatorService.Interface.Theme,
		};
		_window = window;
		window.CloseRequested += window.QueueFree;
		var surface = new PanelContainer();
		window.AddChild(surface);
		surface.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		var margin = new MarginContainer();
		surface.AddChild(margin);
		foreach (string edge in new[] { "top", "bottom", "left", "right" })
			margin.AddThemeConstantOverride("margin_" + edge, 18);
		var layout = new VBoxContainer();
		margin.AddChild(layout);
		layout.AddThemeConstantOverride("separation", 10);
		var header = new HBoxContainer();
		layout.AddChild(header);
		_status = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, ThemeTypeVariation = "CreatorSection" };
		header.AddChild(_status);
		var toggle = new Button { Text = _listener == null ? "Start server" : "Stop server" };
		toggle.ThemeTypeVariation = "CreatorPrimaryButton";
		toggle.Pressed += () =>
		{
			if (_listener == null) StartServer();
			else StopServer();
			toggle.Text = _listener == null ? "Start server" : "Stop server";
			RefreshWindow();
		};
		header.AddChild(toggle);
		_world = new Label { ThemeTypeVariation = "CreatorMutedLabel" };
		layout.AddChild(_world);
		var tabs = new TabContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
		layout.AddChild(tabs);
		VBoxContainer Page(string name)
		{
			var page = new VBoxContainer { Name = name };
			page.AddThemeConstantOverride("separation", 10);
			tabs.AddChild(page);
			return page;
		}
		var connection = Page("Connection");
		_inspectOnly = new CheckBox { Text = "Read-only access", ButtonPressed = _readOnly };
		connection.AddChild(_inspectOnly);
		connection.AddChild(new Label
		{
			Text = "Local clients can inspect the active world. Editing requires full access. Shell commands require approval.",
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
		});
		var address = new HBoxContainer();
		connection.AddChild(address);
		_url = new LineEdit { Editable = false, Secret = true, SizeFlagsHorizontal = SizeFlags.ExpandFill };
		address.AddChild(_url);
		var reveal = new CheckButton { Text = "Show URL" };
		_reveal = reveal;
		reveal.Toggled += show =>
		{
			_url.Secret = !show;
			RefreshWindow();
		};
		address.AddChild(reveal);
		var copyUrl = new Button { Text = "Copy URL" };
		copyUrl.Pressed += () => DisplayServer.ClipboardSet(_url.Text);
		address.AddChild(copyUrl);
		var actions = new HBoxContainer();
		connection.AddChild(actions);
		_clientFormat = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		foreach (string name in new[] { "T3 Code / Codex TOML", "Codex CLI", "Cursor / JSON" })
			_clientFormat.AddItem(name);
		_clientFormat.ItemSelected += _ => RefreshWindow();
		actions.AddChild(_clientFormat);
		var copy = new Button { Text = "Copy config" };
		copy.Pressed += () => DisplayServer.ClipboardSet(_configText);
		actions.AddChild(copy);
		_config = new TextEdit { Editable = false, SizeFlagsVertical = SizeFlags.ExpandFill,
			WrapMode = TextEdit.LineWrappingMode.Boundary };
		connection.AddChild(_config);
		var tools = Page("Tools");
		var search = new LineEdit { PlaceholderText = "Search tools" };
		tools.AddChild(search);
		var list = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
		tools.AddChild(list);
		var details = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
		tools.AddChild(details);
		void RefreshTools()
		{
			list.Clear();
			details.Text = "";
			foreach (var tool in ForgeToolCatalog.Definitions)
			{
				var function = tool.Function;
				if (function.Name == "run_luau" || (_readOnly && !ForgeMcpServer.IsReadOnly(function.Name))) continue;
				if (!(function.Name + " " + function.Description).Contains(search.Text, StringComparison.OrdinalIgnoreCase)) continue;
				int index = list.AddItem(function.Name);
				list.SetItemMetadata(index, function.Description);
			}
			if (!_readOnly && OperatingSystem.IsWindows() && "run_shell".Contains(search.Text, StringComparison.OrdinalIgnoreCase))
				list.SetItemMetadata(list.AddItem("run_shell"), "Requires approval for each command.");
		}
		_inspectOnly.Toggled += enabled => { _readOnly = enabled; RefreshTools(); };
		search.TextChanged += _ => RefreshTools();
		list.ItemSelected += index => details.Text = list.GetItemMetadata((int)index).AsString();
		RefreshTools();
		var activity = Page("Activity");
		_log = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
		activity.AddChild(_log);
		foreach (string line in _activity) _log.AddItem(line);
		var clear = new Button { Text = "Clear activity" };
		clear.Pressed += () => { _activity.Clear(); _log.Clear(); };
		activity.AddChild(clear);
		AddChild(window);
		RefreshWindow();
		window.PopupCenteredClamped(window.Size);
	}

	private void RefreshWindow()
	{
		if (_status == null || _url == null || _config == null || _clientFormat == null)
			return;
		var endpoint = _listener == null ? "" : $"http://127.0.0.1:{_port}/mcp?token={_token}";
		_status.Text = _listener == null ? "MCP server   ·   Stopped" : $"MCP server   ·   127.0.0.1:{_port}";
		if (_startError.Length != 0) _status.Text = _startError;
		_inspectOnly!.Disabled = _listener != null;
		_url.Text = endpoint;
		_url.PlaceholderText = "Start server to create a local endpoint";
		_configText = string.IsNullOrEmpty(endpoint)
			? "Start the server, then copy this client configuration."
			: _clientFormat.Selected switch
			{
				1 => $"codex mcp add brickverse-creator --url \"{endpoint}\"",
				0 => $"[mcp_servers.brickverse-creator]\nurl = \"{endpoint}\"",
				_ =>
					$"{{\n  \"mcpServers\": {{\n    \"brickverse-creator\": {{\n      \"url\": \"{endpoint}\"\n    }}\n  }}\n}}",
			};
		_config.Text = _reveal!.ButtonPressed || _token.Length == 0
			? _configText : _configText.Replace(_token, "••••••••");
	}

	private void StartServer()
	{
		if (_listener != null)
			return;
		_startError = "";
		try
		{
			using var probe = new TcpListener(IPAddress.Loopback, 0);
			probe.Start();
			_port = ((IPEndPoint)probe.LocalEndpoint).Port;
			probe.Stop();
			_token = Guid.NewGuid().ToString("N");
			_legacy = new ForgeMcpServer { ReadOnly = _readOnly };
			_lifetime = new CancellationTokenSource();
			_listener = new HttpListener();
			_listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
			_listener.Start();
			_listenTask = ListenAsync(_listener, _lifetime.Token);
		}
		catch (Exception error)
		{
			GD.PrintErr($"Custom MCP server failed: {error.Message}");
			StopServer();
			_startError = "Could not start the local server. Try again.";
		}
	}

	private async Task ListenAsync(HttpListener listener, CancellationToken cancellation)
	{
		while (!cancellation.IsCancellationRequested)
		{
			try
			{
				_ = HandleHttpAsync(await listener.GetContextAsync(), cancellation);
			}
			catch (Exception) when (cancellation.IsCancellationRequested || !listener.IsListening)
			{
				break;
			}
			catch (Exception error)
			{
				GD.PrintErr($"Custom MCP listener error: {error.Message}");
			}
		}
	}

	private async Task HandleHttpAsync(HttpListenerContext context, CancellationToken cancellation)
	{
		try
		{
			context.Response.Headers["MCP-Protocol-Version"] = "2025-06-18";
			if (context.Request.Headers["Origin"] != null)
			{
				context.Response.StatusCode = 403;
				return;
			}
			if (context.Request.HttpMethod == "DELETE" && context.Request.Url?.AbsolutePath == "/mcp" &&
				context.Request.QueryString["token"] == _token)
			{
				string? session = context.Request.Headers["Mcp-Session-Id"];
				context.Response.StatusCode = session != null && _sessions.TryRemove(session, out _) ? 204 : 404;
				return;
			}
			if (
				context.Request.HttpMethod != "POST"
				|| context.Request.Url?.AbsolutePath != "/mcp"
				|| context.Request.QueryString["token"] != _token
			)
			{
				context.Response.StatusCode = 404;
				return;
			}
			if (context.Request.ContentLength64 > 262144)
			{
				context.Response.StatusCode = 413;
				return;
			}
			using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
			char[] buffer = new char[262145];
			int length = await reader.ReadBlockAsync(buffer.AsMemory(), cancellation);
			if (length > 262144)
			{
				context.Response.StatusCode = 413;
				return;
			}
			string body = new(buffer, 0, length);
			string? sessionId = context.Request.Headers["Mcp-Session-Id"];
			ForgeMcpServer server = _legacy;
			using var document = JsonDocument.Parse(body);
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				context.Response.StatusCode = 400;
				return;
			}
			if (document.RootElement.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String && method.GetString() == "initialize")
			{
				if (_sessions.Count >= 32)
				{
					context.Response.StatusCode = 503;
					return;
				}
				sessionId = Guid.NewGuid().ToString("N");
				server = new ForgeMcpServer { ReadOnly = _readOnly };
				_sessions[sessionId] = server;
				context.Response.Headers["Mcp-Session-Id"] = sessionId;
				_legacy = server;
			}
			else if (sessionId != null && !_sessions.TryGetValue(sessionId, out server!))
			{
				context.Response.StatusCode = 404;
				return;
			}
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
			timeout.CancelAfter(TimeSpan.FromMinutes(3));
			TaskCompletionSource<string?> completion = new(
				TaskCreationOptions.RunContinuationsAsynchronously
			);
			if (_requests.Count > 64)
			{
				context.Response.StatusCode = 429;
				return;
			}
			_requests.Enqueue(new PendingRequest(body, server, timeout.Token, completion));
			string? response = await completion.Task.WaitAsync(timeout.Token);
			if (response == null)
			{
				context.Response.StatusCode = 202;
				return;
			}
			byte[] bytes = Encoding.UTF8.GetBytes(response);
			context.Response.StatusCode = 200;
			context.Response.ContentType = "application/json";
			context.Response.ContentLength64 = bytes.Length;
			await context.Response.OutputStream.WriteAsync(bytes, cancellation);
		}
		catch (JsonException)
		{
			context.Response.StatusCode = 400;
		}
		catch (OperationCanceledException)
		{
			context.Response.StatusCode = 504;
		}
		catch (Exception error)
		{
			context.Response.StatusCode = 500;
			GD.PrintErr($"Custom MCP request failed: {error.Message}");
		}
		finally
		{
			context.Response.Close();
		}
	}

	private void StopServer()
	{
		_lifetime?.Cancel();
		_sessions.Clear();
		_token = "";
		while (_requests.TryDequeue(out var pending)) pending.Completion.TrySetCanceled();
		try
		{
			_listener?.Stop();
			_listener?.Close();
		}
		catch { }
		_listener = null;
		_lifetime?.Dispose();
		_lifetime = null;
		_listenTask = null;
	}

	public override void _ExitTree()
	{
		StopServer();
		if (ReferenceEquals(_instance, this))
			_instance = null;
		base._ExitTree();
	}
}
