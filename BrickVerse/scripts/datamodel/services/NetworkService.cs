// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using BrickVerse.Attributes;
using BrickVerse.Client;
using BrickVerse.Client.Networking;
using BrickVerse.Client.WebAPI;
using BrickVerse.Client.WebAPI.Interfaces;
using BrickVerse.Client.XR;
using BrickVerse.Datamodel.Data;
using BrickVerse.Networking;
using BrickVerse.Networking.Interfaces;
using BrickVerse.Networking.RateLimiters;
using BrickVerse.Networking.Synchronizers;
using BrickVerse.Schemas.API;
using BrickVerse.Shared;
using BrickVerse.Utils;
using BrickVerse.Utils.DTOs;
using Godot;
using MemoryPack;

namespace BrickVerse.Datamodel.Services;

[ExplorerExclude, SaveIgnore, Internal]
public sealed partial class NetworkService : Instance
{
	private static readonly ConcurrentDictionary<
		(Type Type, int MethodId),
		RpcDispatchInfo
	> _rpcDispatchCache = new();

	private const double PingIntervalSec = 2;
	private const int AuthWaitTimeoutSec = 30; // Includes backend integrity verification and player lookup.
	private const int HeartbeatIntervalSec = 10; // Server heartbeat interval
	private const int HeartbeatBeforeCheckPlayers = 5; // Server wait before checking players
	private const float ConnectTimeoutSec = 300; // Accommodate large initial snapshots while the client reports progress.
	private const ulong IdleTimeoutMs = 10 * 60 * 1000;
	private const double IdleCheckIntervalSec = 30;
	private const ulong ActivityReportIntervalMs = 15 * 1000;
	private const double ClientJoinProgressTimeoutSeconds = 40;
	private const float ClientConnectTimeoutSec = 40;

	// TODO: Narrow this down
	private const int MaxBroadcastPacketPerSec = 100;

	public const string TerminationMessage =
		"Your BrickVerse account has been terminated, please visit the website for more info.";
	public const string AuthFailureMessage = "Authentication failure, Please try again.";
	public const string IntegrityFailureMessage =
		"BrickVerse could not verify this client build. Your installation may be outdated, incomplete, or incompatible with this server. Update or reinstall BrickVerse, then try joining again. Beta clients are supported on production worlds.";
	public const string NetworkModeMismatchMessage = "Network mode mismatch.";
	public const string MultipleDeviceMessage =
		"Another device is already playing using this account, please leave the game first then try again.";
	public const string ConnectTimeoutMessage = "Connection timeout";

	private static readonly Dictionary<
		NetworkInstance.NetInstanceErrorEnum,
		string
	> _netInstanceErrorMessages = new()
	{
		{
			NetworkInstance.NetInstanceErrorEnum.ProtocolMismatch,
			"This client and game server use incompatible network versions. Update the client and restart the game server."
		},
		{
			NetworkInstance.NetInstanceErrorEnum.DataChannelConnectFailure,
			"Couldn't connect to the data channel, please try rejoining"
		},
	};

	private const ENetConnection.CompressionMode CompressionMode = ENetConnection
		.CompressionMode
		.Fastlz;

	public event Action? ServerStarted;
	public event Action? ClientWorldReady;
	public event Action? ClientReady;
	public event Action? ClientConnectedToServer;
	public event Action<string>? ClientJoinStatusChanged;
	public event Action<string, DisconnectionCodeEnum>? ClientDisconnected;
	public event Action<int>? PeerPreInit;

	public NetworkTransformSync TransformSync { get; private set; } = new();
	public NetworkPropSync PropSync { get; private set; } = new();
	public NetworkReplicateSync ReplicateSync { get; private set; } = new();
	public NetworkScriptSync ScriptSync { get; private set; } = new();

	public NetworkInstance? NetInstance = null;
	public bool IsServer = false;
	public bool IsDisconnected = false;
	public bool IsShuttingDown = false;
	public bool ClientConnected = false;

	// Rate limiters
	private readonly Dictionary<int, RateLimiters> _peerRateLimiters = [];
	internal event Action<int, string, int>? SuspiciousPeerActivity;
	private readonly Lock _rateLimiterLock = new();

	private Players _players = null!;

	// List of active peer ids
	public List<int> ActivePeerIDs = [];

	public int LocalPeerID = 0;
	public bool IsReplicationDone = false;
	public bool IsPlaceReplicationDone = false;
	public bool IsTransformReplicateDone = false;
	public bool IsClientScriptReplicateDone = false;

	// Is production
	public bool IsProd = false;
	public NetworkModeEnum NetworkMode { get; set; } = NetworkModeEnum.Client;

	private ulong placeReplicationStartTime = 0;
	private readonly Dictionary<string, List<NetReplicateData>> _pendingReplications = [];
	private Godot.Timer _heartbeatTimer = null!;
	private Godot.Timer? _idleCheckTimer;
	private Godot.Timer? _networkPingTimer;
	private ulong _heartbeatCount = 0;
	private bool _heartbeatInFlight;
	private readonly ConcurrentDictionary<int, ulong> _peerLastActivity = new();
	private readonly ConcurrentDictionary<int, string> _peerJoinTokens = new();
	private readonly ConcurrentDictionary<int, byte> _authStartedPeers = new();
	private readonly ConcurrentDictionary<int, string> _peerJoinStages = new();
	private ulong _lastActivityReportTime;
	private bool _localPlayerReady;
	private bool _localPlayerRequestInFlight;
	private int _clientJoinWatchdogGeneration;
	public ClientEntry Entry = null!;

	/// <summary>
	/// Integrity check layer for this network
	/// </summary>
	internal static IIntegrityCheck? IntegrityCheckLayer { get; set; }

	public void Attach(World game)
	{
		game.Network = this;
		// Reserve the world's ID before assigning IDs to the network service and
		// synchronizers. Clients reserve the same first ID for their local world;
		// giving it to NetworkService made snapshot children attach to World.
		game.Root = game;
		Root = game;
		TransformSync.Name = "TransformSync";
		PropSync.Name = "PropSync";
		ReplicateSync.Name = "ReplicateSync";
		ScriptSync.Name = "ScriptSync";

		TransformSync.NetworkParent = this;
		PropSync.NetworkParent = this;
		ReplicateSync.NetworkParent = this;
		ScriptSync.NetworkParent = this;

		TransformSync.NetService = this;
		PropSync.NetService = this;
		ReplicateSync.NetService = this;
		ScriptSync.NetService = this;

		TransformSync.Root = game;
		PropSync.Root = game;
		ReplicateSync.Root = game;
		ScriptSync.Root = game;

		Globals.BeforeQuit += BeforeQuitHandler;
	}

