// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Text.Json;
using BrickVerse.Datamodel;
using BrickVerse.Creator.Utils;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;

namespace BrickVerse.Creator.UI;

/// <summary>The shared Forge web application hosted through gdCEF.</summary>
public partial class ForgeTab : VBoxContainer
{
	private const string DefaultDockIconPath =
		"res://assets/textures/datamodel/forge-robot-chat.svg";
	private const string ThinkingDockIconPath =
		"res://assets/textures/datamodel/forge-robot-chat-think.svg";
	private const string DoneDockIconPath =
		"res://assets/textures/datamodel/forge-robot-chat-done-thinking.svg";

	public static string ForgeUrl =>
		Uri.TryCreate(Globals.ApiEndpoint, UriKind.Absolute, out var api)
		&& api.Scheme == "https"
		&& api.Host == "api.brickverse.gg"
			? "https://brickverse.gg/forge-ai-chat?creator_landing=1"
			: "http://localhost:3000/forge-ai-chat?creator_landing=1";

	private readonly System.Threading.CancellationTokenSource _lifetime = new();
	private string _bridgeToken = Guid.NewGuid().ToString("N");
	private readonly ForgeMcpServer _mcp = new();
	private string _forgeOrigin = "";
	private EmbeddedBrowser _view = null!;
	private Node? _browser => _view?.Browser;
	private bool _shuttingDown;
	public World? Root => World.Current;

	public override void _Ready()
	{
		SetDockIconState("idle");
		_forgeOrigin = new Uri(ForgeUrl).GetLeftPart(UriPartial.Authority);
		_view = new EmbeddedBrowser();
		_view.Configure(ForgeUrl, 60, clipboard: true);
		_view.AllowNavigation = IsBrickVerseLogin;
		_view.Navigating += () =>
		{
			_loginAttempted = false;
			_bridgeToken = Guid.NewGuid().ToString("N");
			SetDockIconState("idle");
		};
		_view.Created += browser =>
		{
			if (!browser.Call("register_method", this, nameof(ReceiveForgeMessage)).AsBool())
				throw new InvalidOperationException("Forge tooling bridge registration failed.");
			if (!browser.Call("register_method", this, nameof(ReceiveForgeConsole)).AsBool())
				GD.PrintErr("Forge could not register CEF console forwarding.");
		};
		_view.TrustedPageLoaded += TrySignIn;
		_view.Loaded += HandlePageLoaded;
		AddChild(_view);
	}

	internal static bool IsBrickVerseLogin(Uri page)
	{
		if (page.Scheme != Uri.UriSchemeHttps || !page.IsDefaultPort || page.UserInfo.Length != 0 ||
			page.Host is not ("brickverse.gg" or "www.brickverse.gg" or "auth.brickverse.gg"))
			return false;
		string path = page.AbsolutePath;
		return path == "/auth" || path.StartsWith("/auth/", StringComparison.Ordinal)
			|| path == "/oauth/authorize" || path == "/forge-ai-chat"
			|| path.StartsWith("/forge-ai-chat/", StringComparison.Ordinal);
	}

	private bool _loginAttempted;

	private async void TrySignIn(Node browser, Uri page)
	{
		if (_loginAttempted || !CreatorAPI.IsUserAuthenticated ||
			!(page.AbsolutePath == "/auth/login" || page.AbsolutePath == "/auth/login/")) return;
		if (page.GetLeftPart(UriPartial.Authority) != _forgeOrigin && !IsBrickVerseLogin(page)) return;
		_loginAttempted = true;
		string account = CreatorAPI.UserID;
		try
		{
			string ticket = await CreatorAPI.RequestForgeTicket(_lifetime.Token);
			if (_shuttingDown || !IsInstanceValid(browser) || account != CreatorAPI.UserID ||
				browser.Call("get_url").AsString() != page.AbsoluteUri) return;
			string endpoint = Globals.ApiEndpoint.PathJoin("/v3/auth/creator-forge/redeem");
			string script = "(()=>{if(location.origin!==" + JsonSerializer.Serialize(page.GetLeftPart(UriPartial.Authority))
				+ "||location.pathname!=='/auth/login'&&location.pathname!=='/auth/login/')return;"
				+ "fetch(" + JsonSerializer.Serialize(endpoint)
				+ ",{method:'POST',credentials:'include',headers:{'Content-Type':'application/json'},"
				+ "body:JSON.stringify({ticket:" + JsonSerializer.Serialize(ticket) + "})})"
				+ ".then(r=>{if(r.ok)location.replace(" + JsonSerializer.Serialize(ForgeUrl) + ")}).catch(()=>{});})();";
			browser.Call("execute_javascript", script);
		}
		catch (Exception) when (_lifetime.IsCancellationRequested) { }
		catch (Exception)
		{
			GD.PushWarning("Forge automatic sign-in unavailable. Use the login page.");
		}
	}

