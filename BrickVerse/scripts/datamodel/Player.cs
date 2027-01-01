// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using BrickVerse.Attributes;
using BrickVerse.Client.UI.Chat;
#if CREATOR
#endif
using BrickVerse.Datamodel.Services;
using BrickVerse.Networking;
using BrickVerse.Providers.PlayerMovement;
using BrickVerse.Schemas.API;
using BrickVerse.Scripting;
using BrickVerse.Shared;
using BrickVerse.Utils;
using BrickVerse.Utils.DTOs;
using Godot;

namespace BrickVerse.Datamodel;

[ExplorerExclude]
public sealed partial class Player : NPC
{
	private const double MaxAFKTime = 60 * 15;
	private const float CameraHeight = 2f;
	public const string CreatorHeadScene = "res://scenes/creator/livecollab/head.tscn";
	public const string BubbleChatScene = "res://scenes/client/spatial/chat/bubble_chat.tscn";
	public const string BadgeImageDirPath = "res://assets/textures/client/ui/playerlist/badges/";
	private static readonly Dictionary<string, string> _badgePathCache = [];
	private bool _isReady = false;
	internal bool ClimbDebounce = false;
	internal bool JustFinishedClimbing = false;
	internal bool IsMoving = false;
	internal IPlayerMovement? PlayerMovement;
	internal Vector3 LastVelocity;
	internal Vector3 ExternalVelocity;

	private float _respawnTime = 5.0f;
	private bool _canMove = true;
	private float _sprintSpeed;
	private float _stamina = 0;
	private float _maxStamina = 3;
	private bool _useStamina = true;
	private float _staminaRegen = 1.2f;
	private float _staminaBurn = 1.2f;
	private bool _useHeadTurning = false;
	private string _userID = string.Empty;
	private bool _useBubbleChat = true;
	private bool _autoLoadAppearance = true;
	private bool _allowAnimationWhileMoving = false;
	private bool _showNametagToLocalPlayer = true;
	private bool _showNametagToOtherPlayers = true;
	private bool _waitingForEnvironmentCollision;
	private PlayerMovementModeEnum _movementMode = PlayerMovementModeEnum.Default;
	private PlayerRotationModeEnum _rotationMode = PlayerRotationModeEnum.Automatic;
	private Team? _team;
	private Color _chatColorBeforeTeam;

	internal bool SprintOverride = false;
	private float _pingStartTime = 0;
	internal bool SprintHoldAgain = false;

	private double _afkTimer;

	internal bool teleporting = false;

	// Server-authored position changes (spawn placement, portals, admin commands,
	// scripted cutscenes, etc.) must not be interpreted as client movement.
	internal ulong antiCheatMovementGraceUntilMsec;

	private BubbleChat _bubbleChat = null!;
	private RemoteTransform3D _remoteCamAttach = null!;
	internal Dynamic CamAttach = null!;
	private Physical? _mouseHoveringOn;

	private Vector3 DefaultSpawnLocation = new(0, 5, 0);
	internal event Action<APIUserInfo>? UserInfoReady;

#if CREATOR
	private bool _spawnedAtCreatorPos = false;
#endif

	// internal peer ID
	[SyncVar]
	public int PeerID { get; set; }

	[SyncVar]
	public bool CanChat { get; set; } = false;

	[SyncVar]
	public bool CanQuickChat { get; set; } = false;

	[ScriptProperty, SyncVar]
	public bool CanVoiceChat { get; internal set; } = false;

	[SyncVar]
	public string ChatRestrictionReason { get; set; } = "";

	[SyncVar]
	public bool IsAgeRestricted { get; set; } = false;

	internal APIUserInfo? UserInfo { get; private set; }

	[ScriptProperty]
	public BVSignal<string> Chatted { get; private set; } = new();

	[ScriptProperty]
	public BVSignal<Stat, object?> StatChanged { get; private set; } = new();

	[ScriptProperty]
	public BVSignal<Team?> TeamChanged { get; private set; } = new();

	[ScriptProperty]
	public BVSignal Respawned { get; private set; } = new();

	[ScriptProperty]
	public BVSignal<Pawn> PawnChanged { get; private set; } = new();

	[ScriptProperty]
	public BVSignal<CharacterModel?> CharacterChanged { get; private set; } = new();

	[ScriptProperty]
	public Pawn? ControlledPawn => Character as Pawn;

	[Editable, ScriptProperty]
	public PlayerRotationModeEnum RotationMode
	{
		get => _rotationMode;
		set
		{
			_rotationMode = value;
			OnPropertyChanged();
		}
	}

