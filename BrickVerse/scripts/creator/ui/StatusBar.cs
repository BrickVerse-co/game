// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using BrickVerse.Client.WebAPI;
using BrickVerse.Creator.Utils;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Schemas.API;
using BrickVerse.Shared;
using Godot;
using SystemNetHttp = System.Net.Http;

namespace BrickVerse.Creator.UI;

public partial class StatusBar : Control
{
	[Export]
	private Label _titleLabel = null!;

	[Export]
	private Label _versionLabel = null!;

	[Export]
	private TextureRect _userAvatar = null!;

	[Export]
	private Label _userInfoLabel = null!;

	private readonly SystemNetHttp.HttpClient _http = new();

	public override void _Ready()
	{
		CreatorService.Interface.StatusBar = this;
		var metrics = GetNode<Label>("Labels/Metrics");
		var connection = GetNode<Label>("Labels/Connection");
		var labels = GetNode<HBoxContainer>("Labels");
		labels.AddThemeConstantOverride("separation", 12);
		var mcp = new Button
		{
			Flat = true, ThemeTypeVariation = "CreatorIconButton",
			TooltipText = "Open Creator MCP", FocusMode = FocusModeEnum.None,
		};
		mcp.AddThemeFontSizeOverride("font_size", 11);
		mcp.Pressed += CustomMcpServer.Open;
		labels.AddChild(mcp);
		labels.MoveChild(mcp, metrics.GetIndex());
		metrics.AddThemeFontSizeOverride("font_size", 11);
		_versionLabel.AddThemeFontSizeOverride("font_size", 11);
		void UpdateIndicators()
		{
			var team = TeamCreate.TeamCreateService.Instance;
			connection.Text = team?.Connected == true ? "●   Team Create connected"
				: team?.TeamCreateEnabled == true ? "●   Team Create connecting" : "●   Local session";
			connection.AddThemeColorOverride("font_color", new Color(team?.Connected == true ? "8FC6A6" : "A3A5AB"));
			connection.TooltipText = team?.LastConnectionError ?? "";
			bool running = CustomMcpServer.Running;
			mcp.Text = running ? $"●  MCP  {CustomMcpServer.SessionCount}" : "○  MCP off";
			mcp.AddThemeColorOverride("font_color", new Color(running ? "8FC6A6" : "A3A5AB"));
			double memory = Performance.GetMonitor(Performance.Monitor.MemoryStatic) / 1073741824.0;
			metrics.Text = $"{Engine.GetFramesPerSecond()} FPS   •   {memory:N1} GB";
		}
		UpdateIndicators();
		var timer = new Timer { WaitTime = 1, Autostart = true, IgnoreTimeScale = true };
		timer.Timeout += UpdateIndicators;
		AddChild(timer);
		_versionLabel.Text = $"Editor {Globals.AppVersion}";
		_versionLabel.TooltipText = string.IsNullOrWhiteSpace(Globals.BuildCommit)
			? "Build commit unavailable"
			: $"Git commit: {Globals.BuildCommit}";
		_ = UpdateBuildStatusAsync();

#if CREATOR
		CreatorAPI.UserAuthenticated += UpdateUserDisplay;

		if (CreatorAPI.CurrentUserInfo.HasValue)
			UpdateUserDisplay(CreatorAPI.CurrentUserInfo.Value);
#endif

		base._Ready();
	}

	private async System.Threading.Tasks.Task UpdateBuildStatusAsync()
	{
		try
		{
			using SystemNetHttp.HttpResponseMessage response = await _http.GetAsync(
				Globals.MainEndpoint.PathJoin("/api/v3/build-status")
			);
			if (!response.IsSuccessStatusCode || !IsInstanceValid(_versionLabel))
				return;

			using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(
				await response.Content.ReadAsStringAsync()
			);
			System.Text.Json.JsonElement creator = document
				.RootElement.GetProperty("services")
				.GetProperty("creator");
			string latest =
				creator.TryGetProperty("latestCommit", out System.Text.Json.JsonElement latestNode)
				&& latestNode.ValueKind == System.Text.Json.JsonValueKind.String
					? latestNode.GetString() ?? ""
					: "";
			string installed = Globals.BuildCommit;
			bool known =
				!string.IsNullOrWhiteSpace(installed) && !string.IsNullOrWhiteSpace(latest);
			bool current = known && (installed.StartsWith(latest) || latest.StartsWith(installed));
			string badge =
				!known ? "Unknown"
				: current ? "Latest"
				: "Outdated";
			_versionLabel.TooltipText += $"\n{badge}";
			_versionLabel.TooltipText +=
				$"\nLatest commit: {(string.IsNullOrWhiteSpace(latest) ? "unavailable" : latest)}";
		}
		catch (System.Exception error)
		{
			BV.PrintWarn("Could not check Creator build status: ", error.Message);
		}
	}

#if CREATOR
	private void UpdateCreatorUserDisplay()
	{
		if (!CreatorAPI.CurrentUserInfo.HasValue)
			return;

		UpdateUserDisplay(CreatorAPI.CurrentUserInfo.Value);
	}
#endif

	private async void UpdateUserDisplay(OpenIdUserInfoResponse me)
	{
		string username = !string.IsNullOrWhiteSpace(me.PreferredUsername)
			? me.PreferredUsername
			: me.Name;

		string userId = me.Sub;

		if (_userInfoLabel != null)
			_userInfoLabel.Text = $"{username} ({userId})";

		if (_userAvatar == null)
			return;

		try
		{
			string thumbUrl = !string.IsNullOrWhiteSpace(me.Picture) ? me.Picture : me.HeadshotUrl;

			if (string.IsNullOrWhiteSpace(thumbUrl))
				thumbUrl = Globals.ApiEndpoint.PathJoin($"/v3/user/{userId}/thumbnail?size=48");

			using SystemNetHttp.HttpResponseMessage resp = await _http.GetAsync(thumbUrl);

			if (!resp.IsSuccessStatusCode)
				return;

			byte[] data = await resp.Content.ReadAsByteArrayAsync();

			Image img = new();

			Error err = img.LoadPngFromBuffer(data);
			if (err != Error.Ok)
				err = img.LoadJpgFromBuffer(data);

			if (err != Error.Ok)
				return;

			_userAvatar.Texture = ImageTexture.CreateFromImage(img);
		}
		catch { }
	}

	public void SetStatus(string text)
	{
		_titleLabel.Text = text;
	}

	public void SetEmpty()
	{
		_titleLabel.Text = "";
	}
}
