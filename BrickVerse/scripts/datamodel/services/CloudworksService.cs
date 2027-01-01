// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Linq;
using System.Threading.Tasks;
using BrickVerse.Attributes;
using BrickVerse.Client;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;

namespace BrickVerse.Datamodel.Services;

[Static("Cloudworks"), ExplorerExclude, SaveIgnore]
public sealed partial class CloudworksService : Instance
{
	private long _worldId;
	[ScriptProperty] public string DistributionChannel { get; private set; } = "Direct";
	[ScriptProperty] public string StorePage { get; private set; } = "";
	internal void SetDistribution(Formats.ClientExportManifest manifest)
	{
		DistributionChannel = manifest.DistributionChannel;
		StorePage = manifest.StorePage ?? "";
	}
	[ScriptProperty] public string SteamLobbyId => StoreRuntime.Room;
	[ScriptProperty] public string SteamLobbyOwnerId => StoreRuntime.Owner;
	[ScriptProperty] public string SteamInviteId => StoreRuntime.Invitation;
	[ScriptProperty] public bool SteamLobbyBusy => StoreRuntime.Busy;
	[ScriptProperty] public string SteamLobbyError => StoreRuntime.RoomError;
	[ScriptProperty] public int SteamMemberCount => StoreRuntime.Members;
	[ScriptProperty] public string SteamRoomCode => StoreRuntime.RoomCode;
	[ScriptMethod] public bool CreateSteamLobby(int capacity, bool listed) => StoreRuntime.Create(capacity, listed);
	[ScriptMethod] public bool JoinSteamLobby(string id) => StoreRuntime.Join(id);
	[ScriptMethod] public void LeaveSteamLobby() => StoreRuntime.Leave();
	[ScriptMethod] public bool InviteSteamFriends() => StoreRuntime.Invite();
	[ScriptMethod] public string GetSteamMemberId(int index) => StoreRuntime.Member(index);
	[ScriptMethod] public bool ShareRoomWithSteam() => IsHost && StoreRuntime.Publish(LobbyCode);

	private bool _menu;
	private JsonElement[] _rooms = [];
	private string[] _members = [];
	private string[] _ready = [];
	internal void BeginHostedSession(long id) => _worldId = id;
	[ScriptProperty] public bool UsesBrickVerse => _worldId > 0;
	[ScriptProperty] public int RoomCount => _rooms.Length;
	[ScriptProperty] public string HostId { get; private set; } = "";
	[ScriptMethod] public string GetMemberId(int index) => _members[index - 1];
	[ScriptMethod] public bool IsMemberReady(string id) => _ready.Contains(id);
	[ScriptMethod] public string GetRoomCode(int index) => _rooms[index - 1].GetProperty("code").GetString()!;
	[ScriptMethod] public string GetRoomMode(int index) => _rooms[index - 1].GetProperty("mode").GetString()!;
	[ScriptMethod] public int GetRoomSize(int index) => _rooms[index - 1].GetProperty("count").GetInt32();
	[ScriptMethod] public int GetRoomCapacity(int index) => _rooms[index - 1].GetProperty("capacity").GetInt32();
	[ScriptProperty] public string PlatformProvider => StoreRuntime.Provider;
	[ScriptProperty] public string PlatformAccountId => StoreRuntime.Account;
	[ScriptProperty] public bool PlatformAvailable => StoreRuntime.Available;
	[ScriptMethod] public bool SignInToPlatform() => StoreRuntime.Login();
	[ScriptMethod] public bool ShowFriends() => StoreRuntime.Friends();
	[ScriptMethod] public bool SetSteamPresence(string status) => StoreRuntime.Presence(status);
	[ScriptMethod] public bool UnlockSteamAchievement(string id) => StoreRuntime.Unlock(id);
	private string? _universeId;
	private bool _launching;
	[ScriptProperty] public string LobbyJson { get; private set; } = "{}";
	[ScriptProperty] public int Capacity { get; private set; }
	[ScriptProperty] public bool Locked { get; private set; }
	[ScriptProperty] public string GameMode { get; private set; } = "";
	[ScriptProperty] public int ReadyCount { get; private set; }
	[ScriptMethod] public Task<string> ListLobbiesAsync() => Run("list", "");
	[ScriptMethod] public Task<string> CreateRoomAsync(string mode, int capacity, bool listed) =>
		Run("create", "", new() { ["mode"] = mode, ["capacity"] = capacity, ["listed"] = listed });
	[ScriptMethod] public Task<string> SetReadyAsync(bool ready) =>
		Run("ready", LobbyCode, new() { ["enabled"] = ready });
	[ScriptMethod] public Task<string> LockLobbyAsync(bool locked) =>
		Run("lock", LobbyCode, new() { ["enabled"] = locked });
	[ScriptMethod] public Task<string> KickMemberAsync(string id) =>
		Run("kick", LobbyCode, new() { ["member"] = id });