	public override void PreDelete()
	{
		Globals.BeforeQuit -= BeforeQuitHandler;
		if (_idleCheckTimer != null)
		{
			_idleCheckTimer.Timeout -= CheckForIdlePeers;
			_idleCheckTimer.QueueFree();
			_idleCheckTimer = null;
		}
		if (_networkPingTimer != null)
		{
			_networkPingTimer.Timeout -= SendNetworkPing;
			_networkPingTimer.QueueFree();
			_networkPingTimer = null;
		}
		if (GodotObject.IsInstanceValid(_heartbeatTimer))
		{
			_heartbeatTimer.Timeout -= ServerSendHeartbeat;
			_heartbeatTimer.Stop();
			_heartbeatTimer.QueueFree();
		}

		// Null all events
		ServerStarted = null;
		ClientWorldReady = null;
		ClientReady = null;
		ClientConnectedToServer = null;
		ClientDisconnected = null;
		PeerPreInit = null;

		Root.Network = null!;

		base.PreDelete();
	}

	private void BeforeQuitHandler()
	{
		if (ClientConnected)
		{
			DisconnectSelf();
		}
	}

	private void InitNodes()
	{
		_players = Root.FindChild<Players>("Players")!;
	}

	private void SetupNetwork()
	{
		Root.ListenToNetworkService();
	}

	private void SetupPeer()
	{
		NetInstance?.MessageReceived += OnMessageRecv;
	}

	private static RpcDispatchInfo GetDispatchInfo(NetworkedObject target, int methodId)
	{
		Type targetType = target.GetType();

		return _rpcDispatchCache.GetOrAdd(
			(targetType, methodId),
			(key) =>
			{
				MethodInfo method = target.GetRpcMethod(methodId);
				NetRpcAttribute attribute =
					method.GetCustomAttribute<NetRpcAttribute>()
					?? throw new NetworkException(
						$"Tried to call Rpc function which is not marked as Rpc ({method.Name})"
					);
				Type[] parameterTypes = [.. method.GetParameters().Select(p => p.ParameterType)];

				Action<NetworkedObject, object?[]?> invoker = CreateInvoker(method);

				return new RpcDispatchInfo()
				{
					Method = method,
					Attribute = attribute,
					ParameterTypes = parameterTypes,
					Invoke = invoker,
				};
			}
		);
	}

	private static Action<NetworkedObject, object?[]?> CreateInvoker(MethodInfo method)
	{
		ParameterExpression targetParam = System.Linq.Expressions.Expression.Parameter(
			typeof(NetworkedObject),
			"target"
		);
		ParameterExpression argsParam = System.Linq.Expressions.Expression.Parameter(
			typeof(object[]),
			"args"
		);

		Type declaringType =
			method.DeclaringType
			?? throw new InvalidOperationException("Method has no declaring type");
		UnaryExpression castTarget = System.Linq.Expressions.Expression.Convert(
			targetParam,
			declaringType
		);

		ParameterInfo[] parameters = method.GetParameters();
		System.Linq.Expressions.Expression[] callArgs = new System.Linq.Expressions.Expression[
			parameters.Length
		];

		for (int i = 0; i < parameters.Length; i++)
		{
			var indexExpr = System.Linq.Expressions.Expression.ArrayIndex(
				argsParam,
				System.Linq.Expressions.Expression.Constant(i)
			);
			callArgs[i] = System.Linq.Expressions.Expression.Convert(
				indexExpr,
				parameters[i].ParameterType
			);
		}

		MethodCallExpression call = System.Linq.Expressions.Expression.Call(
			castTarget,
			method,
			callArgs
		);
		System.Linq.Expressions.Expression body =
			method.ReturnType == typeof(void)
				? call
				: System.Linq.Expressions.Expression.Block(
					call,
					System.Linq.Expressions.Expression.Empty()
				);

		return System
			.Linq.Expressions.Expression.Lambda<Action<NetworkedObject, object?[]?>>(
				body,
				targetParam,
				argsParam
			)
			.Compile();
	}

	private static void ValidateAuthority(
		NetRpcAttribute rpcAttr,
		MethodInfo md,
		NetworkedObject netObj,
		int originFromPeer,
		TransferMode tfm,
		InternalNetMsg netMsg
	)
	{
		if (rpcAttr.TransferMode == TransferMode.Reliable && tfm != TransferMode.Reliable)
		{
			throw new NetworkException(
				$"Flag mismatch. Method={md.Name}, Expected={rpcAttr.TransferMode}, Actual={tfm}, "
					+ $"OriginPeer={originFromPeer}, Target={netMsg.Target}"
			);
		}

		if (rpcAttr.AuthorMode == AuthorityMode.Server)
		{
			if (originFromPeer != 1)
			{
				throw new NetworkException(
					$"Invalid authority. Method={md.Name}, Required=Server, OriginPeer={originFromPeer}, "
						+ $"Target={netMsg.Target}, BroadcastAll={netMsg.BroadcastAll}, TransferMode={tfm}"
				);
			}

			return;
		}

		if (rpcAttr.AuthorMode == AuthorityMode.Authority)
		{
			if (originFromPeer != 1 && originFromPeer != netObj.NetworkAuthority)
			{
				throw new NetworkException(
					$"Invalid authority. Method={md.Name}, RequiredAuthority={netObj.NetworkAuthority}, "
						+ $"OriginPeer={originFromPeer}, Target={netMsg.Target}, BroadcastAll={netMsg.BroadcastAll}"
				);
			}

			return;
		}

		if (rpcAttr.AuthorMode == AuthorityMode.Any)
		{
			if (originFromPeer != 1 && netMsg.BroadcastAll && rpcAttr.AllowToServerOnly)
			{
				throw new NetworkException(
					$"Broadcast to server only rule violation. Method={md.Name}, OriginPeer={originFromPeer}, "
						+ $"Target={netMsg.Target}, TransferMode={tfm}"
				);
			}
		}
	}