	private void HandlePageLoaded(Node browser)
	{
		var script =
			"(()=>{if(location.origin!=="
			+ JsonSerializer.Serialize(_forgeOrigin)
			+ ")return;"
			+ "const bridge=window.__brickverseCreatorBridge??={listeners:new Set()};"
			+ "if(!window.brickverseCreatorToken)Object.defineProperty(window,'brickverseCreatorToken',{value:"
			+ JsonSerializer.Serialize(_bridgeToken)
			+ ",configurable:false});"
			+ "window.ipcMessage={addListener:(listener)=>bridge.listeners.add(listener),removeListener:(listener)=>bridge.listeners.delete(listener)};"
			+ "window.onIpcMessage=(message)=>bridge.listeners.forEach((listener)=>listener(String(message)));"
			+ "window.sendIpcMessage=(message)=>window.godotMethods.ReceiveForgeMessage(String(message));"
			+ "if(!window.__brickverseConsoleForwarded){window.__brickverseConsoleForwarded=true;const fmt=(args)=>args.map((v)=>{if(typeof v==='string')return v;try{return JSON.stringify(v)}catch{return String(v)}}).join(' ');for(const level of ['warn','error']){const original=console[level].bind(console);console[level]=(...args)=>{original(...args);try{window.godotMethods.ReceiveForgeConsole(level,fmt(args))}catch{}}}window.addEventListener('error',(e)=>{try{window.godotMethods.ReceiveForgeConsole('error',String(e.message||e.error||'Unhandled page error'))}catch{}});window.addEventListener('unhandledrejection',(e)=>{try{window.godotMethods.ReceiveForgeConsole('error','Unhandled promise rejection: '+fmt([e.reason]))}catch{}});}"
			+ "window.dispatchEvent(new Event('brickverseCreatorReady'));})();";
		browser.Call("execute_javascript", script);
	}

	public async void ReceiveForgeMessage(string message)
	{
		if (_shuttingDown || _browser is not { } browser || !IsInstanceValid(browser))
			return;
		try
		{
			if (message.Length > 262144)
				return;
			using var request = JsonDocument.Parse(message);
			if (
				!request.RootElement.TryGetProperty("_creatorToken", out var token)
				|| token.GetString() != _bridgeToken
			)
				return;
			if (
				request.RootElement.TryGetProperty("method", out var method)
				&& method.GetString() == "notifications/forge_chat_state"
			)
			{
				string state =
					request.RootElement.TryGetProperty("params", out var parameters)
					&& parameters.TryGetProperty("state", out var stateNode)
						? stateNode.GetString() ?? "idle"
						: "idle";
				SetDockIconState(state);
				return;
			}
			string tokenAtRequest = _bridgeToken;
			var reply = await _mcp.HandleAsync(message, this, _lifetime.Token);
			if (!_lifetime.IsCancellationRequested && reply != null && tokenAtRequest == _bridgeToken)
				Callable.From<string>(SendMcpReply).CallDeferred(reply);
		}
		catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
		catch (Exception ex)
		{
			ReportRecoverableError("Forge MCP request failed", ex);
		}
	}

	private void SetDockIconState(string state)
	{
		string iconPath = state switch
		{
			"thinking" => ThinkingDockIconPath,
			"done" => DoneDockIconPath,
			_ => DefaultDockIconPath,
		};
		Texture2D? icon = GD.Load<Texture2D>(iconPath);
		if (icon != null)
			Docking.DockManager.SetPanelIcon("Forge", icon);
	}

	public void ReceiveForgeConsole(string level, string message)
	{
		if (_shuttingDown || string.IsNullOrWhiteSpace(message))
			return;
		string text = message.Length > 4000 ? message[..4000] + "…" : message;
		if (level.Equals("error", StringComparison.OrdinalIgnoreCase))
			BV.PrintErr("Forge Web: ", text);
		else if (level.Equals("warn", StringComparison.OrdinalIgnoreCase))
			BV.PrintWarn("Forge Web: ", text);
	}

	private void SendMcpReply(string reply)
	{
		if (_shuttingDown || _browser is not { } browser || !IsInstanceValid(browser))
			return;
		try
		{
			browser.Call(
				"execute_javascript",
				"window.onIpcMessage?.(" + JsonSerializer.Serialize(reply) + ");"
			);
		}
		catch (Exception ex)
		{
			ReportRecoverableError("Forge MCP reply failed", ex);
		}
	}

	public override void _ExitTree()
	{
		_shuttingDown = true;
		_lifetime.Cancel();
		base._ExitTree();
	}

	private static void ReportRecoverableError(string context, Exception exception)
	{
		GD.PrintErr($"{context}: {exception.GetType().Name}: {exception.Message}");
	}

	public static string GetConsoleSnippet(int maxChars = 2000)
	{
		var label = DebugConsole.Singleton?.GetNodeOrNull<RichTextLabel>(
			"VBoxContainer/RichTextLabel"
		);
		var text = label?.Text?.Trim() ?? "";
		return text.Length <= maxChars ? text : text[^maxChars..];
	}
}