	/// <summary>Replace the visual rig while retaining the player's replicated collision body.</summary>
	[ScriptMethod]
	public void Possess(Pawn pawn)
	{
		if (!Root.Network.IsServer)
			throw new InvalidOperationException(
				"Pawn possession must be requested by a server script."
			);
		if (pawn.IsDeleted || pawn.Root != Root)
			throw new ArgumentException(
				"Pawn must be a live instance in this world.",
				nameof(pawn)
			);
		if (pawn.Controller is Player other && other != this)
			throw new InvalidOperationException("Pawn is already possessed.");
		if (Character == pawn)
			return;

		CharacterModel? previous = Character;
		pawn.Parent = this;
		pawn.LocalPosition = Vector3.Zero;
		pawn.LocalRotation = Vector3.Zero;
		pawn.SetNetworkAuthority(NetworkAuthority, true);
		Character = pawn;
		MovementMode = pawn.ControlMode;
		OnPropertyChanged(nameof(Character));
		if (previous != null && previous != pawn)
			previous.Delete();
	}

	[ScriptMethod]
	public void Unpossess()
	{
		if (!Root.Network.IsServer)
			throw new InvalidOperationException(
				"Pawn possession must be requested by a server script."
			);
		if (Character is not Pawn pawn)
			return;
		Character = null;
		OnPropertyChanged(nameof(Character));
		pawn.Delete();
		Root.Insert.InitializeDefaultNPC(this, usePawnTemplate: false);
		MovementMode = Root.PlayerDefaults.MovementMode;
	}

	[SyncVar, ScriptProperty]
	public string UserID
	{
		get => _userID;
		internal set
		{
			_userID = value;
			if (!string.IsNullOrEmpty(_userID) && Root?.Entry?.IsEmbeddedTest != true)
			{
				FetchUserInfo();
			}
		}
	}

