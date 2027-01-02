using System;
using BrickVerse.Creator.Utils;
using BrickVerse.Schemas.API;
using BrickVerse.Shared;
using Godot;
using SystemNetHttp = System.Net.Http;

namespace BrickVerse.Creator.UI;

public sealed partial class CreatorToolbarUserChip : HBoxContainer
{
	private const int AvatarSize = 24;
	private const int BadgeSize = 16;
	private const string DefaultAvatarPath =
		"res://assets/textures/client/placeholder/avatar-headshot.png";
	private const int MenuSwitchAccount = 0;
	private const int MenuRefreshIdentity = 1;
	private const int MenuCopyUserId = 2;
	private const int MenuSignOut = 3;

	private readonly SystemNetHttp.HttpClient _http = new();

	public bool Compact { get; init; }
	private TextureRect _avatar = null!;
	private TextureRect _badge = null!;
	private MenuButton _usernameMenu = null!;
	private int _avatarRequestId;

	public override void _Ready()
	{
		MouseFilter = MouseFilterEnum.Pass;
		AddThemeConstantOverride("separation", 8);

		CreateUi();
		BindEvents();
		RefreshDisplay();
	}

	public override void _ExitTree()
	{
		CreatorAPI.UserAuthenticated -= OnUserAuthenticated;
		CreatorAPI.ToolbarIdentityUpdated -= OnToolbarIdentityUpdated;
		_http.Dispose();
		base._ExitTree();
	}

	public void AddLauncherActions(params (string Label, System.Action Action)[] actions)
	{
		var menu = _usernameMenu.GetPopup();
		menu.AddSeparator();
		for (int i = 0; i < actions.Length; i++)
			menu.AddItem(actions[i].Label, 100 + i);
		menu.IdPressed += id =>
		{
			if (id >= 100 && id < 100 + actions.Length)
				actions[id - 100].Action();
		};
	}

	private void CreateUi()
	{
		CustomMinimumSize = new(0, AvatarSize);

		_usernameMenu = new MenuButton
		{
			Flat = true,
			SwitchOnHover = true,
			MouseFilter = MouseFilterEnum.Stop,
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
			TooltipText = "Account options",
		};
		_usernameMenu.AddThemeFontSizeOverride("font_size", 12);
		_usernameMenu.CustomMinimumSize = new(0, AvatarSize);

		PopupMenu menu = _usernameMenu.GetPopup();
		menu.AddItem("Switch account...", MenuSwitchAccount);
		menu.AddItem("Refresh identity", MenuRefreshIdentity);
		menu.AddSeparator();
		menu.AddItem("Copy user ID", MenuCopyUserId);
		menu.AddSeparator();
		menu.AddItem("Log out", MenuSignOut);
		menu.IdPressed += OnMenuIdPressed;

		_avatar = new TextureRect
		{
			MouseFilter = MouseFilterEnum.Stop,
			CustomMinimumSize = new(AvatarSize, AvatarSize),
			SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
			TooltipText = "Authenticated account",
			TextureFilter = CanvasItem.TextureFilterEnum.Linear,
			Texture = GD.Load<Texture2D>(DefaultAvatarPath),
		};
		_avatar.Material = CreateCircleMaskMaterial();
		_avatar.GuiInput += OnAvatarGuiInput;

		_badge = new TextureRect
		{
			MouseFilter = MouseFilterEnum.Ignore,
			CustomMinimumSize = new(BadgeSize, BadgeSize),
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
			Visible = false,
		};

		AddChild(_badge);
		if (Compact)
		{
			_usernameMenu.CustomMinimumSize = new(AvatarSize, AvatarSize);
			_avatar.MouseFilter = MouseFilterEnum.Ignore;
			_usernameMenu.AddChild(_avatar);
			_avatar.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		}
		else
		{
			AddChild(_avatar);
		}
		AddChild(_usernameMenu);
	}