	private async void OnMessageRecv(int fromPeer, byte[] data, TransferMode tfm)
	{
		if (NetInstance == null)
			return;

#if DEBUG
		string netDebugTrace = "";
#endif

		try
		{
			InternalNetMsg netMsg = InternalNetMsg.Deserialize(data);

#if DEBUG
			netDebugTrace = netMsg.StackTrace;
#endif

			int originFromPeer =
				(fromPeer == 1 && netMsg.OriginSender != 0) ? netMsg.OriginSender : fromPeer;

			if (IsServer && originFromPeer != LocalPeerID)
			{
				_peerLastActivity[originFromPeer] = Time.GetTicksMsec();
			}

			NetworkedObject? netObj;

			if (netMsg.Target.StartsWith("i:"))
			{
				string netId = netMsg.Target.TrimPrefix("i:");
				netObj = await Root.WaitForNetObjectAsync(netId, timeoutMs: 10000);
			}
			else
			{
				netObj = Root.GetNetObj(netMsg.Target);
			}

			if (netObj == null)
			{
				BV.PrintErr(
					$"Dropped packet: target not found. "
						+ $"Target={netMsg.Target}, MethodId={netMsg.TargetMethod}, "
						+ $"FromPeer={fromPeer}, OriginPeer={originFromPeer}, TransferMode={tfm}"
				);
				return;
			}

			RpcDispatchInfo dispatch = GetDispatchInfo(netObj, netMsg.TargetMethod);
			ValidateAuthority(
				dispatch.Attribute,
				dispatch.Method,
				netObj,
				originFromPeer,
				tfm,
				netMsg
			);

			Type[] paramTypes = dispatch.ParameterTypes;
			int expectedArgCount = paramTypes.Length;
			int actualArgCount = netMsg.ByteArrays.Count;

			if (actualArgCount != expectedArgCount)
			{
				if (IsServer && originFromPeer != 1)
					SuspiciousPeerActivity?.Invoke(originFromPeer, "malformed-rpc-arguments", 2);
				BV.PrintErr(
					$"RPC arg count mismatch. Method={dispatch.Method.Name}, Target={netMsg.Target}, "
						+ $"TargetType={netObj.GetType().FullName}, FromPeer={fromPeer}, OriginPeer={originFromPeer}, "
						+ $"Expected={expectedArgCount}, Actual={actualArgCount}"
				);

				for (int i = 0; i < actualArgCount; i++)
				{
					BV.PrintErr($"  Arg[{i}] bytes={netMsg.ByteArrays[i]?.Length ?? 0}");
				}

				return;
			}

			if (netMsg.BroadcastAll && IsServer)
			{
				bool canSend;

				if (originFromPeer != 1)
				{
					lock (_rateLimiterLock)
					{
						if (
							!_peerRateLimiters.TryGetValue(
								originFromPeer,
								out RateLimiters? rateLimiter
							)
						)
						{
							SuspiciousPeerActivity?.Invoke(originFromPeer, "unknown-peer-rpc", 3);
							BV.PrintErr(
								$"Dropped broadcast RPC from unknown peer {originFromPeer}"
							);
							return;
						}

						canSend =
							tfm == TransferMode.Reliable
								? rateLimiter.Reliable.TryAccept()
								: rateLimiter.Unreliable.TryAccept();
					}
				}
				else
				{
					canSend = true;
				}

				netMsg.OriginSender = originFromPeer;

				if (canSend)
				{
					if (Globals.UseLogRPC)
					{
						BV.Print($"Broadcast {dispatch.Method.Name} from {originFromPeer} to all");
					}

					NetInstance.BroadcastMessage(
						netMsg.Serialize(),
						dispatch.Attribute.TransferMode,
						dispatch.Attribute.TransferChannel,
						[originFromPeer]
					);
				}
				else
				{
					SuspiciousPeerActivity?.Invoke(originFromPeer, "rpc-flood", 1);
					if (Globals.UseLogRPC)
					{
						BV.Print($"Blocked {dispatch.Method.Name} from {originFromPeer}");
					}

					return;
				}
			}

			if (originFromPeer == LocalPeerID)
				return;

			object?[] args = ArrayPool<object?>.Shared.Rent(expectedArgCount);

			try
			{
				for (int i = 0; i < expectedArgCount; i++)
				{
					try
					{
						args[i] = NetworkPropSync.DeserializePropValue(
							netMsg.ByteArrays[i],
							paramTypes[i]
						);
					}
					catch (Exception ex)
					{
						if (IsServer && originFromPeer != 1)
							SuspiciousPeerActivity?.Invoke(
								originFromPeer,
								"malformed-rpc-payload",
								2
							);
						BV.PrintErr(
							$"RPC arg deserialize failed. Method={dispatch.Method.Name}, Target={netMsg.Target}, "
								+ $"TargetType={netObj.GetType().FullName}, ArgIndex={i}, "
								+ $"TargetArgType={paramTypes[i].FullName}, Bytes={netMsg.ByteArrays[i]?.Length ?? 0}, "
								+ $"FromPeer={fromPeer}, OriginPeer={originFromPeer}"
						);
						BV.PrintErr(ex.ToString());
						return;
					}
				}

				netObj.RemoteSenderId = originFromPeer;
				dispatch.Invoke(netObj, args);
			}
			catch (Exception ex)
			{
				BV.PrintErr($"RPC invocation failed. Method={dispatch.Method.Name}, "
					+ $"Target={netMsg.Target}, FromPeer={originFromPeer}: {ex}");
			}
			finally
			{
				netObj.RemoteSenderId = 0;
				Array.Clear(args, 0, expectedArgCount);
				ArrayPool<object?>.Shared.Return(args);
			}
		}
		catch (Exception ex)
		{
			BV.PrintErr($"Invalid network packet from peer {fromPeer}, bytes={data.Length}: {ex}");
#if DEBUG
			if (OS.IsDebugBuild())
			{
				BV.PrintErr("Invalid Packet: ", ex, "\nOrigin stack trace: ", netDebugTrace);
			}
#endif
		}
	}

	public void CreateServer(int port = 24221, int maxPlayers = 32)
	{
		SetupNetwork();
		InitNodes();
		Root.ListenToNetworkService();

		if (Globals.IsInGDEditor && Entry?.IsEmbeddedTest != true)
		{
			GD.PushWarning("Server");
		}

		NetInstance = new();

		NetInstance.PeerConnected += OnPeerConnected;
		NetInstance.PeerDisconnected += OnPeerDisconnected;

		NetInstance.CreateServer(port, address: Entry?.IsEmbeddedTest == true ? "127.0.0.1" : "*");

		SetupPeer();

		LocalPeerID = 1;
		ActivePeerIDs.Add(1);
		IsServer = true;
		_idleCheckTimer = new Godot.Timer { WaitTime = IdleCheckIntervalSec, OneShot = false };
		_idleCheckTimer.Timeout += CheckForIdlePeers;
		Globals.Singleton.AddChild(_idleCheckTimer);
		_idleCheckTimer.Start();
		_networkPingTimer = new Godot.Timer { WaitTime = PingIntervalSec, OneShot = false };
		_networkPingTimer.Timeout += SendNetworkPing;
		Globals.Singleton.AddChild(_networkPingTimer);
		_networkPingTimer.Start();

		if (Globals.IsInGDEditor && Entry?.IsEmbeddedTest != true)
		{
			DisplayServer.WindowSetTitle("BrickVerse - Server");
		}

		if (IsProd)
		{
			_heartbeatTimer = new();
			_heartbeatTimer.OneShot = true;
			Globals.Singleton.AddChild(_heartbeatTimer);
			_heartbeatTimer.Timeout += ServerSendHeartbeat;
			_heartbeatTimer.Start(HeartbeatIntervalSec);
			ServerSendHeartbeat();
		}

		Root.Players.PlayerAdded.Connect(OnPlayerAdded);
		Root.Players.PlayerRemoved.Connect(OnPlayerRemoved);
		Root.Players.SetMaxPlayers(maxPlayers);

		OnServerStarted();
		OnSessionStarted();
	}

	public async void CreateClient(string address, int port = 24221)
	{
		SetupNetwork();

		NetInstance = new();

		NetInstance.ClientConnected += ConnectedToServer;
		NetInstance.ClientError += ConnectionFailed;
		NetInstance.ClientDisconnected += ServerDisconnected;

		await NetInstance.CreateClient(address, port);

		SetupPeer();
		OnSessionStarted();
		int generation = ++_clientJoinWatchdogGeneration;
		_ = MonitorClientConnectionAsync(generation, address, port);
	}