	internal void BeginMenu(long worldId)
	{
		_worldId = worldId;
		_menu = true;
	}

	[ScriptProperty] public bool IsMenu => _menu || _endpoint != null;
	[ScriptProperty] public bool Busy { get; private set; }
	[ScriptProperty] public string LobbyCode { get; private set; } = "";
	[ScriptProperty] public string ServerId { get; private set; } = "";
	[ScriptProperty] public bool IsHost { get; private set; }
	[ScriptProperty] public int MemberCount { get; private set; }

	[ScriptMethod] public Task<string> CreateLobbyAsync() => Run("create", "");
	[ScriptMethod] public Task<string> JoinLobbyAsync(string code) => Run("join", code.Trim().ToLowerInvariant());
	[ScriptMethod] public Task<string> RefreshLobbyAsync() => Run("refresh", LobbyCode);
	[ScriptMethod] public Task<string> LeaveLobbyAsync() => Run("leave", LobbyCode);
	[ScriptMethod] public Task<string> MatchmakeAsync() => Run("play", "");
	[ScriptMethod] public Task<string> JoinServerAsync(string serverId) =>
		Run("play", string.IsNullOrWhiteSpace(serverId) ? throw new ArgumentException("Server ID required.") : serverId);

	private async Task<string> Run(string action, string value, JsonObject? fields = null)
	{
		if (_worldId <= 0 || Busy) throw new InvalidOperationException("An idle BrickVerse session is required.");
		var entry = Globals.CurrentAppEntryNode;
		Busy = true;
		try
		{
			if (action != "play") return await Lobby(action, value, fields);
			if (!IsHost && LobbyCode.Length > 0)
			{
				await Lobby("refresh", LobbyCode);
				if (ServerId.Length == 0) throw new InvalidOperationException("Waiting for the host.");
				value = ServerId;
			}
			var result = await BVAPI.RequestJoinGame(new()
			{
				PlaceID = _worldId, IsBeta = true, ServerId = value.Length == 0 ? null : value,
			});
			if (string.IsNullOrEmpty(result.Token)) throw new InvalidOperationException("Unable to join.");
			if (IsHost) await Lobby("assign", LobbyCode);
			_launching = true;
			Callable.From(() =>
			{
				if (entry == Globals.CurrentAppEntryNode && GodotObject.IsInstanceValid(entry) && entry!.IsInsideTree() &&
					Globals.Singleton.SwitchEntry(Globals.AppEntryEnum.Client) is ClientEntry client)
					client.Entry(new ClientEntry.ClientEntryData { Token = result.Token, ReturnToAppShell = true });
			}).CallDeferred();
			return "connecting";
		}
		finally { Busy = _launching; }
	}

	private async Task<string> Lobby(string action, string code, JsonObject? fields = null)
	{
		_universeId ??= (await BVAPI.GetWorldRootFromID(_worldId)).Universe.Id;
		JsonObject body = new()
		{
			["worldId"] = _worldId.ToString(), ["universeId"] = _universeId,
			["platform"] = Globals.IsXRLaunch ? "VR" : Globals.IsMobileBuild ? "MOBILE" : "PC",
			["action"] = action,
		};
		if (fields != null)
			foreach (var field in fields) body[field.Key] = field.Value?.DeepClone();
		if (action is not ("create" or "list")) body["code"] = code;
		using var response = await BVAPI.SendJson(System.Net.Http.HttpMethod.Post,
			"/v3/world/cloudworks", body.ToJsonString());
		var data = response.RootElement;
		if (data.TryGetProperty("error", out var error)) throw new InvalidOperationException(error.GetString());
		if (action == "list")
		{
			var rooms = data.GetProperty("rooms");
			_rooms = rooms.EnumerateArray().Select(room => room.Clone()).ToArray();
			return rooms.GetRawText();
		}
		bool left = action == "leave";
		HostId = left ? "" : data.GetProperty("hostId").GetString()!;
		_members = left ? [] : data.GetProperty("members").EnumerateArray().Select(id => id.GetString()!).ToArray();
		_ready = left ? [] : data.GetProperty("ready").EnumerateArray().Select(id => id.GetString()!).ToArray();
		LobbyJson = left ? "{}" : data.GetRawText();
		Capacity = left ? 0 : data.GetProperty("capacity").GetInt32();
		ReadyCount = left ? 0 : data.GetProperty("ready").GetArrayLength();
		Locked = !left && data.GetProperty("locked").GetBoolean();
		GameMode = left ? "" : data.GetProperty("mode").GetString()!;
		LobbyCode = left ? "" : data.GetProperty("code").GetString()!;
		ServerId = left ? "" : data.GetProperty("serverId").GetString() ?? "";
		IsHost = !left && data.GetProperty("isHost").GetBoolean();
		MemberCount = left ? 0 : data.GetProperty("count").GetInt32();
		return LobbyCode;
	}
}