	private void OnAvatarGuiInput(InputEvent inputEvent)
	{
		if (inputEvent is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
		{
			_usernameMenu.ShowPopup();
			AcceptEvent();
		}
	}

	private void BindEvents()
	{
		CreatorAPI.UserAuthenticated += OnUserAuthenticated;
		CreatorAPI.ToolbarIdentityUpdated += OnToolbarIdentityUpdated;
	}

	private void OnUserAuthenticated(OpenIdUserInfoResponse _)
	{
		RefreshDisplay();
	}

	private void OnToolbarIdentityUpdated(CreatorAPI.ToolbarIdentity? _)
	{
		RefreshDisplay();
	}

	private void RefreshDisplay()
	{
		CreatorAPI.ToolbarIdentity? identity = CreatorAPI.CurrentToolbarIdentity;
		OpenIdUserInfoResponse? openId = CreatorAPI.CurrentUserInfo;

		string username = CreatorAPI.IsAuthenticationChecking && !CreatorAPI.IsUserAuthenticated
			? "Checking session…"
			: ResolveUsername(identity, openId);
		_usernameMenu.Text = Compact ? "" : username;
		_usernameMenu.TooltipText = username;
		TooltipText = username;
		UpdateMenuState();

		string headshotUrl = ResolveHeadshotUrl(identity, openId);
		_ = UpdateAvatarAsync(headshotUrl);

		UpdateBadge(identity);
	}

	public override void _Process(double delta)
	{
		if (_usernameMenu.TooltipText == "Checking session…" && !CreatorAPI.IsAuthenticationChecking)
			RefreshDisplay();
	}

	private void UpdateMenuState()
	{
		PopupMenu menu = _usernameMenu.GetPopup();
		bool isAuthenticated = CreatorAPI.IsUserAuthenticated;
		bool hasUserId = !string.IsNullOrWhiteSpace(CreatorAPI.UserID) && CreatorAPI.UserID != "0";

		menu.SetItemDisabled(menu.GetItemIndex(MenuRefreshIdentity), !isAuthenticated);
		menu.SetItemDisabled(menu.GetItemIndex(MenuCopyUserId), !hasUserId);
		menu.SetItemDisabled(menu.GetItemIndex(MenuSignOut), !isAuthenticated);
	}

	private async void OnMenuIdPressed(long id)
	{
		switch ((int)id)
		{
			case MenuSwitchAccount:
				await CreatorAPI.SwitchAccount();
				break;
			case MenuRefreshIdentity:
				await CreatorAPI.RefreshToolbarIdentityAsync();
				break;
			case MenuCopyUserId:
				if (!string.IsNullOrWhiteSpace(CreatorAPI.UserID) && CreatorAPI.UserID != "0")
				{
					DisplayServer.ClipboardSet(CreatorAPI.UserID);
				}
				break;
			case MenuSignOut:
				CreatorAPI.ClearAuth();
				break;
		}
	}

	private static string ResolveUsername(
		CreatorAPI.ToolbarIdentity? identity,
		OpenIdUserInfoResponse? openId
	)
	{
		if (identity.HasValue && !string.IsNullOrWhiteSpace(identity.Value.Username))
		{
			return identity.Value.Username;
		}

		if (openId.HasValue)
		{
			if (!string.IsNullOrWhiteSpace(openId.Value.PreferredUsername))
			{
				return openId.Value.PreferredUsername;
			}

			if (!string.IsNullOrWhiteSpace(openId.Value.Name))
			{
				return openId.Value.Name;
			}
		}

		return CreatorAPI.Username;
	}

	private static string ResolveHeadshotUrl(
		CreatorAPI.ToolbarIdentity? identity,
		OpenIdUserInfoResponse? openId
	)
	{
		if (identity.HasValue && !string.IsNullOrWhiteSpace(identity.Value.HeadshotUrl))
		{
			return NormalizeUrl(identity.Value.HeadshotUrl);
		}

		string userId = openId?.Sub ?? CreatorAPI.UserID;
		if (!string.IsNullOrWhiteSpace(userId) && userId != "0")
		{
			return Globals.ApiEndpoint.PathJoin(
				$"/v3/user/{Uri.EscapeDataString(userId)}/thumbnail?size=48"
			);
		}

		if (openId.HasValue)
		{
			if (!string.IsNullOrWhiteSpace(openId.Value.Picture))
			{
				return NormalizeUrl(openId.Value.Picture);
			}

			if (!string.IsNullOrWhiteSpace(openId.Value.HeadshotUrl))
			{
				return NormalizeUrl(openId.Value.HeadshotUrl);
			}
		}

		return "";
	}

	private void UpdateBadge(CreatorAPI.ToolbarIdentity? identity)
	{
		Texture2D? texture = null;
		string tooltip = "";

		if (identity.HasValue)
		{
			if (!string.IsNullOrWhiteSpace(identity.Value.BadgeIconPath))
			{
				texture = GD.Load<Texture2D>(identity.Value.BadgeIconPath);
				tooltip = identity.Value.BadgeTooltip ?? "";
			}
		}

		_badge.Texture = texture;
		_badge.Visible = texture != null;
		_badge.TooltipText = tooltip;
	}

	private async System.Threading.Tasks.Task UpdateAvatarAsync(string url)
	{
		int requestId = ++_avatarRequestId;
		await UpdateAvatarTextureAsync(url, requestId);
	}

	private async System.Threading.Tasks.Task UpdateAvatarTextureAsync(string url, int requestId)
	{
		if (string.IsNullOrWhiteSpace(url))
		{
			if (requestId == _avatarRequestId)
				SetDefaultAvatar();
			return;
		}

		try
		{
			using SystemNetHttp.HttpResponseMessage response = await _http.GetAsync(url);
			if (!response.IsSuccessStatusCode || requestId != _avatarRequestId)
			{
				if (requestId == _avatarRequestId)
					SetDefaultAvatar();
				return;
			}

			byte[] data = await response.Content.ReadAsByteArrayAsync();
			if (requestId != _avatarRequestId)
			{
				return;
			}

			Image img = new();
			Error err = DecodeImage(img, data);

			if (err != Error.Ok || requestId != _avatarRequestId)
			{
				if (requestId == _avatarRequestId)
					SetDefaultAvatar();
				return;
			}

			_avatar.Texture = ImageTexture.CreateFromImage(img);
		}
		catch
		{
			if (requestId == _avatarRequestId)
				SetDefaultAvatar();
		}
	}

	private void SetDefaultAvatar() => _avatar.Texture = GD.Load<Texture2D>(DefaultAvatarPath);

	private static Error DecodeImage(Image image, byte[] data)
	{
		if (
			data.Length >= 8
			&& data[0] == 0x89
			&& data[1] == 0x50
			&& data[2] == 0x4e
			&& data[3] == 0x47
		)
			return image.LoadPngFromBuffer(data);
		if (data.Length >= 3 && data[0] == 0xff && data[1] == 0xd8 && data[2] == 0xff)
			return image.LoadJpgFromBuffer(data);
		if (
			data.Length >= 12
			&& data[0] == 0x52
			&& data[1] == 0x49
			&& data[2] == 0x46
			&& data[3] == 0x46
			&& data[8] == 0x57
			&& data[9] == 0x45
			&& data[10] == 0x42
			&& data[11] == 0x50
		)
			return image.LoadWebpFromBuffer(data);
		return Error.FileUnrecognized;
	}

	private static string NormalizeUrl(string url)
	{
		if (string.IsNullOrWhiteSpace(url))
		{
			return "";
		}

		if (Uri.IsWellFormedUriString(url, UriKind.Absolute))
		{
			return url;
		}

		return Globals.ApiEndpoint.PathJoin(url);
	}

	internal static ShaderMaterial CreateCircleMaskMaterial()
	{
		Shader shader = new()
		{
			Code = """
shader_type canvas_item;

void fragment() {
	vec2 centered = UV - vec2(0.5);
	float dist = length(centered * 2.0);
	float coverage = 1.0 - smoothstep(0.92, 1.0, dist);
	COLOR = vec4(mix(vec3(0.19, 0.20, 0.23), COLOR.rgb, COLOR.a), coverage);
}
""",
		};

		return new ShaderMaterial { Shader = shader };
	}
}