	private async Task MonitorClientConnectionAsync(int generation, string address, int port)
	{
		await Globals.Singleton.WaitAsync(ClientConnectTimeoutSec);
		if (
			generation != _clientJoinWatchdogGeneration
			|| ClientConnected
			|| IsDisconnected
		)
		{
			return;
		}

		string reportID = Guid.NewGuid().ToString("N")[..8];
		BV.PrintErr(
			$"[JoinFailure:{reportID}] ENet connection was not established within "
				+ $"{ClientConnectTimeoutSec} seconds for {address}:{port}."
		);
		DisconnectSelf(
			$"Could not connect to the game server. Please retry. If this keeps happening, share report ID {reportID} with support.",
			DisconnectionCodeEnum.ConnectionTimeout
		);
	}

	private async void ServerSendHeartbeat()
	{
		if (_heartbeatInFlight || !IsServer || IsShuttingDown)
		{
			return;
		}

		_heartbeatInFlight = true;
		try
		{
			_heartbeatCount++;
			APIHeartbeatResponse res = await ServerAPI.SendHeartbeat(
				Root.Players.GetPlayerIDArray()
			);
			if (res.Remove is { Count: > 0 })
			{
				foreach (string playerId in res.Remove)
				{
					Player? player = Root.Players.GetPlayerByID(playerId);
					if (player != null)
					{
						DisconnectPeer(
							player.PeerID,
							TerminationMessage,
							DisconnectionCodeEnum.UserTerminated
						);
					}
				}
			}

			if (res.ShouldShutdown)
			{
				BV.Print("Backend requested server shutdown");
				ShutdownServer();
				return;
			}

			// Check for players in the server
			if (
				_heartbeatCount > HeartbeatBeforeCheckPlayers
				&& Root.Players.AbsolutePlayersCount <= 0
				&& (NetInstance?.PeerIds.Count ?? 0) == 0
			)
			{
				BV.Print("No players or active peers, shutting down");
				ShutdownServer();
			}
		}
		catch (Exception exception)
		{
			BV.PrintErr("Server heartbeat failed: ", exception);
		}
		finally
		{
			_heartbeatInFlight = false;
			if (IsServer && !IsShuttingDown && GodotObject.IsInstanceValid(_heartbeatTimer))
			{
				_heartbeatTimer.Start(HeartbeatIntervalSec);
			}
		}
	}

	private void OnPlayerAdded(Player player)
	{
		if (IsProd)
		{
			Dictionary<string, string> data = new() { { "userID", player.UserID.ToString() } };
			_ = ServerAPI.LogServerEvent(ServerEventType.ClientConnected, data);
		}
		OnPlayerChanged();
	}

	private void OnPlayerRemoved(Player player)
	{
		if (IsProd)
		{
			Dictionary<string, string> data = new() { { "userID", player.UserID.ToString() } };
			_ = ServerAPI.LogServerEvent(ServerEventType.ClientDisconnected, data);
		}
		OnPlayerChanged();
	}

	private void OnPlayerChanged()
	{
		NetInstance?.AdaptBandwidth(_players.PlayersCount);
	}

	private async void OnPeerConnected(int peerID)
	{
		_peerJoinStages[peerID] = "authentication";
		_peerLastActivity[peerID] = Time.GetTicksMsec();

		lock (_rateLimiterLock)
		{
			_peerRateLimiters.Add(peerID, new());
		}

		RpcId(peerID, nameof(NetRequestAuth), peerID);

		await Globals.Singleton.WaitAsync(AuthWaitTimeoutSec);
		if (IsDisconnected || IsDeleted)
			return;
		Player? plr = _players.GetPlayerFromPeerID(peerID);
		if (plr == null)
		{
			DisconnectPeer(peerID, "Authentication Timeout", DisconnectionCodeEnum.AuthTimeout);
		}
	}

	private async void OnPeerDisconnected(int peerID)
	{
		string stage = _peerJoinStages.TryGetValue(peerID, out string? joinStage)
			? joinStage
			: "unknown";
		Player? disconnectedPlayer = _players.GetPlayerFromPeerID(peerID);
		BV.PrintErr(
			$"[JoinFailure] Peer {peerID} disconnected during {stage}. "
				+ $"PlayerReady={disconnectedPlayer?.IsReady ?? false}, "
				+ $"RemainingPeers={NetInstance?.PeerIds.Count ?? 0}. "
				+ $"Snapshot: {ReplicateSync.GetPlaceReplicationSendStatus(peerID)}."
		);
		ReplicateSync.CancelPlaceReplicationSend(peerID);
		TransformSync.CancelTransformSnapshotSend(peerID);
		_peerJoinStages.TryRemove(peerID, out _);
		ActivePeerIDs.Remove(peerID);
		_peerLastActivity.TryRemove(peerID, out _);
		lock (_rateLimiterLock)
		{
			_peerRateLimiters.Remove(peerID);
		}
		_peerJoinTokens.TryRemove(peerID, out string? joinToken);
		_authStartedPeers.TryRemove(peerID, out _);

		Player? plr = _players.GetPlayerFromPeerID(peerID);
		if (plr != null)
		{
			// Remove from peer ID
			_players.PeerIDToPlayer.Remove(peerID);

			_players.InvokePlayerRemoved(plr);
			plr.ForceDelete();
		}

		// Remove the player locally before awaiting HTTP so a slow backend never
		// leaves a disconnected user visible in the game-server player list.
		if (!string.IsNullOrWhiteSpace(joinToken) && IsProd)
		{
			try
			{
				await ServerAPI.DisconnectPlayer(joinToken);
			}
			catch (Exception exception)
			{
				BV.PrintErr(
					$"Failed to release join authorization for peer {peerID}: {exception.Message}"
				);
			}
		}
	}

	private void CheckForIdlePeers()
	{
		if (!IsServer || NetInstance == null)
			return;

		ulong now = Time.GetTicksMsec();
		foreach ((int peerID, ulong lastActivity) in _peerLastActivity)
		{
			if (now - lastActivity < IdleTimeoutMs)
				continue;

			// Remove first so the timer cannot schedule duplicate disconnects while
			// DisconnectPeer gives the client time to receive the reason.
			if (_peerLastActivity.TryRemove(peerID, out _))
			{
				DisconnectPeer(
					peerID,
					"Disconnected for being idle for 10 minutes.",
					DisconnectionCodeEnum.AFK
				);
			}
		}
	}