	[Editable, ScriptProperty]
	public bool CanMove
	{
		get => _canMove;
		set
		{
			_canMove = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float SprintSpeed
	{
		get => _sprintSpeed;
		set
		{
			_sprintSpeed = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar(Unreliable = true, AllowAuthorWrite = true)]
	public float Stamina
	{
		get => _stamina;
		set
		{
			_stamina = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float MaxStamina
	{
		get => _maxStamina;
		set
		{
			_maxStamina = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, ScriptLegacyProperty("StaminaEnabled")]
	public bool UseStamina
	{
		get => _useStamina;
		set
		{
			_useStamina = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float StaminaRegen
	{
		get => _staminaRegen;
		set
		{
			_staminaRegen = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float StaminaBurn
	{
		get => _staminaBurn;
		set
		{
			_staminaBurn = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public float RespawnTime
	{
		get => _respawnTime;
		set
		{
			_respawnTime = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool UseHeadTurning
	{
		get => _useHeadTurning;
		set
		{
			_useHeadTurning = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool UseBubbleChat
	{
		get => _useBubbleChat;
		set
		{
			_useBubbleChat = value;
			_bubbleChat?.Visible = _useBubbleChat;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool AutoLoadAppearance
	{
		get => _autoLoadAppearance;
		set
		{
			_autoLoadAppearance = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public bool AllowAnimationWhileMoving
	{
		get => _allowAnimationWhileMoving;
		set
		{
			_allowAnimationWhileMoving = value;
			OnPropertyChanged();
		}
	}

	/// <summary>Allows this player's nametag to be rendered for the player who owns this character.</summary>
	[Editable, ScriptProperty, SyncVar]
	public bool ShowNametagToLocalPlayer
	{
		get => _showNametagToLocalPlayer;
		set
		{
			_showNametagToLocalPlayer = value;
			OnPropertyChanged();
		}
	}

	/// <summary>Allows this player's nametag to be rendered for every other player.</summary>
	[Editable, ScriptProperty, SyncVar]
	public bool ShowNametagToOtherPlayers
	{
		get => _showNametagToOtherPlayers;
		set
		{
			_showNametagToOtherPlayers = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public Team? Team
	{
		get => _team;
		set
		{
			var old = _team;
			_team = value;
			if (_team != old)
			{
				old?.InvokePlayerLeft(this);
				_team?.InvokePlayerJoined(this);
				TeamChanged.Invoke(_team);
				Root.Teams.DispatchTeamUpdate();
				if (value != null)
				{
					_chatColorBeforeTeam = ChatColor;
					ChatColor = value.Color;
				}
				else
					ChatColor = _chatColorBeforeTeam;
			}
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty]
	public PlayerMovementModeEnum MovementMode
	{
		get => _movementMode;
		set
		{
			_movementMode = value;

			PlayerMovement = _movementMode switch
			{
				PlayerMovementModeEnum.Default => new DefaultMovement()
				{
					Root = Root,
					Target = this,
				},
				_ => null,
			};

			OnPropertyChanged();
		}
	}

	[ScriptProperty]
	public int NetworkPing { get; private set; }

	[ScriptProperty, SyncVar]
	public bool IsAdmin { get; internal set; }

	[ScriptProperty, SyncVar]
	public bool IsStarCreator { get; internal set; }

	[ScriptProperty, SyncVar]
	public bool HasVerifiedBadge { get; internal set; }

	[ScriptProperty, SyncVar]
	public bool IsCreator { get; internal set; }

	[ScriptProperty, SyncVar]
	public bool IsUniverseTester { get; internal set; } = false;

	[ScriptProperty, SyncVar]
	public bool IsUniverseAdmin { get; internal set; } = false;

	[ScriptProperty, SyncVar]
	public string UserRoleClass { get; internal set; } = "";

	[ScriptProperty, SyncVar]
	public Color ChatColor { get; set; } = new(1, 1, 1);

	[ScriptProperty, SyncVar]
	public string MembershipType { get; internal set; } = "";

	[ScriptProperty, SyncVar]
	public bool IsBirthdayToday { get; internal set; } = false;

	[ScriptProperty, SyncVar]
	public bool IsGovOfficial { get; internal set; } = false;

	[ScriptProperty, SyncVar]
	public bool IsPartner { get; internal set; } = false;

	[ScriptProperty, SyncVar]
	public bool IsBetaTester { get; internal set; } = false;

	[ScriptProperty, SyncVar]
	public bool IsTrustedReporter { get; internal set; } = false;

	private static readonly Color[] ChatColorPalette =
	[
		Color.FromHtml("#4e9aa8"),
		Color.FromHtml("#00a86b"),
		Color.FromHtml("#4b3f69"),
		Color.FromHtml("#d8ad39"),
		Color.FromHtml("#d6c69a"),
		Color.FromHtml("#26A69A"),
		Color.FromHtml("#7CB342"),
		Color.FromHtml("#5C6BC0"),
		Color.FromHtml("#FB7EFD"),
		Color.FromHtml("#54A0FF"),
		Color.FromHtml("#5F27CD"),
		Color.FromHtml("#01A3A4"),
		Color.FromHtml("#F368E0"),
		Color.FromHtml("#FF9F43"),
		Color.FromHtml("#1DD1A1"),
		Color.FromHtml("#48DBFB"),
		Color.FromHtml("#AB47BC"),
		Color.FromHtml("#42A5F5"),
		Color.FromHtml("#66BB6A"),
		Color.FromHtml("#FFA726"),
		Color.FromHtml("#8D6E63"),
		Color.FromHtml("#78909C"),
		Color.FromHtml("#D4E157"),
		Color.FromHtml("#B39DDB"),
	];

	public static Color ChatColorFromUserID(string userID)
	{
		int hash = userID.GetHashCode();
		return ChatColorPalette[Math.Abs(hash) % ChatColorPalette.Length];
	}

	public static string GetBadgeIconPath(Player player)
	{
		string badgeName =
			player.IsCreator ? "creator"
			: player.IsAdmin ? "admin"
			: player.IsGovOfficial ? "gov"
			: player.IsUniverseAdmin ? "universe_mod"
			: player.IsUniverseTester ? "universe_tester"
			: player.IsStarCreator ? "star"
			: player.IsPartner ? "partner"
			: player.IsBetaTester ? "beta"
			: player.IsBirthdayToday ? "birthday"
			: !string.IsNullOrEmpty(player.MembershipType) && player.MembershipType != "NONE"
				? player.MembershipType.ToLower()
			: "";

		if (string.IsNullOrEmpty(badgeName))
			return "";

		if (_badgePathCache.TryGetValue(badgeName, out string? cached))
			return cached;

		string path = BadgeImageDirPath.PathJoin(badgeName + ".png");
		string result = ResourceLoader.Exists(path) ? path : "";
		_badgePathCache[badgeName] = result;
		return result;
	}

	[ScriptProperty, Attributes.Obsolete("Use Input.IsInputFocused instead")]
	public bool IsInputFocused => Root.Input.IsInputFocused;

	[ScriptProperty]
	public bool IsLocal { get; private set; }

	[SyncVar(AllowAuthorWrite = true), ScriptProperty]
	public bool IsClimbing { get; internal set; }

	[SyncVar(AllowAuthorWrite = true), ScriptProperty]
	public Truss? ClimbingTruss { get; internal set; }

	[SyncVar(ServerOnly = true)]
	public bool IsReady
	{
		get => _isReady;
		set
		{
			bool oldVal = _isReady;
			_isReady = value;
			GD.PushWarning($"{Name} update is ready {oldVal} -> {_isReady}");
			UpdatePlrReady();
			if (value != oldVal && value)
			{
				OnPlayerReady();
			}
			OnPropertyChanged();
		}
	}

	[ScriptProperty, SyncVar]
	public NetworkService.ClientPlatformEnum UserPlatform { get; internal set; }

	[ScriptProperty]
	public Inventory Inventory => FindChild<Inventory>("Inventory")!;

	[Attributes.Obsolete("Use Inventory instead"), ScriptProperty]
	public Inventory Backpack => Inventory;

	// Emotes visible in emote wheel
	public static readonly string[] EmoteWheelList =
	[
		"wave",
		"dance",
		"dance2",
		"helicopter",
		"sit",
		"agree",
		"disagree",
	];

	// List of all emotes
	public static readonly string[] EmoteList =
	[
		"wave",
		"dance",
		"helicopter",
		"sit",
		"point",
		"agree",
		"disagree",
		"scream",
		"dance2",
		"disappointed",
	];

	// Oneshot emotes
	public static readonly string[] OneShotEmoteList =
	[
		"wave",
		"point",
		"disagree",
		"agree",
		"scream",
		"disappointed",
	];

	public override void InitGDNode()
	{
		base.InitGDNode();
		CollisionLayers = 2;
		CollisionMask = 3;
	}

	public override void Init()
	{
		base.Init();

		Root.Input.GodotInputEvent += OnInput;

		if (Root.SessionType == World.SessionTypeEnum.Client && Root.Network.IsServer)
		{
			Inventory inventory = Globals.LoadInstance<Inventory>(Root);
			inventory.NameOverride = "Inventory";
			inventory.NetworkParent = this;
		}

		Died.Connect(OnPlayerDied);
		Root.Players.PropertyChanged.Connect(OnPlayersPropertyChanged);

		_bubbleChat = Globals.CreateInstanceFromScene<BubbleChat>(BubbleChatScene);
		_bubbleChat.TargetPlayer = this;
		_bubbleChat.Visible = _useBubbleChat;
		GDNode.AddChild(_bubbleChat, @internal: Node.InternalMode.Back);
		excludedBoundNodes.Add(_bubbleChat);
	}

	public override void PreDelete()
	{
		Root.Input.GodotInputEvent -= OnInput;
		Died.Disconnect(OnPlayerDied);
		PlayerMovement = null!;
		base.PreDelete();
	}

	private void OnPlayerTouched(Physical obj)
	{
		obj.InvokeTouched(this);
	}

	private void OnPlayerTouchEnded(Physical obj)
	{
		obj.InvokeTouchEnded(this);
	}

	public override void Ready()
	{
		base.Ready();
		OnPlayerReady();
	}

	private void UpdatePlrReady()
	{
		SetCollisionDisabled(!_isReady);
		GDNode3D?.Visible = _isReady;
	}

	private void SetCamRemoteAttachEnabled(bool enabled)
	{
		_remoteCamAttach.UpdatePosition = enabled;
		_remoteCamAttach.UpdateRotation = enabled;
		if (enabled == false)
		{
			CamAttach.LocalPosition = new Vector3(0, CameraHeight, 0);
		}
	}

	private void OnPlayersPropertyChanged(string propName)
	{
		if (propName == "PlayerCollisionEnabled")
		{
			UpdatePlayerCollision();
		}
	}

	private async void FetchUserInfo()
	{
		UserInfo = await BVAPI.GetUserFromID(UserID);
		if (UserInfo.HasValue)
		{
			UserInfoReady?.Invoke(UserInfo.Value);
		}
	}

	private void UpdatePlayerCollision()
	{
		if (Root.Players.PlayerCollisionEnabled)
		{
			SetCollisionMask(2, true);
		}
		else
		{
			SetCollisionMask(2, false);
		}
	}

	public override void Process(double delta)
	{
		base.Process(delta);
		if (!Root.Network.IsServer)
		{
			UpdateCamera(delta);
		}
		if (!IsLocal)
		{
			UpdateTransformTick(delta);
			if (Root.Network.IsServer && !IsSitting)
			{
				CharBody3D.Velocity = LastVelocity;
				CharBody3D.MoveAndSlide();
				LastVelocity = Vector3.Zero;
				ApplyPushForce();
			}
		}

		if (!IsLocal || !IsReady)
		{
			return;
		}
	}

	private void UpdateCamera(double delta)
	{
		if (Root.Environment.CurrentCamera?.Mode != Camera.CameraModeEnum.Scripted)
		{
			Root.Environment.CurrentCamera?.CameraProcess(delta);
		}
	}

	internal void AddStaminaTick(double delta)
	{
		if (!UseStamina)
		{
			return;
		}
		Stamina += (float)(delta * StaminaRegen);
		if (Stamina > MaxStamina)
		{
			Stamina = MaxStamina;
		}
	}

	internal void RemoveStaminaTick(double delta)
	{
		if (!UseStamina)
		{
			return;
		}
		Stamina -= (float)(delta * StaminaBurn);
		if (Stamina < 0)
		{
			Stamina = 0;
		}
	}

	private void AfkTick(double delta)
	{
		// Disable AFK kick if local test
		if (Root.IsLocalTest)
			return;

		if (_afkTimer > MaxAFKTime)
		{
			Root.Network.DisconnectSelf(
				"You have been kicked from the server for being inactive for too long.",
				NetworkService.DisconnectionCodeEnum.AFK
			);
			return;
		}

		_afkTimer += delta;

		if (Input.IsAnythingPressed())
		{
			_afkTimer = 0;
		}
	}

	internal void ApplyPushForce()
	{
		for (int i = 0; i < CharBody3D.GetSlideCollisionCount(); i++)
		{
			KinematicCollision3D collision = CharBody3D.GetSlideCollision(i);

			if (GetNetObjFromProxy((Node)collision.GetCollider()) is Physical body)
			{
				// Push the rigidbody
				body.ApplyForceFromPlayer(-collision.GetNormal());
			}
		}
	}

	public override void PhysicsProcess(double delta)
	{
		if (_waitingForEnvironmentCollision && EnvironmentCollisionIsReady())
		{
			_waitingForEnvironmentCollision = false;
			Velocity = Vector3.Zero;
			Anchored = false;
		}

		base.PhysicsProcess(delta);

		if (Root.SessionType != World.SessionTypeEnum.Client || !IsLocal || !IsReady)
		{
			return;
		}

		if (Character is BrickversianModel pt && pt.Ragdolling)
		{
			// ragdoll camera update
			UpdateCamera(delta);
			return;
		}

		Environment.RayResult? ray = Root.Environment.CurrentCamera?.ScreenPointToRay(
			Root.Input.MousePosition,
			passthroughMask: 1 << 0
		);

		if (ray.HasValue && ray.Value.Instance is Physical p)
		{
			if (_mouseHoveringOn != p)
			{
				if (_mouseHoveringOn != null)
				{
					_mouseHoveringOn.MouseExit.Invoke();
				}
				_mouseHoveringOn = p;
				_mouseHoveringOn.MouseEnter.Invoke();
			}
		}
		else if (_mouseHoveringOn != null)
		{
			_mouseHoveringOn.MouseExit.Invoke();
			_mouseHoveringOn = null;
		}

		if (FootFwdRaycast.IsColliding())
		{
			Node collider = (Node)FootFwdRaycast.GetCollider();
			if (collider != null && GetNetObjFromProxy(collider) is Truss truss)
			{
				if (!IsClimbing && !ClimbDebounce && truss.Climbable)
				{
					ClimbingTruss = truss;
					IsClimbing = true;
					Character?.PlayClimb();
				}
			}
			else
			{
				EndClimb();
			}
		}
		else
		{
			EndClimb();
		}

		if (Anchored)
		{
			// just in case it's anchored cuz ragdoll
			if (Character is BrickversianModel pt2 && pt2.Ragdolling == false)
			{
				UpdateCamera(delta);
			}
			AfkTick(delta);
			return;
		}

		Camera? cam = Root.Environment.CurrentCamera;

		// Apply camera modifier if enabled
		if (
			UseHeadTurning
			&& cam != null
			&& cam.Mode == Camera.CameraModeEnum.Follow
			&& cam.Target == CamAttach
		)
		{
			Character?.ApplyCameraModifier(cam);
		}

		if (IsSitting)
		{
			// Add stamina while sitting
			AddStaminaTick(delta);
			UpdateCamera(delta);
			return;
		}

		if (PlayerMovement != null)
		{
			var snapshot = PlayerMovement.SampleInput(delta);
			PlayerMovement.ProcessInput(snapshot);
		}
		else
		{
			IsMoving = Velocity.Length() > 0.01f;
		}

		// Stop animation on move
		if (IsMoving && !AllowAnimationWhileMoving)
		{
			Character?.Animator?.StopAnimation();
		}

		AfkTick(delta);
		ApplyPushForce();
	}

	internal void EndClimb()
	{
		if (!IsClimbing)
		{
			return;
		}
		IsClimbing = false;
		JustFinishedClimbing = true;
		ClimbingTruss = null;
		Character?.SetAnimSpeed(1);
	}

	private void SendPing()
	{
		_pingStartTime = Time.GetTicksMsec();
		RpcId(1, nameof(NetPingRecv));
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable)]
	private void NetPingRecv()
	{
		RpcId(PeerID, nameof(NetPong));
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private async void NetPong()
	{
		NetworkPing = (int)Math.Round(Time.GetTicksMsec() - _pingStartTime);
		await Globals.Singleton.WaitAsync(1);
		SendPing();
	}

	public void OnInput(InputEvent @event)
	{
		if (Root.SessionType != World.SessionTypeEnum.Client)
		{
			return;
		}
		if (!IsLocal || !Root.Input.IsGameFocused)
		{
			return;
		}

		if (@event.IsActionPressed("activate"))
		{
			Environment.RayResult? ray = Root.Environment.CurrentCamera?.ScreenPointToRay(
				Root.Input.MousePosition,
				passthroughMask: 1 << 1
			);
			if (ray.HasValue && ray.Value.Instance is Physical p)
			{
				p.InvokeClicked(this);
			}
		}

		if (
			@event.IsActionPressed("toggle_freecam")
			&& Root.PlayerDefaults.AllowDeveloperFreecam
			&& (IsAdmin || IsCreator)
		)
		{
			if (Root.Environment.CurrentCamera?.Mode == Camera.CameraModeEnum.Free)
			{
				Root.Environment.CurrentCamera.Mode = Camera.CameraModeEnum.Follow;
				CanMove = true;
			}
			else
			{
				Root.Environment.CurrentCamera?.Mode = Camera.CameraModeEnum.Free;
				CanMove = false;
			}
		}

		if (IsDead)
		{
			return;
		}

		if (@event.IsActionPressed("jump"))
		{
			// Ignore jump command if is custom
			if (MovementMode == PlayerMovementModeEnum.Scripted)
				return;
			if (!CanMove)
				return;
			Jump();
		}
		else if (@event.IsActionPressed("toggle_sprint"))
		{
			SprintOverride = !SprintOverride;
		}
		else if (@event.IsActionPressed("drop_tool"))
		{
			DropTool();
		}
	}

	private async void OnPlayerDied()
	{
		PlayDeathSound();
		if (IsLocal)
		{
			UnequipTool();
		}
		Velocity = Vector3.Zero;
		if (!Root.Network.IsServer)
			return; // Respawn on server only

		// Respawn on client
		await Globals.Singleton.WaitAsync(RespawnTime);
		Respawn();
	}

	private void PlayDeathSound()
	{
		const int sampleRate = 22050;
		const float duration = 0.42f;
		int samples = (int)(sampleRate * duration);
		byte[] data = new byte[samples * 2];
		Random random = new(Name.GetHashCode());
		for (int i = 0; i < samples; i++)
		{
			float time = (float)i / sampleRate,
				envelope = Mathf.Pow(1f - time / duration, 2f);
			float tone =
				Mathf.Sin(Mathf.Tau * (150f - time * 190f) * time) * 0.65f
				+ ((float)random.NextDouble() * 2f - 1f) * 0.15f;
			short sample = (short)(Mathf.Clamp(tone * envelope, -1f, 1f) * short.MaxValue);
			data[i * 2] = (byte)(sample & 255);
			data[i * 2 + 1] = (byte)((sample >> 8) & 255);
		}
		AudioStreamPlayer3D player = new()
		{
			Stream = new AudioStreamWav
			{
				Format = AudioStreamWav.FormatEnum.Format16Bits,
				MixRate = sampleRate,
				Stereo = false,
				Data = data,
			},
			VolumeDb = -4,
			MaxDistance = 55,
		};
		GDNode3D.AddChild(player, false, Node.InternalMode.Back);
		player.Finished += player.QueueFree;
		player.Play();
	}

	// Emit when network has received LocalPlayer, This can also be used to initialize localplayer
	internal void OnNetReady()
	{
		IsLocal = true;
		SendPing();

		CamAttach = Globals.LoadInstance<Dynamic>(Root);
		CamAttach.Name = "CameraAttachment";
		CamAttach.Parent = this;
		CamAttach.AutoUpdateNetTransform = false;

		BindPawnCamera();

		SetCamRemoteAttachEnabled(false);

		Camera? cam = Root.Environment.CurrentCamera;
		if (cam == null)
			return;
		cam.Target = CamAttach;
		cam.UpdateCameraSelf = false;
		cam.FirstPersonEntered.Connect(OnFirstPersonEntered);
		cam.FirstPersonExited.Connect(OnFirstPersonExited);

		// Listen to touch events
		Touched.Connect(OnPlayerTouched);
		TouchEnded.Connect(OnPlayerTouchEnded);
		EnableCanTouch();

		// Disable auto update, this will be updated manually
		AutoUpdateNetTransform = false;

		if (Character is BrickversianModel ptc)
		{
			ptc.RagdollStarted.Connect(OnRagdollStarted);
			ptc.RagdollStopped.Connect(OnRagdollStopped);
		}
	}

	private void BindPawnCamera()
	{
		if (CamAttach == null || Character == null)
			return;
		if (_remoteCamAttach != null && Node.IsInstanceValid(_remoteCamAttach))
			_remoteCamAttach.QueueFree();
		_remoteCamAttach = new RemoteTransform3D();
		Character
			.GetAttachment(CharacterModel.CharacterAttachmentEnum.Head)
			.GDNode.AddChild(_remoteCamAttach, @internal: Node.InternalMode.Back);
		_remoteCamAttach.RemotePath = _remoteCamAttach.GetPathTo(CamAttach.GDNode3D);
		SetCamRemoteAttachEnabled(false);
	}

	internal void OnCharacterChanged(CharacterModel? previous)
	{
		if (previous is Pawn oldPawn)
			oldPawn.InvokeUnpossessed(this);
		MovementMode = Character is Pawn pawn ? pawn.ControlMode : Root.PlayerDefaults.MovementMode;
		if (IsLocal && CamAttach != null)
			BindPawnCamera();
		CharacterChanged.Invoke(Character);
		if (Character is Pawn newPawn)
		{
			newPawn.InvokePossessed(this);
			PawnChanged.Invoke(newPawn);
		}
	}

	// Emit when this player is ready, fired for everyone
	private void OnPlayerReady()
	{
		SetNetworkAuthority(PeerID);
		UpdatePlayerCollision();
		UpdatePlrReady();
	}

	private void OnRagdollStarted()
	{
		SetCamRemoteAttachEnabled(true);
	}

	private void OnRagdollStopped()
	{
		SetCamRemoteAttachEnabled(false);
	}

	internal void PlayEmote(string emoteName)
	{
		if (IsSitting || IsDead)
			return;
		if (!EmoteList.Contains(emoteName))
			return;
		bool isOneShot = false;
		if (OneShotEmoteList.Contains(emoteName))
		{
			isOneShot = true;
		}

		Character?.Animator?.StopAnimation();
		Character?.Animator?.StopOneShotAnimation();

		if (isOneShot)
		{
			Character?.Animator?.PlayOneShotAnimation("emote_" + emoteName);
		}
		else
		{
			Character?.Animator?.PlayAnimation("emote_" + emoteName);
		}
	}

	internal void InvokeChatted(string msg)
	{
		Chatted.Invoke(msg);
	}

	public override void Jump()
	{
		base.Jump();
		if (IsClimbing)
		{
			EndClimb();
			ClimbDebounce = true;
		}
	}

	private void OnFirstPersonEntered()
	{
		if (Character == null)
			return;
		Character.GDNode3D.Visible = false;
		_bubbleChat.Visible = false;
	}

	private void OnFirstPersonExited()
	{
		if (Character == null)
			return;
		Character.GDNode3D.Visible = true;
		_bubbleChat.Visible = true;
	}

	public void WarpToSpawnPoint()
	{
		Entity[] eligibleSpawns = Root
			.Environment.SpawnPoints.Where(spawn =>
				spawn is not SpawnLocation location || location.CanSpawn(this)
			)
			.ToArray();

		if (eligibleSpawns.Length > 0)
		{
			Entity spawnpoint = ArrayUtils.GetRandom(eligibleSpawns);

			// Spawn clear of the surface along the spawn point's local up direction.
			// This prevents tall/rotated spawn parts from embedding the character.
			float spawnClearance = Mathf.Max(3.5f, spawnpoint.Size.Y * 0.5f + 3.0f);

			Position = spawnpoint.Position + spawnpoint.Up * spawnClearance;
			Quaternion = new Quaternion(spawnpoint.Up, Vertical) * spawnpoint.Quaternion;
		}
		else
		{
			Position = DefaultSpawnLocation;
			Quaternion = new Quaternion(Vector3.Up, Vertical);
		}

#if CREATOR
		// Use the Creator debug spawn position once, if provided.
		if (Root.Entry?.DebugSpawnPos != null && !_spawnedAtCreatorPos)
		{
			_spawnedAtCreatorPos = true;

			Position = Root.Entry.DebugSpawnPos.Value + Vector3.Up * 3.0f;
			Rotation = Vector3.Zero;
		}
#endif

		SendNetTransformReliable();
	}

	[ScriptMethod]
	public void Kick(string reason)
	{
		if (Root.Network.IsServer)
		{
			// Kick by server
			Root.Network.DisconnectPeer(
				(int)PeerID,
				reason,
				NetworkService.DisconnectionCodeEnum.Kicked
			);
		}
		else if (Root.Network.LocalPeerID == PeerID)
		{
			// Kick themselves
			Root.Network.DisconnectSelf(reason, NetworkService.DisconnectionCodeEnum.Kicked);
		}
	}

	[ScriptMethod, Attributes.Obsolete("Use PurchasesService.OwnsItem instead")]
	public void OwnsItem(int assetId, BVCallback callback)
	{
		Root.Purchases.OwnsItemAsync(this, assetId)
			.ContinueWith(tsk =>
			{
				if (tsk.IsCompletedSuccessfully)
				{
					bool owns = tsk.Result;
					callback.Invoke(false, owns);
				}
				else
				{
					callback.Invoke(true, false);
				}
			});
	}

	[ScriptMethod]
	public void UnequipTool()
	{
		if (HoldingTool == null)
			return;
		Rpc(nameof(NetUnequipTool), HoldingTool.NetworkedObjectID);
	}

	[NetRpc(AuthorityMode.Authority, CallLocal = true, TransferMode = TransferMode.Reliable)]
	private async void NetUnequipTool(string networkID)
	{
		NetworkedObject? netObj = await Root.WaitForNetObjectAsync(networkID);

		if (netObj == null)
		{
			return;
		}

		Tool tool = (Tool)netObj;

		Character?.SetBlendValue(CharacterModel.CharacterModelBlendEnum.ToolHoldRight, 0);
		tool.Parent = Inventory;
		HoldingTool = null;
		tool.InvokeUnequipped();
		InternalDetachTool();
	}

	[ScriptMethod]
	public new void Respawn()
	{
		InternalSpawn();
	}

	private void InternalSpawn()
	{
		// Clear & Re-copy inventory
		CopyInventory();

		// Apply playerdefaults
		MaxHealth = Root.PlayerDefaults.MaxHealth;
		WalkSpeed = Root.PlayerDefaults.WalkSpeed;
		SprintSpeed = Root.PlayerDefaults.SprintSpeed;
		UseStamina = Root.PlayerDefaults.UseStamina;
		Stamina = Root.PlayerDefaults.Stamina;
		MaxStamina = Root.PlayerDefaults.MaxStamina;
		StaminaRegen = Root.PlayerDefaults.StaminaRegen;
		StaminaBurn = Root.PlayerDefaults.StaminaBurn;
		JumpPower = Root.PlayerDefaults.JumpPower;
		StepHeight = Root.PlayerDefaults.StepHeight;
		RespawnTime = Root.PlayerDefaults.RespawnTime;
		UseHeadTurning = Root.PlayerDefaults.UseHeadTurning;
		UseBubbleChat = Root.PlayerDefaults.UseBubbleChat;
		AutoLoadAppearance = Root.PlayerDefaults.AutoLoadAppearance;
		MovementMode = Root.PlayerDefaults.MovementMode;

		if (Character is BrickversianModel ptmodel)
		{
			ptmodel.StopRagdoll();
		}
		Velocity = Vector3.Zero;

		ResetAppearance();
		WarpToSpawnPoint();

		Health = MaxHealth;
		Velocity = Vector3.Zero;
		_waitingForEnvironmentCollision = !EnvironmentCollisionIsReady();
		Anchored = _waitingForEnvironmentCollision;

		Rpc(nameof(NetRespawned));
	}

	private bool EnvironmentCollisionIsReady()
	{
		return !Root
			.Environment.GetDescendants()
			.OfType<Mesh>()
			.Any(mesh => !mesh.IsDeleted && mesh.CanCollide && mesh.Loading);
	}

	private void CopyInventory()
	{
		// Only allow this operation in server
		if (!Root.Network.IsServer)
			return;

		foreach (Instance item in Inventory.GetChildren())
		{
			item.Delete();
		}

		if (Root.PlayerDefaults.Inventory != null)
		{
			foreach (Instance item in Root.PlayerDefaults.Inventory.GetChildren())
			{
				NetworkedObject a = item.Clone();
				if (a is Instance i)
				{
					i.Parent = Inventory;
				}
			}
		}
	}

	[NetRpc(AuthorityMode.Authority, CallLocal = true, TransferMode = TransferMode.Reliable)]
	private void NetRespawned()
	{
		Respawned?.Invoke();

		OverrideCanCollide = false;
		UpdateCollision();
		IsDead = false;
	}

	[ScriptMethod]
	public void ResetAppearance()
	{
		ClearAppearance();
		if (AutoLoadAppearance)
		{
			if (Root.Entry != null && Root.Entry.IsSoloTest && Character is BrickversianModel model)
			{
				model.ApplyClassicNoobAppearance();
			}
			else
			{
				LoadAppearance(UserID);
			}
		}
	}

	internal override bool TransformNetworkCheck(TransformPayloadDto newTransform)
	{
		// TODO: Make sanity checks here
		return true;
	}

	internal void AdminKick()
	{
		RpcId(1, nameof(NetAdminKick));
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void NetAdminKick()
	{
		var sender = Root.Players.GetPlayerFromPeerID(RemoteSenderId);

		if (sender == null)
			return; // Sender doesn't exist ?

		// If is creator or is admin
		if (sender.IsCreator || sender.IsAdmin)
		{
			Kick("You have been kicked by game administrator.");
		}
	}

	[ScriptEnum]
	public enum PlayerMovementModeEnum
	{
		Default,
		Scripted,
	}

	[ScriptEnum]
	public enum PlayerRotationModeEnum
	{
		Automatic, // Default value (works how it did before), automatically switches between rotating to movement or facing camera when Ctrl Locked or in First Person
		CameraLocked,
		Movement,
		MovementCtrlLockOnly, // separate version that still locks in First Person, will only rotate to movement when Ctrl Locked
	}
}
