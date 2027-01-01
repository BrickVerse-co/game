// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using BrickVerse.Creator.Utils;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.TeamCreate;

internal sealed partial class CollaboratorPanel : VBoxContainer
{
	private static readonly System.Net.Http.HttpClient Client = new();
	private static readonly string[] Roles = ["VIEWER", "EDITOR", "TESTER", "MODERATOR", "CO_OWNER"];
	private readonly LineEdit _name = new() { PlaceholderText = "Friend’s username", MaxLength = 50, SizeFlagsHorizontal = SizeFlags.ExpandFill };
	private readonly Button _invite = new() { Text = "Invite", ThemeTypeVariation = "CreatorPrimaryButton", CustomMinimumSize = new(96, 32) };
	private readonly Button _refresh = new() { Text = "Refresh" };
	private readonly Label _status = new() { ThemeTypeVariation = "CreatorMutedLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart };
	private readonly VBoxContainer _rows = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
	private long _world;
	private int _generation;
	private bool _busy;
	private bool _manage;

	public CollaboratorPanel()
	{
		Name = "Members";
		AddThemeConstantOverride("separation", 10);
		AddChild(new Control { CustomMinimumSize = new(0, 4) });
		AddChild(new Label { Text = "Invite people", ThemeTypeVariation = "CreatorDockHeaderLabel" });
		var line = new HBoxContainer();
		AddChild(line);
		line.AddChild(_name);
		line.AddChild(_invite);
		line.AddChild(_refresh);
		AddChild(_status);
		var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
		scroll.AddChild(_rows);
		AddChild(scroll);
		_refresh.Pressed += () => Load();
		_invite.Pressed += Invite;
		_name.TextChanged += _ => UpdateButtons();
	}

	public void Open(long world)
	{
		if (_busy && _world == world) return;
		_world = world;
		_generation++;
		_manage = false;
		_busy = false;
		_name.Clear();
		Load();
	}

	private void UpdateButtons()
	{
		_name.Editable = _manage && !_busy;
		_invite.Disabled = !_name.Editable || string.IsNullOrWhiteSpace(_name.Text);
		_refresh.Disabled = _busy || _world <= 0;
	}

	private void Invite()
	{
		string username = _name.Text.Trim().TrimStart('@');
		if (username.Length > 0)
			Load(HttpMethod.Post, "/invite/" + Uri.EscapeDataString(username));
	}

	private async Task<JsonElement> Request(HttpMethod method, string path)
	{
		using var request = new HttpRequestMessage(method, Globals.ApiEndpoint.PathJoin($"/v3/world/collaborators/editor/{_world}{path}"));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await CreatorAPI.GetValidAccessTokenAsync());
		using var response = await Client.SendAsync(request);
		using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
		var data = json.RootElement;
		if (!response.IsSuccessStatusCode || !data.TryGetProperty("success", out var ok) || !ok.GetBoolean())
			throw new InvalidOperationException(data.TryGetProperty("message", out var message) ? message.GetString() : "Could not access collaborators.");
		return data.Clone();
	}

	private async void Load(HttpMethod? method = null, string path = "")
	{
		if (_busy) return;
		foreach (Node row in _rows.GetChildren()) row.QueueFree();
		int generation = _generation;
		bool Current() => IsInstanceValid(this) && IsInsideTree() && generation == _generation;
		_busy = true;
		UpdateButtons();
		string result = "";
		try
		{
			if (_world <= 0)
			{
				_status.Text = "Publish this world to manage collaborators.";
				return;
			}
			_status.Text = method == null ? "Loading members…" : "Updating members…";
			if (method != null)
			{
				var mutation = await Request(method, path);
				if (!Current()) return;
				result = mutation.GetProperty("message").GetString() ?? "Updated.";
				if (method == HttpMethod.Post) _name.Clear();
			}
			var data = await Request(HttpMethod.Get, "");
			if (!Current()) return;
			_manage = data.GetProperty("canManage").GetBoolean();
			var members = data.GetProperty("collaborators");
			_status.Text = result.Length > 0 ? result : _manage
				? $"{members.GetArrayLength()} collaborators • Invitations expire after 7 days."
				: "Only owners and co-owners can change access.";
			foreach (var member in members.EnumerateArray())
				AddMember(member.GetProperty("id").GetString()!, member.GetProperty("username").GetString()!, member.GetProperty("role").GetString()!);
		}
		catch (Exception e)
		{
			if (Current()) _status.Text = result + " " + e.Message;
		}
		finally
		{
			if (Current()) { _busy = false; UpdateButtons(); }
		}
	}

	private void AddMember(string id, string name, string role)
	{
		var row = new HBoxContainer { CustomMinimumSize = new(0, 40) };
		_rows.AddChild(row);
		var avatar = new PanelContainer { CustomMinimumSize = new(28, 28), SizeFlagsVertical = SizeFlags.ShrinkCenter };
		var circle = new StyleBoxFlat { BgColor = new Color("41444B") };
		circle.SetCornerRadiusAll(14);
		avatar.AddThemeStyleboxOverride("panel", circle);
		avatar.AddChild(new Label { Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?", HorizontalAlignment = HorizontalAlignment.Center });
		row.AddChild(avatar);
		row.AddChild(new Label { Text = name, SizeFlagsHorizontal = SizeFlags.ExpandFill, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis });
		var roles = new OptionButton { Disabled = !_manage, CustomMinimumSize = new(135, 30) };
		foreach (var value in Roles) roles.AddItem(value.ToLowerInvariant().Capitalize());
		int original = Array.IndexOf(Roles, role);
		if (original < 0) roles.AddItem(role);
		roles.Select(original < 0 ? Roles.Length : original);
		row.AddChild(roles);
		string path = "/" + Uri.EscapeDataString(id);
		roles.ItemSelected += index =>
		{
			if (index >= Roles.Length || index == original) return;
			roles.Select(original < 0 ? Roles.Length : original);
			Confirm($"Change {name}’s role to {Roles[index]}?", HttpMethod.Patch, path + "/" + Roles[index]);
		};
		var remove = new Button { Text = "Remove", Visible = _manage };
		remove.Pressed += () => Confirm($"Remove {name} from this world?", HttpMethod.Delete, path);
		row.AddChild(remove);
		_rows.AddChild(new HSeparator());
	}

	private void Confirm(string message, HttpMethod method, string path)
	{
		int generation = _generation;
		var dialog = new ConfirmationDialog { Title = "Manage access", DialogText = message, Exclusive = true, Transient = true };
		AddChild(dialog);
		dialog.Confirmed += () => { if (generation == _generation && _manage) Load(method, path); };
		dialog.Canceled += dialog.QueueFree;
		dialog.Confirmed += dialog.QueueFree;
		dialog.PopupCentered();
	}
}