	private void SendNetworkPing()
	{
		if (IsServer && NetInstance != null)
			Rpc(nameof(NetRecvNetworkPing));
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Unreliable)]
	private void NetRecvNetworkPing() { }

	internal void NotifyLocalActivity()
	{
		if (IsServer || !ClientConnected || IsDisconnected)
			return;

		ulong now = Time.GetTicksMsec();
		if (now - _lastActivityReportTime < ActivityReportIntervalMs)
			return;

		_lastActivityReportTime = now;
		RpcId(1, nameof(NetReportActivity));
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Unreliable)]
	private void NetReportActivity()
	{
		if (IsServer && RemoteSenderId != LocalPeerID)
		{
			_peerLastActivity[RemoteSenderId] = Time.GetTicksMsec();
		}
	}

	internal async void DisconnectPeer(
		int peerID,
		string reason = "",
		DisconnectionCodeEnum code = DisconnectionCodeEnum.Kicked
	)
	{
		if (!IsServer || LocalPeerID != 1)
		{
			BV.PrintErr(
				$"DisconnectPeer blocked on non-server. LocalPeerID={LocalPeerID}, IsServer={IsServer}, "
					+ $"TargetPeer={peerID}, Reason={reason}, Code={code}"
			);
			return;
		}

		BV.Print($"DisconnectPeer -> Peer={peerID}, Reason={reason}, Code={code}");
		RpcId(peerID, nameof(NetRecvDisconnect), reason, (int)code);
		await Globals.Singleton.WaitAsync(3);
		NetInstance?.DisconnectPeer(peerID, true);
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetRecvDisconnect(string reason, int code)
	{
		DisconnectSelf(reason, (DisconnectionCodeEnum)code);
	}

	internal void DisconnectSelf(
		string reason = "",
		DisconnectionCodeEnum code = DisconnectionCodeEnum.Unknown
	)
	{
		if (IsDisconnected)
			return;
		_clientJoinWatchdogGeneration++;
		BV.Print("Shutting down network instance.");
		IsDisconnected = true;
		NetInstance?.Shutdown();
		Callable
			.From(() =>
			{
				ClientDisconnected?.Invoke(reason, code);
			})
			.CallDeferred();
	}

	private void OnTimeoutTimer()
	{
		if (!IsPlaceReplicationDone)
		{
			DisconnectSelf("Connection Timeout", DisconnectionCodeEnum.ConnectionTimeout);
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetRequestAuth(int peerID)
	{
		LocalPeerID = peerID;

		if (Globals.IsInGDEditor && !Entry.IsEmbeddedTest)
		{
			GD.PushWarning($"Client ({peerID})");
		}

		ClientPlatformEnum platform = ResolveClientPlatform();

		string platformName = Globals.ResolveCurrentPlatform();

		byte[] pk = [];

		if (IntegrityCheckLayer != null)
		{
			pk = IntegrityCheckLayer.Generate(platformName);
		}

		BV.Print(
			$"NetRequestAuth received. AssignedPeer={peerID}, TestUserID={Entry.TestUserID}, NetworkMode={NetworkMode}, Platform={platformName}"
		);
		RpcId(
			1,
			nameof(NetAuthResponse),
			Entry.TestUserID,
			ClientAuthAPI.JoinToken,
			ClientAuthAPI.IntegrityAuthToken,
			(int)NetworkMode,
			(int)platform,
			platformName,
			pk
		);
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private async void NetAuthResponse(
		string testUserID,
		string userToken,
		string integrityAuthToken,
		int networkMode,
		int platform,
		string platformStr,
		byte[] pk
	)
	{
		if (NetInstance == null)
			return;

		int peerID = RemoteSenderId;

		BV.Print(
			$"NetAuthResponse received. Peer={peerID}, TestUserID={testUserID}, "
				+ $"NetworkMode={(NetworkModeEnum)networkMode}, Platform={(ClientPlatformEnum)platform}"
		);
		_peerJoinStages[peerID] = "authentication validation";

		if (peerID <= 1)
		{
			BV.PrintErr($"Auth rejected: invalid peer id {peerID}");
			return;
		}
		if (!_authStartedPeers.TryAdd(peerID, 0))
		{
			SuspiciousPeerActivity?.Invoke(peerID, "duplicate-auth-response", 5);
			DisconnectPeer(peerID, AuthFailureMessage, DisconnectionCodeEnum.AuthFailure);
			return;
		}
		if (
			!Enum.IsDefined(typeof(ClientPlatformEnum), platform)
			|| !IsPlatformClaimConsistent((ClientPlatformEnum)platform, platformStr)
		)
		{
			BV.PrintErr(
				$"Auth integrity rejected peer {peerID}: contradictory platform claim "
					+ $"category={platform} ({(ClientPlatformEnum)platform}), os='{platformStr}'."
			);
			SuspiciousPeerActivity?.Invoke(peerID, "invalid-platform-claim", 3);
			DisconnectPeer(peerID, IntegrityFailureMessage, DisconnectionCodeEnum.IntegrityFail);
			return;
		}

		if (IntegrityCheckLayer != null)
		{
			try
			{
				if (!IntegrityCheckLayer.Validate(pk, platformStr))
				{
					throw new Exception("Integrity validation failed.");
				}
			}
			catch (Exception ex)
			{
				BV.PrintErr(
					$"Auth integrity proof rejected for peer {peerID}, os='{platformStr}', "
						+ $"proofBytes={pk?.Length ?? 0}: {ex.Message}"
				);
				DisconnectPeer(
					peerID,
					IntegrityFailureMessage,
					DisconnectionCodeEnum.IntegrityFail
				);
				return;
			}
		}

		if (networkMode != (int)NetworkMode)
		{
			DisconnectPeer(
				peerID,
				NetworkModeMismatchMessage,
				DisconnectionCodeEnum.NetworkModeMismatch
			);
			return;
		}

		APIValidateResponse validateRes;
		APIUserInfo userData;

		try
		{
			BV.Print("Auth: starting user validation...");

			if (!IsProd)
			{
				validateRes = new()
				{
					CanChat = true,
					CanVoiceChat = true,
					UserID = testUserID,
					IsCreator = true,
					IsAgeRestricted = false,
					ChatRestrictionReason = null,
					IsStarCreator = false,
					HasVerifiedBadge = false,
					IsStaff = false,
				};

				userData = new()
				{
					Username = "Player" + testUserID,
					Id = testUserID,
					IsStaff = false,
				};
			}
			else
			{
				if (string.IsNullOrWhiteSpace(integrityAuthToken))
					throw new UnauthorizedAccessException(
						"Missing backend integrity authorization token."
					);
				validateRes = await AuthenticatePlayer(userToken, integrityAuthToken);
				_peerJoinTokens[peerID] = userToken;
				userData = await BVAPI.GetUserFromID(validateRes.UserID);
			}
		}
		catch (Exception ex)
		{
			BV.PrintErr("Auth failure:");
			BV.PrintErr(ex.ToString());
			DisconnectPeer(peerID, AuthFailureMessage, DisconnectionCodeEnum.AuthFailure);
			return;
		}

		if (!NetInstance.IsPeerConnected(peerID))
		{
			BV.PrintErr($"Auth stopped: peer {peerID} disconnected before player creation.");
			return;
		}

		string username = userData.Username;

		if (
			_players.GetPlayerByID(userData.Id) != null
			|| _players.GetPlayer(username) != null
			|| _players.GetPlayerFromPeerID(peerID) != null
		)
		{
			DisconnectPeer(
				peerID,
				MultipleDeviceMessage,
				DisconnectionCodeEnum.MultipleDeviceNotAllowed
			);
			return;
		}

		Player plr;

		try
		{
			BV.Print("Auth: creating player...");

			plr = Globals.LoadInstance<Player>(Root)!;

			if (!_players.PeerIDToPlayer.TryAdd(peerID, plr))
				throw new InvalidOperationException($"Peer {peerID} already has a player mapping.");

			plr.PeerID = peerID;
			plr.UserID = userData.Id;
			plr.Name = username;
			plr.IsAdmin = validateRes.IsStaff;
			plr.UserRoleClass = userData.UserRoleClass ?? "";
			plr.IsStarCreator = validateRes.IsStarCreator;
			plr.IsGovOfficial = validateRes.IsGovOfficial;
			plr.IsUniverseTester = validateRes.IsUniverseTester;
			plr.IsUniverseAdmin = validateRes.IsUniverseAdmin;
			plr.IsPartner = validateRes.IsPartner;
			plr.IsBetaTester = validateRes.IsBetaTester;
			plr.IsTrustedReporter = validateRes.IsTrustedReporter;
			plr.HasVerifiedBadge = validateRes.HasVerifiedBadge;
			plr.MembershipType = userData.MembershipType ?? "";
			plr.IsBirthdayToday = userData.IsBirthdayToday;
			plr.IsCreator = validateRes.IsCreator;
			plr.IsAgeRestricted = validateRes.IsAgeRestricted;
			plr.ChatRestrictionReason = validateRes.ChatRestrictionReason ?? "";
			plr.CanChat = validateRes.CanChat;
			plr.CanQuickChat = validateRes.CanQuickChat;
			plr.CanVoiceChat = validateRes.CanVoiceChat;
			plr.UserPlatform = (ClientPlatformEnum)platform;

			if (plr.IsAdmin)
			{
				plr.ChatColor = Color.FromHtml("#0f9fff");
			}
			else if (plr.IsCreator)
			{
				plr.ChatColor = Color.FromHtml("#ffa723");
			}
			else if (Root.PlayerDefaults.ChatColorsEnabled)
			{
				plr.ChatColor = Player.ChatColorFromUserID(userData.Id);
			}
			else
			{
				plr.ChatColor = Root.PlayerDefaults.ChatColor;
			}

			plr.SetNetworkAuthority(peerID, true);
			plr.NetTransformAuthority = peerID;

			if (!_players.UseServerAuthority)
			{
				plr.NetPropAuthority = peerID;
			}

			if (NetworkMode == NetworkModeEnum.Client)
			{
				Root.Insert.InitializeDefaultNPC(plr);
			}

			plr.Parent = _players;
			plr.Anchored = true;
			plr.IsReady = false;

			foreach (Instance item in Root.PlayerDefaults.GetChildren())
			{
				if (item is Inventory || item == Root.PlayerDefaults.PawnTemplate)
					continue;

				NetworkedObject clone = item.Clone();

				if (clone is Instance instance)
				{
					instance.Parent = plr;
				}
			}

			BV.Print(
				$"Auth: player created. Peer={peerID}, UserID={plr.UserID}, Username={plr.Name}"
			);
		}
		catch (Exception ex)
		{
			BV.PrintErr("Auth: player creation failed.");
			BV.PrintErr(ex.ToString());
			DisconnectPeer(peerID, AuthFailureMessage, DisconnectionCodeEnum.AuthFailure);
			return;
		}

		try
		{
			BV.Print("Auth: starting SyncPlaceToPlayer...");
			_peerJoinStages[peerID] = "world replication";
			ReplicateSync.SyncPlaceToPlayer(
				plr,
				() =>
				{
					if (plr.IsDeleted || IsShuttingDown)
						return;
					try
					{
						BV.Print(
							$"Auth: world snapshot acknowledged by peer {peerID}; invoking PeerPreInit."
						);
						PeerPreInit?.Invoke(peerID);
					}
					catch (Exception ex)
					{
						BV.PrintErr($"Auth: PeerPreInit failed for peer {peerID}: {ex}");
						DisconnectPeer(
							peerID,
							AuthFailureMessage,
							DisconnectionCodeEnum.AuthFailure
						);
					}
				}
			);
			BV.Print("Auth: SyncPlaceToPlayer returned.");
		}
		catch (Exception ex)
		{
			BV.PrintErr("Auth: SyncPlaceToPlayer failed.");
			BV.PrintErr(ex.ToString());
			DisconnectPeer(peerID, AuthFailureMessage, DisconnectionCodeEnum.AuthFailure);
			return;
		}

		await Globals.Singleton.WaitAsync(ConnectTimeoutSec);

		if (!IsDisconnected && !plr.IsDeleted && !plr.IsReady)
		{
			DisconnectPeer(peerID, ConnectTimeoutMessage, DisconnectionCodeEnum.ConnectTimeout);
			plr.ForceDelete();
		}
	}

	private void ConnectedToServer()
	{
		BV.Print("Connected to server");
		ClientConnected = true;
		ClientConnectedToServer?.Invoke();
		placeReplicationStartTime = Time.GetTicksMsec();
		int generation = ++_clientJoinWatchdogGeneration;
		_ = MonitorClientJoinProgressAsync(generation);
	}

	private async Task MonitorClientJoinProgressAsync(int generation)
	{
		string lastSignature = "";
		string lastPhase = "";
		ulong lastProgressAt = Time.GetTicksMsec();

		while (
			generation == _clientJoinWatchdogGeneration
			&& ClientConnected
			&& !IsDisconnected
			&& !_localPlayerReady
		)
		{
			string phase = GetClientJoinPhase();
			string signature = GetClientJoinProgressSignature();
			if (signature != lastSignature)
			{
				lastSignature = signature;
				lastProgressAt = Time.GetTicksMsec();
			}
			if (phase != lastPhase)
			{
				lastPhase = phase;
				ClientJoinStatusChanged?.Invoke(JoinPhaseStatusText(phase));
			}

			ulong idleMs = Time.GetTicksMsec() - lastProgressAt;
			if (idleMs >= ClientJoinProgressTimeoutSeconds * 1000)
			{
				string reportID = Guid.NewGuid().ToString("N")[..8];
				BV.PrintErr(
					$"[JoinFailure:{reportID}] Client join stalled during {phase}: idleMs={idleMs}, {signature}."
				);
				DisconnectSelf(
					$"Joining stalled during {phase}. Please retry. If this keeps happening, share report ID {reportID} with support.",
					DisconnectionCodeEnum.ConnectionTimeout
				);
				return;
			}

			await Globals.Singleton.WaitAsync(1f);
		}
	}

	private string GetClientJoinProgressSignature() =>
		$"peer={LocalPeerID},place={ReplicateSync.PlaceChunksReceived}/{ReplicateSync.PlaceChunksExpected},"
			+ $"objects={ReplicateSync.InstanceLoadedCount}/{ReplicateSync.InstanceToBeLoadedCount},"
			+ $"transform={TransformSync.SnapshotChunksReceived}/{TransformSync.SnapshotChunksExpected},"
			+ $"placeDone={IsPlaceReplicationDone},transformDone={IsTransformReplicateDone},"
			+ $"scriptsDone={IsClientScriptReplicateDone},playerReady={_localPlayerReady}";

	private static string JoinPhaseStatusText(string phase) => phase switch
	{
		"authentication and world preparation" => "Connected. Authenticating with server...",
		"world replication" => "Receiving world data...",
		"transform synchronization" => "Synchronizing world positions...",
		"script synchronization" => "Synchronizing game scripts...",
		"player setup" => "Preparing your player...",
		_ => "Connecting to game...",
	};

	private void ConnectionFailed(NetworkInstance.NetInstanceErrorEnum netInstanceError)
	{
		BV.Print("NetInstance Failure");
		string errMsg = "Network Instance Failure";
		if (_netInstanceErrorMessages.TryGetValue(netInstanceError, out var preMsg))
		{
			errMsg = preMsg;
		}
		DisconnectSelf(errMsg, DisconnectionCodeEnum.NetInstanceFailure);
	}

	private void ServerDisconnected()
	{
		string phase = GetClientJoinPhase();
		ClientConnected = false;
		// wait one frame in case of disconnected due to other reasons
		Callable
			.From(() =>
			{
				if (!IsDisconnected)
				{
					string reportID = Guid.NewGuid().ToString("N")[..8];
					bool worldTransferFailed = phase == "world replication";
					bool transformTransferFailed = phase == "transform synchronization";
					string reason =
						worldTransferFailed
							? $"World data stopped arriving from the server. Please retry. If this keeps happening, share report ID {reportID} with support."
						: transformTransferFailed
							? $"World positions stopped arriving from the server. Please retry. If this keeps happening, share report ID {reportID} with support."
						: $"Connection to the server was lost during {phase}. Please retry. If this keeps happening, share report ID {reportID} with support.";
					BV.PrintErr(
						$"[JoinFailure:{reportID}] Server transport disconnected during {phase}. "
							+ $"PlaceChunks={ReplicateSync.PlaceChunksReceived}/{ReplicateSync.PlaceChunksExpected}, "
							+ $"TransformChunks={TransformSync.SnapshotChunksReceived}/{TransformSync.SnapshotChunksExpected}, "
							+ $"PlaceReplicated={IsPlaceReplicationDone}, TransformReplicated={IsTransformReplicateDone}, "
							+ $"ScriptsReplicated={IsClientScriptReplicateDone}, LocalPlayerReady={_localPlayerReady}."
					);
					DisconnectionCodeEnum code =
						worldTransferFailed ? DisconnectionCodeEnum.WorldDataTransferInterrupted
						: transformTransferFailed
							? DisconnectionCodeEnum.TransformSynchronizationInterrupted
						: DisconnectionCodeEnum.ConnectionLost;
					DisconnectSelf(reason, code);
				}
			})
			.CallDeferred();
	}

	private string GetClientJoinPhase()
	{
		if (!ClientConnected)
			return "server connection";
		if (!IsPlaceReplicationDone
			&& ReplicateSync.PlaceChunksExpected == 0
			&& ReplicateSync.PlaceChunksReceived == 0)
			return "authentication and world preparation";
		if (!IsPlaceReplicationDone)
			return "world replication";
		if (!IsTransformReplicateDone)
			return "transform synchronization";
		if (!IsClientScriptReplicateDone)
			return "script synchronization";
		if (!_localPlayerReady)
			return "player setup";
		return "game session";
	}

	private void OnServerStarted()
	{
		BV.Print("BrickVerse Server Started");
		if (IsProd)
		{
			_ = ServerAPI.LogServerEvent(ServerEventType.ServerStarted);
		}
		ServerStarted?.Invoke();
	}

	public async void ShutdownServer()
	{
		if (Entry?.IsEmbeddedTest == true)
		{
			Entry.LeaveGame();
			return;
		}
		if (IsProd)
		{
			await ServerAPI.LogServerEvent(ServerEventType.ServerStopped);
		}
		Globals.Singleton.Quit();
	}

	private static void OnSessionStarted()
	{
		BV.Print("BrickVerse Network session started");
	}

	public static async Task<APIValidateResponse> AuthenticatePlayer(
		string token,
		string integrityAuthToken
	)
	{
		return await ServerAPI.ValidatePlayer(token, integrityAuthToken);
	}

	/// <summary>
	/// Called by World Replication when transform is ready
	/// </summary>
	internal void NetWorldSyncd()
	{
		if (IsPlaceReplicationDone)
		{
			return;
		}
		IsPlaceReplicationDone = true;

		InitNodes();

		BV.Print("[Client] World Replicated");
		RpcId(1, nameof(NetReqAllTransform));
	}

	/// <summary>
	/// Called by TransformSync when transform is ready
	/// </summary>
	internal void NetTransformSyncd()
	{
		if (IsTransformReplicateDone)
		{
			return;
		}
		IsTransformReplicateDone = true;
		BV.Print("[Client] Transform Replicated");

		// Request for Localplayer
		if (_players != null)
		{
			RpcId(1, nameof(NetReqAllScripts));
		}
		else
		{
			DisconnectSelf(
				"INTERNAL BUG: Players not found, at transform sync flow",
				DisconnectionCodeEnum.PlayersNotFound
			);
		}
	}

	/// <summary>
	/// Called by ClientScriptSync when scripts is ready
	/// </summary>
	internal void NetScriptSyncd()
	{
		if (IsClientScriptReplicateDone)
		{
			return;
		}
		IsClientScriptReplicateDone = true;

		IsReplicationDone = true;

		BV.Print("[Client] Script Replicated");
		ClientWorldReady?.Invoke();

		BV.Print(
			"[Client] Replication done in: ",
			(Time.GetTicksMsec() - placeReplicationStartTime) / 1000,
			"s"
		);

		// Request for Localplayer
		if (_players != null)
		{
			_ = RequestLocalPlayerUntilReadyAsync();
		}
		else
		{
			DisconnectSelf(
				"INTERNAL BUG: Players not found, at script sync flow",
				DisconnectionCodeEnum.PlayersNotFound
			);
		}
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void NetReqAllTransform()
	{
		if (IsServer)
			_peerJoinStages[RemoteSenderId] = "transform synchronization";
		TransformSync.SyncAllTransformToPeer(RemoteSenderId);
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void NetReqAllScripts()
	{
		if (IsServer)
			_peerJoinStages[RemoteSenderId] = "script synchronization";
		ScriptSync.SyncScriptsToPeer(RemoteSenderId);
	}

	// Emit when localplayer is ready
	public void OnLocalPlayerReady()
	{
		if (_localPlayerReady)
			return;
		_localPlayerReady = true;
		_localPlayerRequestInFlight = false;

		if (Globals.IsInGDEditor && Entry?.IsEmbeddedTest != true)
		{
			DisplayServer.WindowSetTitle($"BrickVerse - Client [{LocalPeerID}]");
		}

		Rpc(nameof(NetPlayerReportReady));
	}

	private async Task RequestLocalPlayerUntilReadyAsync()
	{
		if (_localPlayerReady || _localPlayerRequestInFlight || IsServer)
			return;

		_localPlayerRequestInFlight = true;
		try
		{
			const int maximumAttempts = 30;
			for (int attempt = 1; attempt <= maximumAttempts; attempt++)
			{
				if (_localPlayerReady || IsDisconnected || IsShuttingDown)
					return;

				_players.ReqLocalPlayer();
				if (attempt > 1)
					BV.Print(
						$"[Client] Retrying local player handshake ({attempt}/{maximumAttempts})"
					);
				await Globals.Singleton.WaitAsync(1f);
			}

			if (!_localPlayerReady && !IsDisconnected)
				DisconnectSelf(
					"The server did not finish creating your player. Please rejoin.",
					DisconnectionCodeEnum.PlayerNotFound
				);
		}
		finally
		{
			_localPlayerRequestInFlight = false;
		}
	}

	// Emit when player reports itself as ready
	[NetRpc(
		AuthorityMode.Any,
		TransferMode = TransferMode.Reliable,
		CallLocal = true,
		AllowToServerOnly = false
	)]
	private void NetPlayerReportReady()
	{
		int peerID = RemoteSenderId;
		if (IsServer)
			_peerJoinStages[peerID] = "player setup";
		Player? plr = Root.Players.GetPlayerFromPeerID(peerID);

		if (plr != null && !plr.IsReady)
		{
			ActivePeerIDs.Remove(peerID);
			ActivePeerIDs.Add(peerID);

			if (IsServer)
			{
				plr.IsReady = true;
				plr.Anchored = false;
				plr.Team ??= Root.Teams.GetDefaultTeam();
				plr.Respawn();
				Root.Players.InvokePlayerAdded(plr);
				RpcId(peerID, nameof(NetRecvReportReady));
			}
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetRecvReportReady()
	{
		_clientJoinWatchdogGeneration++;
		ClientReady?.Invoke();

		// Dispatch run client scripts
		try
		{
			Root.DispatchClientScriptRun();
		}
		catch (Exception ex)
		{
			BV.PrintErr(ex);
		}
	}

	// Check authority (if is server/authority, return true)
	public static bool CheckAuthority(int peerID, int authorityID)
	{
		return peerID == 1 || peerID == authorityID;
	}

	[MemoryPackable]
	public partial struct NetReplicateData()
	{
		[JsonInclude]
		public string Name = null!;

		[JsonInclude]
		public string ClassName = null!;

		[JsonInclude]
		public string NodePath = null!;

		[JsonInclude]
		public string ParentNodePath = null!;

		[JsonInclude]
		public string ParentNodeID = null!;

		[JsonInclude]
		public int Authority;

		[JsonInclude]
		public string NetworkID = "";

		[JsonInclude]
		public NetPropReplicateData[] Props = [];

		[JsonInclude]
		public bool IsSyncOnce = false;

		[JsonInclude]
		public int Index = 0;

		[JsonInclude]
		public int Sequence = 0;

		[JsonInclude]
		public string AtomicGroupNetworkID = "";

		[JsonInclude]
		public int AtomicGroupMemberCount = 0;

		[JsonInclude]
		public long ResidencyGeneration = 0;

		public override readonly bool Equals(object? obj)
		{
			return obj is NetReplicateData n && n.NetworkID == NetworkID;
		}

		public override readonly int GetHashCode()
		{
			return NetworkID.GetHashCode();
		}

		public static bool operator ==(NetReplicateData left, NetReplicateData right)
		{
			return left.Equals(right);
		}

		public static bool operator !=(NetReplicateData left, NetReplicateData right)
		{
			return !(left == right);
		}
	}

	[MemoryPackable]
	public partial struct NetPropReplicateData()
	{
		[JsonInclude]
		public string Name = null!;

		[JsonInclude]
		public byte[] ValueRaw = null!;

		[JsonInclude]
		public long Sequence = 0;
	}

	[MemoryPackable]
	public partial class NetPropNetworkedObjectRef
	{
		[JsonInclude]
		public string NetID = null!;

		[MemoryPackIgnore]
		[JsonIgnore]
		public PropertyInfo? TargetProp;
	}

	[MemoryPackable]
	public partial struct NetBatchTransformData()
	{
		[JsonInclude]
		public string NetID = null!;

		[JsonInclude]
		public byte[] Value = null!;

		[JsonInclude]
		public long ResidencyGeneration = 0;
	}

	[MemoryPackable]
	public partial struct NetBatchScriptData()
	{
		[JsonInclude]
		public string NetID = null!;

		[JsonInclude]
		public byte[] Bytecode = null!;
	}

	public enum DisconnectionCodeEnum
	{
		Unknown,
		ConnectionFailure,
		ConnectionTimeout,
		Kicked,
		UserTerminated,
		AuthFailure,
		MultipleDeviceNotAllowed,
		NetworkModeMismatch,
		PlayerNotFound,
		PlayersNotFound,
		DatamodelGone,
		StatusFetchFailure,
		Teleport,
		AuthTimeout,
		AFK,
		ConnectTimeout,
		IntegrityFail,
		NetInstanceFailure,
		ConnectionLost,
		WorldDataTransferInterrupted,
		TransformSynchronizationInterrupted,
	}

	public enum NetworkModeEnum
	{
		Client,
		Creator,
		Renderer,
	}

	[ScriptEnum]
	public enum ClientPlatformEnum
	{
		Desktop,
		Mobile,
		VR,
		Tablet,
		Console,
	}

	private static ClientPlatformEnum ResolveClientPlatform()
	{
		if (XRRuntime.WasRequested())
			return ClientPlatformEnum.VR;
		if (OS.HasFeature("xr") || OS.HasFeature("vr"))
			return ClientPlatformEnum.VR;
		if (OS.HasFeature("console"))
			return ClientPlatformEnum.Console;
		// "mobile-ui" is also enabled by desktop client presets so keyboard/mouse
		// users can opt into the touch-oriented layout. It is a presentation feature,
		// not a trustworthy operating-system claim.
		if (Globals.IsMobileBuild)
		{
			Vector2I viewport = DisplayServer.WindowGetSize();
			return Mathf.Min(viewport.X, viewport.Y) >= 720
				? ClientPlatformEnum.Tablet
				: ClientPlatformEnum.Mobile;
		}
		return ClientPlatformEnum.Desktop;
	}

	internal static bool IsPlatformClaimConsistent(ClientPlatformEnum platform, string platformName)
	{
		string normalized = (platformName ?? string.Empty).Trim().ToLowerInvariant();
		if (normalized is not ("windows" or "macos" or "linux" or "android" or "ios"))
			return false;
		return platform switch
		{
			ClientPlatformEnum.Desktop => normalized is "windows" or "macos" or "linux",
			ClientPlatformEnum.Mobile or ClientPlatformEnum.Tablet => normalized
				is "android"
					or "ios",
			ClientPlatformEnum.VR => true,
			ClientPlatformEnum.Console => true,
			_ => false,
		};
	}

	private class RateLimiters
	{
		public SlidingWindowRateLimiter Reliable = new(
			MaxBroadcastPacketPerSec,
			TimeSpan.FromSeconds(1)
		);
		public SlidingWindowRateLimiter Unreliable = new(
			MaxBroadcastPacketPerSec,
			TimeSpan.FromSeconds(1)
		);
	}

	private class RpcDispatchInfo
	{
		public required MethodInfo Method { get; init; }
		public required NetRpcAttribute Attribute { get; init; }
		public required Type[] ParameterTypes { get; init; }
		public required Action<NetworkedObject, object?[]?> Invoke { get; init; }
	}
}
