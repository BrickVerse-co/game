// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using BrickVerse.Attributes;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Services;
using BrickVerse.Shared;
using BrickVerse.Utils;
using BrickVerse.Utils.Compression;
using Godot;
using static BrickVerse.Datamodel.Services.NetworkService;

namespace BrickVerse.Networking.Synchronizers;

[Internal]
public sealed partial class NetworkReplicateSync : Instance
{
	private const int PlaceReplicationChunkSize = 300;
	private const int MaxPlaceReplicationChunkBytes = 256 * 1024;
	private const int MaxCompressedPlaceChunkBytes = 1000;
	internal const int MaxPlaceReplicationRoundBytes = 2 * 1024 * 1024;
	internal const int MaxDecodedChunkBytes = 512 * 1024;
	internal const int MaxIncomingChunkBytes = 1024 * 1024;
	private const int MaxQueuedIncomingBytes = 16 * 1024 * 1024;
	internal const int MaxQueuedIncomingMessages = 131_072;
	private const int MaxNetworkObjectIDLength = 1024;
	private const int MaxRemovedNetworkObjects = 65_536;
	private const int MaxPlaceReplicationObjects = 1_000_000;
	internal const int MaxPendingPlaceReplicationObjects = 65_536;
	private const int MaxSingleReplicateBytes = 512 * 1024;
	internal const int MaxReplicateRemovesPerMessage = 300;
	internal const int MaxPendingReplicateParents = 4096;
	internal const int MaxPendingReplicatesPerParent = 1024;
	internal const int MaxPendingReplicateCount = 16_384;
	internal const int MaxPendingReplicateBytes = 16 * 1024 * 1024;
	internal const int MaxPendingStreamingObjects = PlaceReplicationChunkSize * 2;
	internal const int MaxTotalStreamingInFlightBytes = 16 * 1024 * 1024;
	private const int PlaceChunksPerFrame = 4;
	private const int PlaceChunksInFlight = 8;
	private const ulong PlaceChunkRetryIntervalMs = 2_000;
	private const int MaxStreamingChunkRetries = 5;
	private const int StablePlaceReplicationPolls = 2;
	private const ulong PlaceReplicationPollIntervalMs = 50;
	private const ulong PlaceReplicationStallTimeoutMs = 30_000;
	private const ulong PlaceReplicationMaximumDurationMs = 300_000;
	private const double StreamingPollIntervalSeconds = 0.25;
	internal NetworkService NetService = null!;

	// Queue for pending replicate data (waiting for node to spawn)
	private sealed record PendingReplicate(NetReplicateData Data, int EstimatedBytes);
	private enum IncomingReplicationKind
	{
		Chunk,
		Replicate,
		Remove,
	}

	private readonly record struct IncomingReplicationMessage(
		IncomingReplicationKind Kind,
		byte[]? Bytes,
		string[]? NetworkIDs,
		bool IsPlaceReplication,
		int Round,
		int Index,
		int Count,
		int ObjectCount,
		bool IsFinal,
		long StreamingSequence,
		int QueuedBytes,
		bool IsStreamingOut
	);

	private readonly Dictionary<string, List<PendingReplicate>> _pendingReplicates = [];
	private int _pendingReplicateCount;
	private int _pendingReplicateBytes;

	public int InstanceLoadedCount = 1;
	public int InstanceToBeLoadedCount = 0;
	public event Action<int, int>? InstanceLoadedProgress;
	private readonly HashSet<string> _removedRef = [];
	private readonly HashSet<NetReplicateData> _worldReplicateSet = [];
	private readonly Queue<IncomingReplicationMessage> _incomingReplicationMessages = new();
	private readonly Dictionary<string, long> _removedNetworkObjects = [];
	private readonly Dictionary<string, long> _localResidencyGenerations = [];
	private readonly Queue<(string NetworkID, long Generation)> _removedNetworkObjectOrder = new();
	private int _queuedIncomingBytes;
	private long _nextRemovalGeneration;
	private long _queuedStreamingSequence;
	private long _lastAppliedStreamingSequence;
	private readonly Dictionary<int, PlaceReplicationSendSession> _placeReplicationSendSessions =
	[];
	private readonly Dictionary<int, StreamingPeerState> _streamingPeers = [];
	private int _streamingInFlightBytes;
	private double _streamingPollElapsed;
	private bool _processingIncomingChunk;
	private bool _hasProcessedIncomingChunk;
	private int _placeChunksReceived;
	private int _placeChunksExpected;
	private int _placeRound = -1;
	private int _placeRoundChunksReceived;
	private int _placeRoundChunksExpected;
	private bool _placeFinalRoundReceived;
	private ulong _placeReplicationStartedAtMsec;
	private ulong _lastReplicationProgressAtMsec;
	internal int PlaceChunksReceived => _placeChunksReceived;
	internal int PlaceChunksExpected => _placeChunksExpected;

	private sealed class PlaceReplicationSendSession(Player player, Action? completed)
	{
		public Player Player { get; } = player;
		public int PeerID => Player.PeerID;
		public byte[][] Chunks { get; set; } = [];
		public Queue<NetworkedObject> PendingObjects { get; } = new();
		public int ObjectCount { get; set; }
		public int Round { get; set; } = -1;
		public int NextChunkIndex { get; set; }
		public int AcknowledgedChunkCount { get; set; }
		public int StablePollCount { get; set; }
		public ulong NextPollAtMsec { get; set; }
		public bool IsFinalRound { get; set; }
		public ulong LastAcknowledgedAtMsec { get; set; }
		public ulong LastRetryAtMsec { get; set; }
		public HashSet<string> SentNetworkIDs { get; } = [];
		public Action? Completed { get; } = completed;
	}

	private sealed class StreamingPeerState(
		Player player,
		HashSet<string> residentIDs,
		bool streamingEnabled
	)
	{
		public Player Player { get; } = player;
		public HashSet<string> ResidentIDs { get; } = residentIDs;
		public Dictionary<string, long> ResidencyGenerations { get; } = [];
		public HashSet<string> PendingIDs { get; } = [];
		public HashSet<string> DesiredIDs { get; } = [];
		public Queue<NetworkedObject> PendingObjects { get; set; } = new();
		public HashSet<string> DirtyIDs { get; } = [];
		public bool StreamingEnabled { get; set; } = streamingEnabled;
		public bool NeedsReconciliation { get; set; } = true;
		public long NextStreamingSequence { get; set; }
		public long InFlightSequence { get; set; }
		public int InFlightRetryCount { get; set; }
		public byte[]? InFlightChunk { get; set; }
		public NetworkedObject[] InFlightObjects { get; set; } = [];
		public string[] InFlightAtomicGroupIDs { get; set; } = [];
		public Dictionary<string, int> AtomicGroupExpectedCounts { get; } = [];
		public Dictionary<string, int> AtomicGroupResidentCounts { get; } = [];
		public Dictionary<string, int> CompletedAtomicGroupCounts { get; } = [];
		public ulong LastStreamingChunkSentAtMsec { get; set; }
	}

	private sealed class ReplicationSnapshot
	{
		private readonly StreamingSpatialIndex<NetworkedObject> _spatialIndex = new();
		public Dictionary<string, int> AtomicGroupCounts { get; } = [];

		public ReplicationSnapshot(NetworkedObject[] objects, StreamingService streaming)
		{
			NetworkedObject[] replicableObjects = objects
				.Where(obj =>
					CanStreamReplicateObject(
						obj.ShouldReplicate,
						obj.GetType().IsDefined(typeof(NoSyncAttribute), false)
					)
				)
				.ToArray();
			NetworkIDs = replicableObjects.Select(obj => obj.NetworkedObjectID).ToHashSet();
			foreach (NetworkedObject obj in replicableObjects)
			{
				Dynamic? atomicGroup = streaming.GetAtomicStreamingRoot(obj);
				if (atomicGroup != null)
					AtomicGroupCounts[atomicGroup.NetworkedObjectID] =
						AtomicGroupCounts.GetValueOrDefault(atomicGroup.NetworkedObjectID) + 1;

				if (
					!streaming.TryGetSpatialStreamingTarget(
						obj,
						out Dynamic target,
						out float maximumDistance
					)
				)
				{
					_spatialIndex.Add(obj, 0, 0, 0, always: true);
					continue;
				}

				Vector3 position = target.GetGlobalPosition();
				_spatialIndex.Add(obj, position.X, position.Z, maximumDistance);
			}
			foreach ((string groupID, int memberCount) in AtomicGroupCounts.ToArray())
				if (memberCount <= 1)
					AtomicGroupCounts.Remove(groupID);
		}

		public HashSet<string> NetworkIDs { get; }

		public IEnumerable<NetworkedObject> GetCandidates(Vector3 focus) =>
			_spatialIndex.Query(focus.X, focus.Z);
	}

	private static readonly bool _useNetworkLog = false;

	static NetworkReplicateSync()
	{
		_useNetworkLog = Globals.GDAvailable && OS.HasFeature("netlog");
	}

	public override void Init()
	{
		SetProcess(true);
		base.Init();
	}

	public void SyncPlaceToPlayer(Player plr, Action? completed = null)
	{
		NetService.Root.NetSendAllPropUpdate(plr.PeerID);

		PlaceReplicationSendSession session = new(plr, completed);
		_placeReplicationSendSessions[plr.PeerID] = session;
		PollPlaceReplication(session);
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable, TransferChannel = 2)]
	private void NetRecvChunk(
		byte[] rawBytes,
		bool isPlaceReplicate,
		int round,
		int chunkIndex,
		int chunkCount,
		int objectCount,
		bool isFinal,
		long streamingSequence
	)
	{
		if (rawBytes == null || rawBytes.Length == 0 || rawBytes.Length > MaxIncomingChunkBytes)
		{
			RejectIncomingChunk($"invalid compressed size {rawBytes?.Length ?? 0}");
			return;
		}

		if (
			chunkCount <= 0
			|| chunkIndex < 0
			|| chunkIndex >= chunkCount
			|| objectCount < 0
			|| objectCount > MaxPlaceReplicationObjects
			|| chunkCount > Math.Max(1, objectCount)
		)
		{
			RejectIncomingChunk(
				$"invalid metadata index={chunkIndex}, count={chunkCount}, objects={objectCount}"
			);
			return;
		}
		if (
			!HasValidStreamingChunkMetadata(streamingSequence, chunkIndex, chunkCount)
			|| (isPlaceReplicate && streamingSequence != 0)
		)
		{
			RejectIncomingChunk($"invalid streaming sequence {streamingSequence}");
			return;
		}
		if (!isPlaceReplicate && streamingSequence > 0)
		{
			if (streamingSequence <= _lastAppliedStreamingSequence)
			{
				RpcId(1, nameof(NetAckStreamingChunk), streamingSequence);
				return;
			}
			if (streamingSequence == _queuedStreamingSequence)
				return;
			if (_queuedStreamingSequence != 0)
			{
				RejectIncomingChunk(
					$"streaming sequence {streamingSequence} arrived while {_queuedStreamingSequence} is still queued"
				);
				return;
			}
		}

		if (isPlaceReplicate)
		{
			if (round == 0 && chunkIndex == 0 && _placeChunksReceived == 0)
			{
				_lastAppliedStreamingSequence = 0;
				_queuedStreamingSequence = 0;
				_localResidencyGenerations.Clear();
				NetService.TransformSync.ClearPendingTransforms();
			}

			// Recovery retransmits already-sent chunks. Re-acknowledge applied
			// data without applying it twice or resetting the inactivity watchdog.
			if (round >= 0 && round < _placeRound)
			{
				RpcId(1, nameof(NetAckPlaceReplicationChunk), round, chunkIndex);
				return;
			}
			if (round == _placeRound && chunkCount == _placeRoundChunksExpected
				&& chunkIndex < _placeRoundChunksReceived)
			{
				RpcId(1, nameof(NetAckPlaceReplicationChunk), round, _placeRoundChunksReceived - 1);
				return;
			}

			int queuedForRound = _incomingReplicationMessages.Count(message =>
				message.Kind == IncomingReplicationKind.Chunk
				&& message.IsPlaceReplication
				&& message.Round == round
			);
			if (
				round == _placeRound + 1
				&& chunkIndex == 0
				&& _placeRoundChunksReceived == _placeRoundChunksExpected
			)
			{
				_placeRound = round;
				_placeRoundChunksReceived = 0;
				_placeRoundChunksExpected = chunkCount;
				_placeChunksExpected += chunkCount;
				InstanceToBeLoadedCount += objectCount;
			}

			int expectedIndex = _placeRoundChunksReceived + queuedForRound;
			if (round == _placeRound && chunkCount == _placeRoundChunksExpected
				&& chunkIndex < expectedIndex)
				return; // Already queued; acknowledge only after it is applied.
			if (
				round != _placeRound
				|| chunkCount != _placeRoundChunksExpected
				|| chunkIndex != expectedIndex
			)
			{
				RejectIncomingChunk(
					$"inconsistent or out-of-order metadata round={round}, index={chunkIndex}, expectedRound={_placeRound}, expectedIndex={expectedIndex}, count={chunkCount}, objects={objectCount}"
				);
				return;
			}

			if (_placeReplicationStartedAtMsec == 0)
			{
				_placeReplicationStartedAtMsec = Time.GetTicksMsec();
				_lastReplicationProgressAtMsec = _placeReplicationStartedAtMsec;
			}
		}

		if (_queuedIncomingBytes > MaxQueuedIncomingBytes - rawBytes.Length)
		{
			RejectIncomingChunk("queued replication data exceeded the 16 MiB limit");
			return;
		}
		if (!CanQueueIncomingMessage(_incomingReplicationMessages.Count))
		{
			RejectIncomingChunk(
				$"queued replication data exceeded the {MaxQueuedIncomingMessages}-message limit"
			);
			return;
		}
		if (!isPlaceReplicate && streamingSequence > 0)
			_queuedStreamingSequence = streamingSequence;

		_incomingReplicationMessages.Enqueue(
			new(
				IncomingReplicationKind.Chunk,
				rawBytes,
				null,
				isPlaceReplicate,
				round,
				chunkIndex,
				chunkCount,
				objectCount,
				isFinal,
				streamingSequence,
				rawBytes.Length,
				false
			)
		);
		_queuedIncomingBytes += rawBytes.Length;
		if (isPlaceReplicate)
			_lastReplicationProgressAtMsec = Time.GetTicksMsec();
	}

	private void RejectIncomingChunk(string reason)
	{
		BV.PrintErr("Rejected world replication chunk: ", reason);
		NetService.DisconnectSelf(
			"The server sent invalid world data. Please retry.",
			DisconnectionCodeEnum.ConnectionFailure
		);
	}

	private async void ProcessNextIncomingChunk()
	{
		if (_processingIncomingChunk || _incomingReplicationMessages.Count == 0)
			return;

		_processingIncomingChunk = true;
		try
		{
			// Let the scene finish replacing the loading world before applying objects.
			if (!_hasProcessedIncomingChunk)
			{
				await Globals.Singleton.WaitFrame();
				await Globals.Singleton.WaitFrame();
			}
			int processedObjects = 0;
			while (
				_incomingReplicationMessages.Count > 0
				&& processedObjects < PlaceReplicationChunkSize
			)
			{
				IncomingReplicationMessage incoming = _incomingReplicationMessages.Dequeue();
				int objectsBeforeMessage = processedObjects;
				_queuedIncomingBytes -= incoming.QueuedBytes;
				_hasProcessedIncomingChunk = true;
				switch (incoming.Kind)
				{
					case IncomingReplicationKind.Chunk:
						processedObjects += ProcessIncomingChunk(
							incoming.Bytes!,
							incoming.IsPlaceReplication,
							incoming.StreamingSequence > 0,
							incoming.StreamingSequence
						);
						if (incoming.IsPlaceReplication)
						{
							_placeChunksReceived++;
							_placeRoundChunksReceived++;
							_placeFinalRoundReceived |= incoming.IsFinal;
							_lastReplicationProgressAtMsec = Time.GetTicksMsec();
							RpcId(1, nameof(NetAckPlaceReplicationChunk), incoming.Round, incoming.Index);
						}
						else if (incoming.StreamingSequence > 0)
						{
							_lastAppliedStreamingSequence = incoming.StreamingSequence;
							_queuedStreamingSequence = 0;
							RpcId(1, nameof(NetAckStreamingChunk), incoming.StreamingSequence);
						}
						if (processedObjects == objectsBeforeMessage)
							processedObjects++;
						break;
					case IncomingReplicationKind.Replicate:
						ProcessIncomingReplicate(incoming.Bytes!);
						processedObjects++;
						break;
					case IncomingReplicationKind.Remove:
						string[] networkIDs = incoming.NetworkIDs!;
						foreach (string networkID in networkIDs)
							ApplyIncomingReplicateRemove(networkID, incoming.IsStreamingOut);
						processedObjects += networkIDs.Length;
						break;
				}
			}
		}
		catch (Exception ex)
		{
			string reportID = Guid.NewGuid().ToString("N")[..8];
			BV.PrintErr(
				$"[JoinFailure:{reportID}] Failed to apply world data after {_placeChunksReceived}/{_placeChunksExpected} chunks: {ex}"
			);
			NetService.DisconnectSelf(
				$"Could not load world data. Please retry. If this keeps happening, share report ID {reportID} with support.",
				DisconnectionCodeEnum.ConnectionFailure
			);
		}
		finally
		{
			_processingIncomingChunk = false;
		}

		TryCompletePlaceReplication();
	}

	private int ProcessIncomingChunk(
		byte[] rawBytes,
		bool isPlaceReplicate,
		bool isStreamingChunk,
		long streamingSequence
	)
	{
		NetReplicateData[] netObjsData = SerializeUtils.Deserialize<NetReplicateData[]>(
			ZstdCompressionUtils.Decompress(rawBytes, MaxDecodedChunkBytes)
		)!;
		if (netObjsData.Length > PlaceReplicationChunkSize)
			throw new NetworkException(
				$"Replication chunk contains {netObjsData.Length} objects, above the {PlaceReplicationChunkSize}-object limit."
			);
		NetReplicateData[][] chunked = ArrayUtils.Chunk(netObjsData, PlaceReplicationChunkSize);

		foreach (NetReplicateData data in netObjsData)
		{
			if (!HasValidAtomicGroupMetadata(data.AtomicGroupNetworkID, data.AtomicGroupMemberCount))
				throw new NetworkException("Replication chunk contains invalid atomic group metadata.");
			if (
				!HasValidResidencyGeneration(data.ResidencyGeneration)
				|| (isPlaceReplicate && data.ResidencyGeneration != 0)
				|| (isStreamingChunk && data.ResidencyGeneration != streamingSequence)
			)
				throw new NetworkException("Replication chunk contains invalid residency generation metadata.");
			if (!TryRecordLocalResidencyGeneration(data.NetworkID, data.ResidencyGeneration))
				continue;
			ClearNetworkObjectRemoval(data.NetworkID);
			// If already exists, continue
			if (Root.NetworkObjects.ContainsKey(data.NetworkID))
				continue;
			if (isPlaceReplicate)
			{
				_worldReplicateSet.Add(data);
			}
		}

		foreach (NetReplicateData[] chunk in chunked)
		{
			foreach (NetReplicateData data in chunk)
			{
				if (!IsLocalResidencyGenerationCurrent(data.NetworkID, data.ResidencyGeneration))
				{
					if (isPlaceReplicate)
					{
						_worldReplicateSet.Remove(data);
						CountInstanceLoaded(null);
					}
					continue;
				}
				if (_useNetworkLog)
				{
					BV.Print($"[Net] [{NetService.LocalPeerID}] on the way {data.NodePath}");
				}
				if (isPlaceReplicate && Root.NetworkObjects.ContainsKey(data.NetworkID))
				{
					if (
						!string.IsNullOrEmpty(data.AtomicGroupNetworkID)
						&& Root.GetNetObjectFromID(data.NetworkID) is NetworkedObject existingMember
					)
						NetService.Root.Streaming.NotifyReplicatedAtomicMember(
							existingMember,
							data.AtomicGroupNetworkID,
							data.AtomicGroupMemberCount
						);
					// Existing local objects are already materialized, but still count
					// toward the server snapshot total or the loading screen never ends.
					CountInstanceLoaded(null);
					continue;
				}

				if (data.ParentNodeID == null)
				{
					if (_useNetworkLog)
					{
						BV.Print($"[Net] [{NetService.LocalPeerID}] {data.NodePath} no parent");
					}
					if (isPlaceReplicate)
						_worldReplicateSet.Remove(data);
					CountInstanceLoaded(null);
					continue;
				}

				string parentID = data.ParentNodeID;
				string parentPath = data.ParentNodePath;
				NetworkedObject? parentNode = NetService.Root.GetNetObjectFromID(parentID);

				// Fallback to path;
				parentNode ??= NetService.Root.GetNetObj(parentPath);

				if (!NetService.IsPlaceReplicationDone)
				{
					// Check for deleted parents
					bool removed = false;
					foreach (string removedParentPath in _removedRef.ToArray())
					{
						if (removedParentPath != "" && parentPath.StartsWith(removedParentPath))
						{
							if (_useNetworkLog)
							{
								BV.Print(
									$"[Net] [{NetService.LocalPeerID}] {data.NodePath} Removed ref {removedParentPath}"
								);
							}
							_removedRef.Remove(removedParentPath);
							removed = true;
							break;
						}
					}

					if (removed)
					{
						if (_useNetworkLog)
						{
							BV.Print($"[Net] [{NetService.LocalPeerID}] {data.NodePath} removed");
						}
						if (isPlaceReplicate)
							_worldReplicateSet.Remove(data);
						CountInstanceLoaded(null);
						continue;
					}
				}

				if (parentNode != null)
				{
					bool wasMaterialized =
						NetService.Root.GetNetObjectFromID(data.NetworkID) != null;
					if (_useNetworkLog)
					{
						BV.Print(
							$"[Net] [{NetService.LocalPeerID}] Chunk Replicate {data.NodePath}"
						);
					}
					parentNode?.RecvReplicate(data);
					NetworkedObject? materialized = NetService.Root.GetNetObjectFromID(data.NetworkID);
					if (!wasMaterialized && materialized != null)
					{
						if (!string.IsNullOrEmpty(data.AtomicGroupNetworkID))
							NetService.Root.Streaming.NotifyReplicatedAtomicMember(
								materialized,
								data.AtomicGroupNetworkID,
								data.AtomicGroupMemberCount
							);
						else if (isStreamingChunk && materialized is Dynamic streamedIn)
							NetService.Root.Streaming.NotifyReplicatedStreamIn(streamedIn);
					}
				}
				else
				{
					if (_useNetworkLog)
					{
						BV.Print($"[Net] [{NetService.LocalPeerID}] Pending {data.NodePath}");
					}
					if (!TryQueuePendingReplicate(parentID, data))
						throw new NetworkException(
							$"Pending replication limit reached while waiting for parent '{parentID}'."
						);
				}
			}
		}
		return netObjsData.Length;
	}

	public void SendChunk(
		NetworkedObject[] netObjs,
		Player plr,
		bool isPlaceReplicate = false,
		Action? completed = null,
		bool initializeObjects = false
	)
	{
		if (isPlaceReplicate)
		{
			// Keep this public entry point safe for older callers. The live DataModel is
			// deliberately polled instead of trusting the caller's stale array.
			PlaceReplicationSendSession session = new(plr, completed);
			_placeReplicationSendSessions[plr.PeerID] = session;
			PollPlaceReplication(session);
			return;
		}

		NetReplicateData[] packed = PackNetObjs(netObjs, initializeObjects);
		StampResidencyGenerations(packed, plr.PeerID);
		List<NetReplicateData[]> chunks = BuildChunks(packed);
		List<byte[]> compressedChunks = [];
		foreach (NetReplicateData[] chunk in chunks)
			compressedChunks.Add(CompressIncrementalChunk(chunk));

		for (int i = 0; i < compressedChunks.Count; i++)
			RpcId(
				plr.PeerID,
				nameof(NetRecvChunk),
				compressedChunks[i],
				false,
				-1,
				i,
				compressedChunks.Count,
				packed.Length,
				false,
				0L
			);
	}

	private void PollPlaceReplication(PlaceReplicationSendSession session)
	{
		ReplicationSnapshot? replicationSnapshot = null;
		PollPlaceReplication(session, ref replicationSnapshot);
	}

	private void PollPlaceReplication(
		PlaceReplicationSendSession session,
		ref ReplicationSnapshot? replicationSnapshot
	)
	{
		if (session.Chunks.Length != 0 || Time.GetTicksMsec() < session.NextPollAtMsec)
			return;

		ReplicationSnapshot allReplicateObjects = GetReplicationSnapshot(ref replicationSnapshot);
		if (session.PendingObjects.Count == 0)
		{
			foreach (
				NetworkedObject obj in GetDesiredObjects(
					session.Player,
					session.SentNetworkIDs,
					allReplicateObjects
				)
			)
			{
				if (session.SentNetworkIDs.Contains(obj.NetworkedObjectID))
					continue;
				if (!CanQueuePlaceReplicateObject(session.PendingObjects.Count))
					break;
				session.PendingObjects.Enqueue(obj);
			}
		}

		List<NetReplicateData> packedRound = [];
		int packedRoundBytes = 0;
		while (session.PendingObjects.Count > 0)
		{
			NetworkedObject obj = session.PendingObjects.Peek();
			if (
				obj.IsDeleted
				|| session.SentNetworkIDs.Contains(obj.NetworkedObjectID)
			)
			{
				session.PendingObjects.Dequeue();
				continue;
			}

			NetReplicateData[] next = PackNetObjs(
				[obj],
				true,
				allReplicateObjects.AtomicGroupCounts
			);
			if (next.Length == 0)
			{
				session.PendingObjects.Dequeue();
				continue;
			}

			int nextBytes = SerializeUtils.Serialize(new[] { next[0] }).Length;
			if (!CanAddToPlaceReplicationRound(packedRoundBytes, nextBytes))
			{
				if (packedRound.Count == 0)
					throw new NetworkException(
						$"Replication object '{next[0].NetworkID}' exceeds the {MaxPlaceReplicationRoundBytes}-byte join round limit."
					);
				break;
			}

			session.PendingObjects.Dequeue();
			packedRound.Add(next[0]);
			packedRoundBytes += nextBytes;
		}

		NetReplicateData[] packed = [.. packedRound];

		if (packed.Length == 0 && ++session.StablePollCount < StablePlaceReplicationPolls)
		{
			session.NextPollAtMsec = Time.GetTicksMsec() + PlaceReplicationPollIntervalMs;
			return;
		}

		session.IsFinalRound = packed.Length == 0;
		session.StablePollCount = session.IsFinalRound ? session.StablePollCount : 0;
		foreach (NetReplicateData data in packed)
			session.SentNetworkIDs.Add(data.NetworkID);

		List<byte[]> compressedChunks = [];
		foreach (NetReplicateData[] chunk in BuildChunks(packed))
			AppendCompressedChunks(chunk, compressedChunks);

		session.Round++;
		session.Chunks = [.. compressedChunks];
		session.ObjectCount = packed.Length;
		session.NextChunkIndex = 0;
		session.AcknowledgedChunkCount = 0;
		session.LastAcknowledgedAtMsec = Time.GetTicksMsec();
		session.LastRetryAtMsec = session.LastAcknowledgedAtMsec;
		long totalBytes = compressedChunks.Sum(chunk => (long)chunk.Length);
		BV.Print(
			$"[JoinReplication] Peer {session.PeerID} round {session.Round}: objects={packed.Length}, chunks={compressedChunks.Count}, compressedBytes={totalBytes}, final={session.IsFinalRound}."
		);
		SendNextPlaceReplicationChunks(session);
	}

	internal static bool CanAddToPlaceReplicationRound(int currentBytes, int nextBytes) =>
		nextBytes >= 0
		&& nextBytes <= MaxPlaceReplicationRoundBytes
		&& currentBytes >= 0
		&& currentBytes <= MaxPlaceReplicationRoundBytes - nextBytes;

	private static void AppendCompressedChunks(NetReplicateData[] objects, List<byte[]> output)
	{
		byte[] compressed = ZstdCompressionUtils.Compress(SerializeUtils.Serialize(objects));
		if (compressed.Length <= MaxCompressedPlaceChunkBytes || objects.Length <= 1)
		{
			if (compressed.Length > MaxIncomingChunkBytes)
				throw new NetworkException(
					$"Replication object '{(objects.Length > 0 ? objects[0].NetworkID : "<empty>")}' exceeds the {MaxIncomingChunkBytes}-byte compressed chunk limit."
				);
			output.Add(compressed);
			return;
		}

		int middle = objects.Length / 2;
		AppendCompressedChunks(objects[..middle], output);
		AppendCompressedChunks(objects[middle..], output);
	}

	private static byte[] CompressIncrementalChunk(NetReplicateData[] objects)
	{
		byte[] serialized = SerializeUtils.Serialize(objects);
		if (serialized.Length > MaxDecodedChunkBytes)
			throw new NetworkException(
				$"Incremental replication chunk exceeds the {MaxDecodedChunkBytes}-byte decoded limit."
			);

		byte[] compressed = ZstdCompressionUtils.Compress(serialized);
		if (compressed.Length > MaxIncomingChunkBytes)
			throw new NetworkException(
				$"Incremental replication chunk exceeds the {MaxIncomingChunkBytes}-byte compressed limit."
			);

		return compressed;
	}

	private void SendNextPlaceReplicationChunks(PlaceReplicationSendSession session)
	{
		ulong now = Time.GetTicksMsec();
		if (session.NextChunkIndex > session.AcknowledgedChunkCount
			&& now - session.LastAcknowledgedAtMsec >= PlaceChunkRetryIntervalMs
			&& now - session.LastRetryAtMsec >= PlaceChunkRetryIntervalMs)
		{
			session.LastRetryAtMsec = now;
			BV.PrintWarn($"[JoinReplication] Retrying peer {session.PeerID} round {session.Round}: "
				+ $"acknowledged={session.AcknowledgedChunkCount}, sent={session.NextChunkIndex}/{session.Chunks.Length}, "
				+ $"idleMs={now - session.LastAcknowledgedAtMsec}.");
			// Only retry the bounded in-flight window, never the entire world.
			for (int index = session.AcknowledgedChunkCount; index < session.NextChunkIndex; index++)
				SendPlaceReplicationChunk(session, index);
		}

		int sent = 0;
		while (
			session.NextChunkIndex < session.Chunks.Length
			&& session.NextChunkIndex - session.AcknowledgedChunkCount < PlaceChunksInFlight
			&& sent++ < PlaceChunksPerFrame
		)
			SendPlaceReplicationChunk(session, session.NextChunkIndex++);
	}

	private void SendPlaceReplicationChunk(PlaceReplicationSendSession session, int chunkIndex)
	{
		RpcId(
			session.PeerID,
			nameof(NetRecvChunk),
			session.Chunks[chunkIndex],
			true,
			session.Round,
			chunkIndex,
			session.Chunks.Length,
			session.ObjectCount,
			session.IsFinalRound,
			0L
		);
	}

	internal static int AdvanceChunkAcknowledgement(int acknowledged, int sent, int index) =>
		index >= acknowledged && index < sent ? index + 1 : acknowledged;

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable, TransferChannel = 2)]
	private void NetAckPlaceReplicationChunk(int round, int chunkIndex)
	{
		if (!NetService.IsServer)
			return;

		int peerID = RemoteSenderId;
		if (
			!_placeReplicationSendSessions.TryGetValue(
				peerID,
				out PlaceReplicationSendSession? session
			)
		)
			return;

		if (round != session.Round)
			return; // An acknowledgement for an earlier retransmitted round.

		int acknowledged = AdvanceChunkAcknowledgement(
			session.AcknowledgedChunkCount, session.NextChunkIndex, chunkIndex);
		if (acknowledged == session.AcknowledgedChunkCount)
			return;

		// The receiver applies chunks in order, so a later acknowledgement also
		// proves earlier chunks were applied. Never acknowledge unsent data.
		session.AcknowledgedChunkCount = acknowledged;
		session.LastAcknowledgedAtMsec = Time.GetTicksMsec();
		if (session.AcknowledgedChunkCount == session.Chunks.Length)
		{
			if (session.IsFinalRound)
			{
				_placeReplicationSendSessions.Remove(peerID);
				RemoveStreamingPeer(peerID);
				StreamingPeerState streamingState = new(
					session.Player,
					session.SentNetworkIDs,
					NetService.Root.Streaming.Enabled
				);
				_streamingPeers[peerID] = streamingState;
				ReplicationSnapshot? snapshot = null;
				UpdateAtomicGroupCounts(
					streamingState,
					GetDesiredObjects(
						session.Player,
						streamingState.ResidentIDs,
						GetReplicationSnapshot(ref snapshot)
					)
				);
				SendCompletedAtomicGroupMarkers(streamingState);
				BV.Print(
					$"[JoinReplication] Peer {peerID} completed dynamic world replication after {session.Round + 1} rounds and {session.SentNetworkIDs.Count} objects."
				);
				session.Completed?.Invoke();
				return;
			}

			session.Chunks = [];
			session.NextPollAtMsec = Time.GetTicksMsec() + PlaceReplicationPollIntervalMs;
			return;
		}
		SendNextPlaceReplicationChunks(session);
	}

	internal string GetPlaceReplicationSendStatus(int peerID) =>
		_placeReplicationSendSessions.TryGetValue(peerID, out PlaceReplicationSendSession? session)
			? $"round={session.Round}, acknowledged={session.AcknowledgedChunkCount}, sent={session.NextChunkIndex}/{session.Chunks.Length}, "
				+ $"ackIdleMs={Time.GetTicksMsec() - session.LastAcknowledgedAtMsec}"
			: "no active world snapshot";

	internal void CancelPlaceReplicationSend(int peerID)
	{
		_placeReplicationSendSessions.Remove(peerID);
		RemoveStreamingPeer(peerID);
	}

	internal static List<NetReplicateData[]> BuildChunks(NetReplicateData[] objects)
	{
		List<NetReplicateData[]> chunks = [];
		List<NetReplicateData> current = [];
		int estimatedBytes = 0;

		foreach (NetReplicateData item in objects)
		{
			int itemBytes = SerializeUtils.Serialize(new[] { item }).Length;
			if (itemBytes > MaxDecodedChunkBytes)
				throw new NetworkException(
					$"Replication object '{item.NetworkID}' exceeds the {MaxDecodedChunkBytes}-byte decoded limit."
				);

			if (
				current.Count > 0
				&& (
					current.Count >= PlaceReplicationChunkSize
					|| estimatedBytes + itemBytes > MaxPlaceReplicationChunkBytes
				)
			)
			{
				chunks.Add([.. current]);
				current.Clear();
				estimatedBytes = 0;
			}

			current.Add(item);
			estimatedBytes += itemBytes;
		}

		if (current.Count > 0 || chunks.Count == 0)
			chunks.Add([.. current]);

		return chunks;
	}

	// Fallsafe for pending replicates
	public override void Process(double delta)
	{
		base.Process(delta);
		if (NetService.IsDisconnected)
			return;
		if (NetService.IsServer)
		{
			ReplicationSnapshot? replicationSnapshot = null;
			foreach (
				PlaceReplicationSendSession session in _placeReplicationSendSessions.Values.ToArray()
			)
			{
				try
				{
					PollPlaceReplication(session, ref replicationSnapshot);
					SendNextPlaceReplicationChunks(session);
				}
				catch (Exception ex)
				{
					_placeReplicationSendSessions.Remove(session.PeerID);
					string reportID = Guid.NewGuid().ToString("N")[..8];
					BV.PrintErr(
						$"[JoinFailure:{reportID}] Failed to poll world objects for peer {session.PeerID}: {ex}"
					);
					NetService.DisconnectPeer(
						session.PeerID,
						$"Could not prepare world data. Please retry. If this keeps happening, share report ID {reportID} with support.",
						DisconnectionCodeEnum.ConnectionFailure
					);
				}
			}

			bool hasStreamingReconciliationWork = _streamingPeers.Values.Any(state =>
				state.StreamingEnabled
				|| state.NeedsReconciliation
				|| state.PendingIDs.Count > 0
				|| state.InFlightSequence != 0
			);
			if (
				ShouldPollStreamingPeers(
					NetService.IsServer,
					NetService.Root.Streaming.Enabled,
					_streamingPeers.Count,
					hasStreamingReconciliationWork
				)
			)
			{
				_streamingPollElapsed += delta;
				if (_streamingPollElapsed >= StreamingPollIntervalSeconds)
				{
					_streamingPollElapsed = 0;
					foreach (StreamingPeerState peer in _streamingPeers.Values.ToArray())
					{
						try
						{
							UpdatePeerStreaming(
								peer,
								GetReplicationSnapshot(ref replicationSnapshot)
							);
						}
						catch (Exception ex)
						{
							DisconnectPeerForStreamingFailure(peer.Player.PeerID, ex);
						}
					}
				}
			}
			else
			{
				_streamingPollElapsed = 0;
			}
		}
		ProcessNextIncomingChunk();
		CheckPlaceReplicationTimeout();

		// Debugging magic key
		if (Input.IsActionJustPressed("magic"))
		{
			foreach (var item in _worldReplicateSet)
			{
				BV.Print(item.NodePath, " netID: ", item.NetworkID);
			}
		}

		// Check for pending replications
		if (_pendingReplicates.Count == 0)
		{
			return;
		}

		foreach (string key in _pendingReplicates.Keys.ToArray())
		{
			NetworkedObject? node = NetService.Root.GetNetObjectFromID(key);
			if (
				node == null
				&& _pendingReplicates.TryGetValue(key, out List<PendingReplicate>? pending)
			)
			{
				// A parent may become available under its stable path without being
				// registered under the server's ID (notably for pre-created objects).
				// Retry the same path fallback used during initial chunk application.
				string parentPath = pending.Count > 0 ? pending[0].Data.ParentNodePath : "";
				if (!string.IsNullOrEmpty(parentPath))
					node = NetService.Root.GetNetObj(parentPath);
			}
			if (node != null)
			{
				ResolvePendingReplications(key, node);
			}
		}
	}

	private void UpdatePeerStreaming(
		StreamingPeerState state,
		ReplicationSnapshot allReplicateObjects
	)
	{
		if (state.Player.IsDeleted || state.Player.PeerID <= 1)
		{
			RemoveStreamingPeer(state.Player.PeerID);
			return;
		}

		state.StreamingEnabled = NetService.Root.Streaming.Enabled;
		NetworkedObject[] desired = GetDesiredObjects(
			state.Player,
			state.ResidentIDs,
			allReplicateObjects
		).ToArray();
		HashSet<string> desiredIDs = desired.Select(obj => obj.NetworkedObjectID).ToHashSet();
		state.DesiredIDs.Clear();

		HashSet<string> inFlightIDs = state
			.InFlightObjects.Select(obj => obj.NetworkedObjectID)
			.ToHashSet();
		Queue<NetworkedObject> retainedPendingObjects = new();
		while (state.PendingObjects.Count > 0)
		{
			NetworkedObject obj = state.PendingObjects.Dequeue();
			string id = obj.NetworkedObjectID;
			if (!obj.IsDeleted && desiredIDs.Contains(id) && !state.ResidentIDs.Contains(id))
			{
				retainedPendingObjects.Enqueue(obj);
			}
			else if (!inFlightIDs.Contains(id))
			{
				state.PendingIDs.Remove(id);
			}
		}
		state.PendingObjects = retainedPendingObjects;

		foreach (string id in state.PendingIDs.ToArray())
		{
			if (desiredIDs.Contains(id))
				state.DesiredIDs.Add(id);
			else if (!inFlightIDs.Contains(id))
				state.PendingIDs.Remove(id);
		}

		foreach (NetworkedObject obj in desired)
		{
			string id = obj.NetworkedObjectID;
			if (state.ResidentIDs.Contains(id))
				continue;
			if (state.PendingIDs.Contains(id))
			{
				state.DesiredIDs.Add(id);
				continue;
			}
			if (!CanQueueStreamingObject(state.PendingIDs.Count))
				continue;
			state.PendingIDs.Add(id);
			state.DesiredIDs.Add(id);
			state.PendingObjects.Enqueue(obj);
		}
		if (!state.StreamingEnabled)
		{
			state.NeedsReconciliation =
				state.PendingIDs.Count > 0
				|| desired.Any(obj => !state.ResidentIDs.Contains(obj.NetworkedObjectID));
		}

		HashSet<string> leavingIDs = state
			.ResidentIDs.Where(id => !desiredIDs.Contains(id))
			.ToHashSet();
		List<string> streamedOutRoots = [];
		foreach (string id in leavingIDs)
		{
			NetworkedObject? obj = NetService.Root.GetNetObjectFromID(id);
			if (
				obj == null
				|| obj.NetworkParent == null
				|| !leavingIDs.Contains(obj.NetworkParent.NetworkedObjectID)
			)
				streamedOutRoots.Add(id);
			state.ResidentIDs.Remove(id);
			state.ResidencyGenerations.Remove(id);
			state.DirtyIDs.Remove(id);
		}
		UpdateAtomicGroupCounts(state, desired);
		SendCompletedAtomicGroupMarkers(state);
		SendReplicateRemoveBatch(state.Player.PeerID, streamedOutRoots, true);

		PumpStreamingReplication(state);
	}

	private void PumpStreamingReplication(StreamingPeerState state)
	{
		if (state.InFlightSequence != 0)
		{
			if (state.InFlightChunk == null)
				throw new NetworkException("Streaming sequence has no in-flight payload.");
			ulong now = Time.GetTicksMsec();
			if (
				now - state.LastStreamingChunkSentAtMsec >= PlaceChunkRetryIntervalMs
			)
			{
				if (!CanRetryStreamingChunk(state.InFlightRetryCount))
					throw new NetworkException(
						$"Peer {state.Player.PeerID} did not acknowledge streaming sequence {state.InFlightSequence}."
					);
				state.InFlightRetryCount++;
				state.LastStreamingChunkSentAtMsec = now;
				BV.PrintWarn(
					$"[StreamingReplication] Retrying peer {state.Player.PeerID} sequence {state.InFlightSequence}."
				);
				SendStreamingChunk(state);
			}
			return;
		}
		if (!CanReserveStreamingChunk(_streamingInFlightBytes, MaxIncomingChunkBytes))
			return;

		List<NetworkedObject> batchObjects = [];
		List<NetReplicateData> batchData = [];
		int batchBytes = 0;
		while (state.PendingObjects.Count > 0 && batchObjects.Count < PlaceReplicationChunkSize)
		{
			NetworkedObject obj = state.PendingObjects.Peek();
			string id = obj.NetworkedObjectID;
			if (obj.IsDeleted || !state.DesiredIDs.Contains(id) || state.ResidentIDs.Contains(id))
			{
				state.PendingObjects.Dequeue();
				state.PendingIDs.Remove(id);
				continue;
			}

			NetReplicateData[] packed = PackNetObjs(
				[obj],
				true,
				state.AtomicGroupExpectedCounts
			);
			if (packed.Length == 0)
			{
				state.PendingObjects.Dequeue();
				state.PendingIDs.Remove(id);
				continue;
			}

			int itemBytes = SerializeUtils.Serialize(new[] { packed[0] }).Length;
			if (itemBytes > MaxDecodedChunkBytes)
				throw new NetworkException(
					$"Streaming object '{id}' exceeds the {MaxDecodedChunkBytes}-byte decoded limit."
				);
			if (!CanAddToStreamingChunk(batchObjects.Count, batchBytes, itemBytes))
				break;

			state.PendingObjects.Dequeue();
			batchObjects.Add(obj);
			batchData.Add(packed[0]);
			batchBytes += itemBytes;
		}

		if (batchObjects.Count == 0)
			return;
		if (state.NextStreamingSequence == long.MaxValue)
			throw new NetworkException("Streaming sequence number exhausted.");
		long streamingSequence = state.NextStreamingSequence + 1;
		for (int index = 0; index < batchData.Count; index++)
		{
			NetReplicateData data = batchData[index];
			data.ResidencyGeneration = streamingSequence;
			batchData[index] = data;
		}

		byte[] compressedChunk = CompressIncrementalChunk([.. batchData]);
		state.NextStreamingSequence = streamingSequence;
		state.InFlightSequence = streamingSequence;
		state.InFlightRetryCount = 0;
		state.InFlightChunk = compressedChunk;
		_streamingInFlightBytes += state.InFlightChunk.Length;
		state.InFlightObjects = [.. batchObjects];
		state.InFlightAtomicGroupIDs = batchData
			.Select(data => data.AtomicGroupNetworkID)
			.ToArray();
		state.LastStreamingChunkSentAtMsec = Time.GetTicksMsec();
		SendStreamingChunk(state);
	}

	private void SendStreamingChunk(StreamingPeerState state)
	{
		if (state.InFlightChunk == null || state.InFlightSequence <= 0)
			return;
		RpcId(
			state.Player.PeerID,
			nameof(NetRecvChunk),
			state.InFlightChunk,
			false,
			-1,
			0,
			1,
			state.InFlightObjects.Length,
			false,
			state.InFlightSequence
		);
	}

	private void UpdateAtomicGroupCounts(
		StreamingPeerState state,
		IEnumerable<NetworkedObject> desired
	)
	{
		state.AtomicGroupExpectedCounts.Clear();
		state.AtomicGroupResidentCounts.Clear();
		foreach (NetworkedObject obj in desired)
		{
			Dynamic? group = NetService.Root.Streaming.GetAtomicStreamingRoot(obj);
			if (group == null)
				continue;

			string groupID = group.NetworkedObjectID;
			state.AtomicGroupExpectedCounts[groupID] =
				state.AtomicGroupExpectedCounts.GetValueOrDefault(groupID) + 1;
			if (state.ResidentIDs.Contains(obj.NetworkedObjectID))
				state.AtomicGroupResidentCounts[groupID] =
					state.AtomicGroupResidentCounts.GetValueOrDefault(groupID) + 1;
		}

		foreach ((string groupID, int completedCount) in state.CompletedAtomicGroupCounts.ToArray())
			if (
				!state.AtomicGroupExpectedCounts.TryGetValue(groupID, out int expectedCount)
				|| expectedCount != completedCount
			)
				state.CompletedAtomicGroupCounts.Remove(groupID);
		foreach ((string groupID, int memberCount) in state.AtomicGroupExpectedCounts.ToArray())
			if (memberCount <= 1)
			{
				state.AtomicGroupExpectedCounts.Remove(groupID);
				state.AtomicGroupResidentCounts.Remove(groupID);
				state.CompletedAtomicGroupCounts.Remove(groupID);
			}
	}

	private void SendCompletedAtomicGroupMarkers(StreamingPeerState state)
	{
		foreach ((string groupID, int expectedCount) in state.AtomicGroupExpectedCounts)
		{
			int residentCount = state.AtomicGroupResidentCounts.GetValueOrDefault(groupID);
			if (!HasCompleteAtomicGroup(expectedCount, residentCount))
				continue;
			if (
				state.CompletedAtomicGroupCounts.TryGetValue(groupID, out int completedCount)
				&& completedCount == expectedCount
			)
				continue;

			state.CompletedAtomicGroupCounts[groupID] = expectedCount;
			RpcId(
				state.Player.PeerID,
				nameof(NetCompleteAtomicStreamIn),
				groupID,
				expectedCount
			);
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable, TransferChannel = 2)]
	private void NetCompleteAtomicStreamIn(string groupNetworkID, int expectedMemberCount)
	{
		if (NetService.IsServer)
			return;
		NetService.Root.Streaming.CompleteReplicatedAtomicStreamIn(
			groupNetworkID,
			expectedMemberCount
		);
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable, TransferChannel = 2)]
	private void NetAckStreamingChunk(long streamingSequence)
	{
		if (!NetService.IsServer || streamingSequence <= 0)
			return;

		int peerID = RemoteSenderId;
		if (
			!_streamingPeers.TryGetValue(peerID, out StreamingPeerState? state)
			|| !MatchesStreamingAcknowledgement(state.InFlightSequence, streamingSequence)
		)
			return;

		HashSet<string> staleIDs = [];
		for (int index = 0; index < state.InFlightObjects.Length; index++)
		{
			NetworkedObject obj = state.InFlightObjects[index];
			string id = obj.NetworkedObjectID;
			state.PendingIDs.Remove(id);
			if (!obj.IsDeleted && state.DesiredIDs.Contains(id))
			{
				state.ResidentIDs.Add(id);
				state.ResidencyGenerations[id] = state.InFlightSequence;
				state.DesiredIDs.Remove(id);
				string groupID = state.InFlightAtomicGroupIDs[index];
				if (state.AtomicGroupResidentCounts.ContainsKey(groupID))
					state.AtomicGroupResidentCounts[groupID]++;
				if (obj is Dynamic dynamic)
					NetService.TransformSync.SendUpdateTransform(dynamic, true, peerID);
				if (state.DirtyIDs.Remove(id))
					SendNetReplicateToPeer(obj, state, false);
			}
			else
			{
				state.ResidentIDs.Remove(id);
				state.ResidencyGenerations.Remove(id);
				state.DirtyIDs.Remove(id);
				staleIDs.Add(id);
			}
		}
		SendCompletedAtomicGroupMarkers(state);

		List<string> staleRoots = [];
		foreach (NetworkedObject obj in state.InFlightObjects)
		{
			string id = obj.NetworkedObjectID;
			if (staleIDs.Contains(id)
				&& (obj.NetworkParent == null || !staleIDs.Contains(obj.NetworkParent.NetworkedObjectID)))
				staleRoots.Add(id);
		}
		SendReplicateRemoveBatch(peerID, staleRoots, true);

		state.InFlightSequence = 0;
		state.InFlightRetryCount = 0;
		_streamingInFlightBytes = Math.Max(
			0,
			_streamingInFlightBytes - (state.InFlightChunk?.Length ?? 0)
		);
		state.InFlightChunk = null;
		state.InFlightObjects = [];
		state.InFlightAtomicGroupIDs = [];
		try
		{
			FlushReadyDirtyReplicates(state);
			PumpStreamingReplication(state);
		}
		catch (Exception ex)
		{
			DisconnectPeerForStreamingFailure(peerID, ex);
		}
	}

	internal static bool MatchesStreamingAcknowledgement(long inFlightSequence, long receivedSequence) =>
		inFlightSequence > 0 && inFlightSequence == receivedSequence;

	internal static bool CanQueueStreamingObject(int pendingObjectCount) =>
		pendingObjectCount >= 0 && pendingObjectCount < MaxPendingStreamingObjects;

	internal static bool CanQueuePlaceReplicateObject(int pendingObjectCount) =>
		pendingObjectCount >= 0 && pendingObjectCount < MaxPendingPlaceReplicationObjects;

	internal static bool HasCompleteAtomicGroup(int expectedMemberCount, int residentMemberCount) =>
		expectedMemberCount > 0 && residentMemberCount >= expectedMemberCount;

	internal static bool HasValidAtomicGroupMetadata(string? groupNetworkID, int memberCount) =>
		string.IsNullOrEmpty(groupNetworkID)
			? memberCount == 0
			: groupNetworkID.Length <= MaxNetworkObjectIDLength
				&& memberCount > 1
				&& memberCount <= MaxPlaceReplicationObjects;

	internal static bool CanStreamReplicateObject(bool shouldReplicate, bool noSync) =>
		shouldReplicate && !noSync;

	internal static bool HasValidReplicateRemoveBatchSize(int count) =>
		count > 0 && count <= MaxReplicateRemovesPerMessage;

	internal static bool CanQueueIncomingMessage(int queuedMessageCount) =>
		queuedMessageCount >= 0 && queuedMessageCount < MaxQueuedIncomingMessages;

	internal static bool CanSendSingleReplicatePayload(int payloadBytes) =>
		payloadBytes > 0 && payloadBytes <= MaxSingleReplicateBytes;

	internal static bool CanFlushDeferredReplicate(bool objectIsResident, bool parentIsResident) =>
		objectIsResident && parentIsResident;

	internal static bool HasValidResidencyGeneration(long generation) => generation >= 0;

	internal long GetLocalResidencyGeneration(string networkID) =>
		_localResidencyGenerations.GetValueOrDefault(networkID);

	internal bool IsLocalResidencyGenerationCurrent(string networkID, long generation) =>
		ReplicationQueueLimits.IsResidencyGenerationCurrent(
			GetLocalResidencyGeneration(networkID),
			generation
		);

	private bool TryRecordLocalResidencyGeneration(string networkID, long generation)
	{
		if (string.IsNullOrEmpty(networkID) || !HasValidResidencyGeneration(generation))
			return false;

		long currentGeneration = GetLocalResidencyGeneration(networkID);
		if (!ReplicationQueueLimits.CanAdvanceResidencyGeneration(currentGeneration, generation))
			return false;

		_localResidencyGenerations[networkID] = generation;
		return true;
	}

	internal bool TryGetPeerResidencyGeneration(
		int peerID,
		string networkID,
		out long generation
	)
	{
		if (_streamingPeers.TryGetValue(peerID, out StreamingPeerState? state))
		{
			if (state.ResidentIDs.Contains(networkID))
			{
				generation = state.ResidencyGenerations.GetValueOrDefault(networkID);
				return true;
			}
			if (
				state.InFlightSequence > 0
				&& state.InFlightObjects.Any(obj => obj.NetworkedObjectID == networkID)
			)
			{
				generation = state.InFlightSequence;
				return true;
			}
		}

		if (
			_placeReplicationSendSessions.TryGetValue(peerID, out PlaceReplicationSendSession? joining)
			&& joining.SentNetworkIDs.Contains(networkID)
		)
		{
			generation = 0;
			return true;
		}

		generation = 0;
		return false;
	}

	internal bool IsPeerResidencyGenerationCurrent(
		int peerID,
		string networkID,
		long generation
	) =>
		HasValidResidencyGeneration(generation)
		&& TryGetPeerResidencyGeneration(peerID, networkID, out long currentGeneration)
		&& currentGeneration == generation;

	internal bool IsNetworkObjectRemoved(string networkID) =>
		_removedNetworkObjects.ContainsKey(networkID);

	internal void MarkNetworkObjectRemoved(string networkID)
	{
		if (string.IsNullOrEmpty(networkID))
			return;

		long generation = ++_nextRemovalGeneration;
		_removedNetworkObjects[networkID] = generation;
		_removedNetworkObjectOrder.Enqueue((networkID, generation));
		while (_removedNetworkObjectOrder.Count > MaxRemovedNetworkObjects)
		{
			(string removedID, long removedGeneration) = _removedNetworkObjectOrder.Dequeue();
			if (
				_removedNetworkObjects.TryGetValue(removedID, out long currentGeneration)
				&& currentGeneration == removedGeneration
			)
				_removedNetworkObjects.Remove(removedID);
		}
	}

	internal void ClearNetworkObjectRemoval(string networkID) =>
		_removedNetworkObjects.Remove(networkID);

	internal static bool CanRetryStreamingChunk(int retryCount) =>
		retryCount >= 0 && retryCount < MaxStreamingChunkRetries;

	internal static bool CanReserveStreamingChunk(int currentBytes, int nextBytes) =>
		currentBytes >= 0
		&& currentBytes <= MaxTotalStreamingInFlightBytes
		&& nextBytes > 0
		&& nextBytes <= MaxIncomingChunkBytes
		&& currentBytes <= MaxTotalStreamingInFlightBytes - nextBytes;

	private void RemoveStreamingPeer(int peerID)
	{
		if (!_streamingPeers.Remove(peerID, out StreamingPeerState? state))
			return;
		_streamingInFlightBytes = Math.Max(
			0,
			_streamingInFlightBytes - (state.InFlightChunk?.Length ?? 0)
		);
	}

	internal static bool HasValidStreamingChunkMetadata(long sequence, int chunkIndex, int chunkCount) =>
		sequence >= 0 && (sequence == 0 || (chunkIndex == 0 && chunkCount == 1));

	internal static bool CanAddToStreamingChunk(int objectCount, int currentBytes, int nextBytes) =>
		objectCount >= 0
		&& objectCount < PlaceReplicationChunkSize
		&& currentBytes >= 0
		&& nextBytes >= 0
		&& nextBytes <= MaxDecodedChunkBytes
		&& (objectCount == 0 || currentBytes <= MaxPlaceReplicationChunkBytes - nextBytes);

	private static void RemoveQueuedStreamingObject(StreamingPeerState state, string networkID)
	{
		Queue<NetworkedObject> retained = new();
		while (state.PendingObjects.Count > 0)
		{
			NetworkedObject obj = state.PendingObjects.Dequeue();
			if (obj.NetworkedObjectID != networkID)
				retained.Enqueue(obj);
		}
		state.PendingObjects = retained;
	}

	private void SendReplicateRemoveBatch(
		int peerID,
		IEnumerable<string> networkIDs,
		bool isStreamingOut
	)
	{
		string[] uniqueIDs = networkIDs.Where(static id => !string.IsNullOrEmpty(id)).Distinct().ToArray();
		foreach (
			string[] batch in ArrayUtils.Chunk(uniqueIDs, MaxReplicateRemovesPerMessage)
		)
			RpcId(peerID, nameof(NetRecvReplicateRemove), batch, isStreamingOut);
	}

	internal static bool ShouldPollStreamingPeers(
		bool isServer,
		bool streamingEnabled,
		int peerCount,
		bool hasReconciliationWork
	) => isServer && peerCount > 0 && (streamingEnabled || hasReconciliationWork);

	internal bool IsReplicatedToPeer(int peerID, NetworkedObject obj)
	{
		if (_streamingPeers.TryGetValue(peerID, out StreamingPeerState? state))
			return state.ResidentIDs.Contains(obj.NetworkedObjectID);
		if (
			_placeReplicationSendSessions.TryGetValue(
				peerID,
				out PlaceReplicationSendSession? joining
			)
		)
			return joining.SentNetworkIDs.Contains(obj.NetworkedObjectID);
		return true;
	}

	private IEnumerable<NetworkedObject> GetDesiredObjects(
		Player player,
		HashSet<string> residentIDs,
		ReplicationSnapshot snapshot
	)
	{
		List<NetworkedObject> parents = [];
		HashSet<string> desiredIDs = [];
		foreach (NetworkedObject obj in snapshot.GetCandidates(player.GetGlobalPosition()))
		{
			if (
				!NetService.Root.Streaming.ShouldReplicateToPlayer(
					player,
					obj,
					residentIDs.Contains(obj.NetworkedObjectID)
				)
			)
				continue;

			// A streamed object can never arrive before an absent parent. Add
			// replicated ancestors before the object to keep chunk order stable.
			parents.Clear();
			for (
				NetworkedObject? parent = obj.NetworkParent;
				parent != null;
				parent = parent.NetworkParent
			)
				if (snapshot.NetworkIDs.Contains(parent.NetworkedObjectID))
					parents.Add(parent);
			for (int index = parents.Count - 1; index >= 0; index--)
				if (desiredIDs.Add(parents[index].NetworkedObjectID))
					yield return parents[index];
			if (desiredIDs.Add(obj.NetworkedObjectID))
				yield return obj;
		}
	}

	private ReplicationSnapshot GetReplicationSnapshot(ref ReplicationSnapshot? snapshot) =>
		snapshot ??= new ReplicationSnapshot(
			NetService.Root.GetReplicateDescendants(),
			NetService.Root.Streaming
		);

	private void CheckPlaceReplicationTimeout()
	{
		if (NetService.IsServer || !NetService.ClientConnected || NetService.IsPlaceReplicationDone)
			return;

		// Start the watchdog before the first chunk: malformed/missing RPCs used
		// to leave this timestamp unset, allowing the loading screen to wait forever.
		if (_placeReplicationStartedAtMsec == 0)
		{
			_placeReplicationStartedAtMsec = Time.GetTicksMsec();
			_lastReplicationProgressAtMsec = _placeReplicationStartedAtMsec;
		}
		ulong now = Time.GetTicksMsec();
		bool stalled = now - _lastReplicationProgressAtMsec >= PlaceReplicationStallTimeoutMs;
		bool exceededMaximum =
			now - _placeReplicationStartedAtMsec >= PlaceReplicationMaximumDurationMs;
		if (!stalled && !exceededMaximum)
			return;

		string reportID = Guid.NewGuid().ToString("N")[..8];
		string unresolved = string.Join(
			" | ",
			_worldReplicateSet
				.Take(8)
				.Select(data =>
					$"{data.ClassName} {data.NodePath} (id={data.NetworkID}, parent={data.ParentNodeID})"
				)
		);
		string pendingParents = string.Join(
			" | ",
			_pendingReplicates
				.Take(8)
				.Select(pair =>
					$"{pair.Key} -> {(pair.Value.Count > 0 ? pair.Value[0].Data.ParentNodePath : "<empty>")}"
				)
		);
		BV.PrintErr(
			$"[JoinFailure:{reportID}] World replication {(stalled ? "stalled" : "exceeded maximum duration")}: "
				+ $"elapsed={(now - _placeReplicationStartedAtMsec) / 1000}s, idle={(now - _lastReplicationProgressAtMsec) / 1000}s, "
				+ $"chunks={_placeChunksReceived}/{_placeChunksExpected}, loaded={InstanceLoadedCount - 1}/{InstanceToBeLoadedCount}, "
				+ $"unresolvedObjects={_worldReplicateSet.Count}, pendingParents={_pendingReplicates.Count}, queuedMessages={_incomingReplicationMessages.Count}. "
				+ $"First unresolved: [{unresolved}]. First pending parents: [{pendingParents}]."
		);
		string failure = _placeChunksReceived < _placeChunksExpected
			? "World data stopped arriving from the server."
			: "World loading timed out while applying server data.";
		NetService.DisconnectSelf(
			$"{failure} Please retry. If this keeps happening, share report ID {reportID} with support.",
			DisconnectionCodeEnum.ConnectionTimeout
		);
	}

	public void BroadcastChunk(NetworkedObject[] netObjs)
	{
		if (NetService.NetworkMode != NetworkModeEnum.Client)
			return;
		if (NetService.NetInstance == null)
			return;
		NetService.TransformSync.BroadcastChunk(netObjs);
		foreach (int peerID in NetService.NetInstance.PeerIds)
		{
			NetworkedObject[] visible = netObjs
				.Where(obj => IsReplicatedToPeer(peerID, obj))
				.ToArray();
			if (visible.Length == 0)
				continue;
			NetReplicateData[] packed = PackNetObjs(visible, false);
			StampResidencyGenerations(packed, peerID);
			List<NetReplicateData[]> chunks = BuildChunks(packed);
			for (int index = 0; index < chunks.Count; index++)
			{
				byte[] rawData = CompressIncrementalChunk(chunks[index]);
				RpcId(
					peerID,
					nameof(NetRecvChunk),
					rawData,
					false,
					-1,
					index,
					chunks.Count,
					packed.Length,
					false,
					0L
				);
			}
		}
	}

	public static void MarkChunkOverride(NetworkedObject[] netObjs)
	{
		foreach (NetworkedObject item in netObjs)
		{
			item.ChunkBroadcastOverride = true;
		}
	}

	private NetReplicateData[] PackNetObjs(
		NetworkedObject[] netObjs,
		bool isSyncOnce,
		IReadOnlyDictionary<string, int>? atomicGroupCounts = null
	)
	{
		List<NetReplicateData> netObjsData = [];

		foreach (NetworkedObject netObj in netObjs)
		{
			if (
				!CanStreamReplicateObject(
					netObj.ShouldReplicate,
					netObj.GetType().IsDefined(typeof(NoSyncAttribute), false)
				)
			)
				continue;

			NetReplicateData data = netObj.GetNetReplicateData();
			data.IsSyncOnce = isSyncOnce;
			Dynamic? atomicGroup = NetService.Root.Streaming.GetAtomicStreamingRoot(netObj);
			if (
				atomicGroup != null
				&& atomicGroupCounts != null
				&& atomicGroupCounts.TryGetValue(
					atomicGroup.NetworkedObjectID,
					out int atomicGroupMemberCount
				)
			)
			{
				data.AtomicGroupNetworkID = atomicGroup.NetworkedObjectID;
				data.AtomicGroupMemberCount = atomicGroupMemberCount;
			}
			netObjsData.Add(data);
			if (_useNetworkLog)
			{
				BV.Print($"[Net] Packing {netObj.Name}");
			}
		}

		return [.. netObjsData];
	}

	private void StampResidencyGenerations(NetReplicateData[] data, int peerID)
	{
		for (int index = 0; index < data.Length; index++)
		{
			if (
				TryGetPeerResidencyGeneration(
					peerID,
					data[index].NetworkID,
					out long residencyGeneration
				)
			)
			{
				NetReplicateData replicateData = data[index];
				replicateData.ResidencyGeneration = residencyGeneration;
				data[index] = replicateData;
			}
		}
	}

	private void ResolvePendingReplications(string pendingParentID, NetworkedObject node)
	{
		if (_pendingReplicates.TryGetValue(pendingParentID, out List<PendingReplicate>? list))
		{
			_pendingReplicates.Remove(pendingParentID);
			RemovePendingReplicateUsage(list);
			ApplyPendingReplicates(node, list);
		}
	}

	private void ApplyPendingReplicates(NetworkedObject parent, List<PendingReplicate> pending)
	{
		foreach (PendingReplicate pendingItem in pending)
		{
			NetReplicateData data = pendingItem.Data;
			try
			{
				parent.RecvReplicate(data);
				if (
					!string.IsNullOrEmpty(data.AtomicGroupNetworkID)
					&& NetService.Root.GetNetObjectFromID(data.NetworkID) is NetworkedObject member
				)
					NetService.Root.Streaming.NotifyReplicatedAtomicMember(
						member,
						data.AtomicGroupNetworkID,
						data.AtomicGroupMemberCount
					);
			}
			catch (Exception ex)
			{
				string reportID = Guid.NewGuid().ToString("N")[..8];
				BV.PrintErr(
					$"[JoinFailure:{reportID}] Failed to apply pending object '{data.NodePath}' below '{parent.NetworkPath}': {ex}"
				);
				NetService.DisconnectSelf(
					$"Could not load a world object. Please retry. If this keeps happening, share report ID {reportID} with support.",
					DisconnectionCodeEnum.ConnectionFailure
				);
				return;
			}
		}
	}

	internal void CountInstanceLoaded(NetworkedObject? obj)
	{
		if (obj != null)
		{
			// If object is not from world replicate, return
			if (!_worldReplicateSet.Remove(new() { NetworkID = obj.NetworkedObjectID }))
				return;
		}
		InstanceLoadedCount += 1;
		_lastReplicationProgressAtMsec = Time.GetTicksMsec();
		if (InstanceToBeLoadedCount != 0 && !NetService.IsPlaceReplicationDone)
		{
			InstanceLoadedProgress?.Invoke(InstanceLoadedCount, InstanceToBeLoadedCount);

			if (_worldReplicateSet.Count == 0)
			{
				TryCompletePlaceReplication();
			}
		}
	}

	private void TryCompletePlaceReplication()
	{
		if (
			!NetService.IsPlaceReplicationDone
			&&
			_placeChunksExpected > 0
			&& _placeChunksReceived == _placeChunksExpected
			&& _placeFinalRoundReceived
			&& _incomingReplicationMessages.Count == 0
			&& !_processingIncomingChunk
			&& _worldReplicateSet.Count == 0
		)
		{
			NetService.NetWorldSyncd();
		}
	}

	public void SendNetReplicate(NetworkedObject netObj, bool isSyncOnce = false)
	{
		// if not client, return
		if (NetService.NetworkMode != NetworkModeEnum.Client)
			return;

		// don't sync if not ready
		if (!netObj.Root.IsLoaded)
			return;

		// If should not replicate, return
		if (!netObj.ShouldReplicate)
			return;

		if (_useNetworkLog)
		{
			BV.Print($"[Net] Send Replicate {netObj.Name}");
		}

		if (NetService.IsServer && NetService.NetInstance != null)
		{
			foreach (int peerID in NetService.NetInstance.PeerIds)
			{
				if (!_streamingPeers.TryGetValue(peerID, out StreamingPeerState? state))
					continue;
				if (state.PendingIDs.Contains(netObj.NetworkedObjectID))
				{
					if (
						state.InFlightObjects.Any(obj =>
							obj.NetworkedObjectID == netObj.NetworkedObjectID
						)
					)
						state.DirtyIDs.Add(netObj.NetworkedObjectID);
					continue;
				}
				bool isResident = state.ResidentIDs.Contains(netObj.NetworkedObjectID);
				if (
					!NetService.Root.Streaming.ShouldReplicateToPlayer(state.Player, netObj, isResident)
				)
					continue;
				// Never send a child before its parent is resident. The next streaming
				// poll will pull the complete dependency chain in as one initialized batch.
				if (
					netObj.NetworkParent is { } parent
					&& parent != NetService.Root
					&& !state.ResidentIDs.Contains(parent.NetworkedObjectID)
				)
				{
					if (isResident)
						state.DirtyIDs.Add(netObj.NetworkedObjectID);
					continue;
				}
				if (!isResident)
				{
					if (!CanQueueStreamingObject(state.PendingIDs.Count))
						continue;
					if (state.PendingIDs.Add(netObj.NetworkedObjectID))
					{
						state.DesiredIDs.Add(netObj.NetworkedObjectID);
						state.PendingObjects.Enqueue(netObj);
					}
					if (NetService.Root.Streaming.GetAtomicStreamingRoot(netObj) != null)
					{
						state.NeedsReconciliation = true;
						continue;
					}
					try
					{
						PumpStreamingReplication(state);
					}
					catch (Exception ex)
					{
						DisconnectPeerForStreamingFailure(peerID, ex);
					}
					continue;
				}
				SendNetReplicateToPeer(netObj, state, isSyncOnce);
			}
		}
		else
		{
			byte[] data = SerializeNetObject(
				netObj,
				isSyncOnce,
				GetLocalResidencyGeneration(netObj.NetworkedObjectID)
			);
			if (!CanSendSingleReplicatePayload(data.Length))
			{
				NetService.DisconnectSelf(
					$"Replicated object '{netObj.NetworkedObjectID}' exceeds the {MaxSingleReplicateBytes}-byte direct update limit.",
					DisconnectionCodeEnum.ConnectionFailure
				);
				return;
			}
			if (netObj is Dynamic dynamic)
				NetService.TransformSync.SendUpdateTransform(dynamic, true);
			Rpc(nameof(NetRecvReplicate), data);
		}
	}

	private void SendNetReplicateToPeer(
		NetworkedObject netObj,
		StreamingPeerState state,
		bool isSyncOnce
	)
	{
		byte[] data = SerializeNetObject(
			netObj,
			isSyncOnce,
			state.ResidencyGenerations.GetValueOrDefault(netObj.NetworkedObjectID)
		);
		if (!CanSendSingleReplicatePayload(data.Length))
		{
			DisconnectPeerForStreamingFailure(
				state.Player.PeerID,
				new NetworkException(
					$"Replicated object '{netObj.NetworkedObjectID}' exceeds the {MaxSingleReplicateBytes}-byte direct update limit."
				)
			);
			return;
		}
		if (netObj is Dynamic dynamic)
			NetService.TransformSync.SendUpdateTransform(dynamic, true, state.Player.PeerID);
		RpcId(state.Player.PeerID, nameof(NetRecvReplicate), data);
		state.ResidentIDs.Add(netObj.NetworkedObjectID);
	}

	private void FlushReadyDirtyReplicates(StreamingPeerState state)
	{
		foreach (string networkID in state.DirtyIDs.ToArray())
		{
			NetworkedObject? obj = NetService.Root.GetNetObjectFromID(networkID);
			if (obj == null || obj.IsDeleted)
			{
				state.DirtyIDs.Remove(networkID);
				continue;
			}
			bool parentIsResident =
				obj.NetworkParent == null
				|| obj.NetworkParent == NetService.Root
				|| state.ResidentIDs.Contains(obj.NetworkParent.NetworkedObjectID);
			if (!CanFlushDeferredReplicate(state.ResidentIDs.Contains(networkID), parentIsResident))
				continue;

			state.DirtyIDs.Remove(networkID);
			SendNetReplicateToPeer(obj, state, false);
		}
	}

	private static byte[] SerializeNetObject(
		NetworkedObject netObj,
		bool isSyncOnce,
		long residencyGeneration = 0
	)
	{
		NetReplicateData data = netObj.GetNetReplicateData();
		data.Name = netObj.Name;
		data.IsSyncOnce = isSyncOnce;
		data.ResidencyGeneration = residencyGeneration;
		return SerializeUtils.Serialize(data);
	}

	private void DisconnectPeerForStreamingFailure(int peerID, Exception exception)
	{
		string reportID = Guid.NewGuid().ToString("N")[..8];
		BV.PrintErr($"[StreamingFailure:{reportID}] Peer {peerID}: {exception}");
		NetService.DisconnectPeer(
			peerID,
			$"World streaming failed. Please retry. If this keeps happening, share report ID {reportID} with support.",
			DisconnectionCodeEnum.ConnectionFailure
		);
	}

	public void SendNetReplicateRemove(NetworkedObject netobj, long peerID = -1) =>
		SendNetReplicateRemove(netobj, [], peerID);

	internal void SendNetReplicateRemove(NetworkedObject netobj, string[] descendantNetworkIDs) =>
		SendNetReplicateRemove(netobj, descendantNetworkIDs, -1);

	private void SendNetReplicateRemove(
		NetworkedObject netobj,
		string[] descendantNetworkIDs,
		long peerID
	)
	{
		HashSet<string> removedIDs = [netobj.NetworkedObjectID];
		removedIDs.UnionWith(descendantNetworkIDs.Where(static id => !string.IsNullOrEmpty(id)));

		foreach (PlaceReplicationSendSession joining in _placeReplicationSendSessions.Values)
		{
			bool wasSent = false;
			foreach (string id in removedIDs)
				wasSent |= joining.SentNetworkIDs.Remove(id);
			if (!wasSent)
				continue;
			SendReplicateRemoveBatch(joining.PeerID, [netobj.NetworkedObjectID], false);
		}

		if (peerID != -1)
		{
			if (_streamingPeers.TryGetValue((int)peerID, out StreamingPeerState? state))
			{
				foreach (string id in removedIDs)
				{
					state.DesiredIDs.Remove(id);
					state.DirtyIDs.Remove(id);
					state.ResidentIDs.Remove(id);
					state.ResidencyGenerations.Remove(id);
					if (
						state.PendingIDs.Contains(id)
						&& !state.InFlightObjects.Any(obj => obj.NetworkedObjectID == id)
					)
					{
						RemoveQueuedStreamingObject(state, id);
						state.PendingIDs.Remove(id);
					}
				}
			}
			SendReplicateRemoveBatch((int)peerID, [netobj.NetworkedObjectID], false);
		}
		else
		{
			if (NetService.IsServer && NetService.NetInstance != null)
			{
				foreach (int targetPeer in NetService.NetInstance.PeerIds)
				{
					if (!_streamingPeers.TryGetValue(targetPeer, out StreamingPeerState? state))
						continue;
					bool shouldSendRemove = false;
					foreach (string id in removedIDs)
					{
						state.DesiredIDs.Remove(id);
						state.DirtyIDs.Remove(id);
						bool isInFlight = state.InFlightObjects.Any(obj =>
							obj.NetworkedObjectID == id
						);
						if (state.PendingIDs.Contains(id))
						{
							if (isInFlight)
							{
								shouldSendRemove = true;
							}
							else
							{
								RemoveQueuedStreamingObject(state, id);
								state.PendingIDs.Remove(id);
							}
						}
						shouldSendRemove |= state.ResidentIDs.Remove(id);
						state.ResidencyGenerations.Remove(id);
					}
					if (shouldSendRemove)
						SendReplicateRemoveBatch(targetPeer, [netobj.NetworkedObjectID], false);
				}
			}
			else
				Rpc(nameof(NetRecvReplicateRemove), new[] { netobj.NetworkedObjectID }, false);
		}
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable, TransferChannel = 2)]
	private void NetRecvReplicate(byte[] data)
	{
		// Ignore if from server itself
		if (NetService.IsServer)
			return;
		if (data is not { Length: > 0 } || !CanSendSingleReplicatePayload(data.Length))
		{
			RejectIncomingChunk(
				$"invalid single-object replication payload size {data?.Length ?? 0}"
			);
			return;
		}

		if (_queuedIncomingBytes > MaxQueuedIncomingBytes - data.Length)
		{
			RejectIncomingChunk("queued replication data exceeded the 16 MiB limit");
			return;
		}
		if (!CanQueueIncomingMessage(_incomingReplicationMessages.Count))
		{
			RejectIncomingChunk(
				$"queued replication data exceeded the {MaxQueuedIncomingMessages}-message limit"
			);
			return;
		}
		_incomingReplicationMessages.Enqueue(
			new(
				IncomingReplicationKind.Replicate,
				data,
				null,
				false,
				-1,
				0,
				1,
				1,
				false,
				0,
				data.Length,
				false
			)
		);
		_queuedIncomingBytes += data.Length;
	}

	private void ProcessIncomingReplicate(byte[] data)
	{
		NetReplicateData replicateData;
		try
		{
			replicateData = SerializeUtils.Deserialize<NetReplicateData>(data);
		}
		catch (Exception ex)
		{
			BV.PrintErr("Rejected malformed single-object replication payload: ", ex);
			return;
		}
		string parentID = replicateData.ParentNodeID;
		string parentNodePath = replicateData.ParentNodePath;

		if (_useNetworkLog)
		{
			BV.Print($"[Net] Recv Replicate {replicateData.NodePath}");
		}
		if (
			!HasValidResidencyGeneration(replicateData.ResidencyGeneration)
			|| (
				!NetService.IsServer
				&& !TryRecordLocalResidencyGeneration(
					replicateData.NetworkID,
					replicateData.ResidencyGeneration
				)
			)
		)
			return;

		NetworkedObject? parent = NetService.Root.GetObjectFromID(parentID);

		// Fallback to path
		parent ??= NetService.Root.GetNetObj(parentNodePath);

		if (parent != null)
		{
			ClearNetworkObjectRemoval(replicateData.NetworkID);
			NetworkedObject? existingChild = NetService.Root.GetNetObjectFromID(
				replicateData.NetworkID
			);

			if (existingChild != null)
			{
				NetworkedObject? currentParent = existingChild.NetworkParent;

				if (currentParent != parent)
				{
					if (parent != existingChild)
					{
						if (_useNetworkLog)
						{
							BV.Print($"[Net] [@] Reparent {replicateData.NodePath}");
						}

						existingChild.NetworkParent = parent;
					}
				}
			}
			else
			{
				if (_useNetworkLog)
				{
					BV.Print($"[Net] [+] Add {replicateData.NodePath}");
				}
				parent.RecvReplicate(replicateData);
			}
		}
		else
		{
			// Parent not ready yet → queue
			if (!TryQueuePendingReplicate(parentID, replicateData))
			{
				string reportID = Guid.NewGuid().ToString("N")[..8];
				BV.PrintErr(
					$"[ReplicationFailure:{reportID}] Pending replication limit reached while waiting for parent '{parentID}' for {replicateData.NodePath}."
				);
				NetService.DisconnectSelf(
					$"Could not apply a world update. Please retry. If this keeps happening, share report ID {reportID} with support.",
					DisconnectionCodeEnum.ConnectionFailure
				);
				return;
			}
			if (_useNetworkLog)
			{
				BV.Print($"[Net] [?] Pending {replicateData.NodePath}");
			}
		}
	}

	internal static bool CanQueuePendingReplicate(
		bool hasParentQueue,
		int pendingParentCount,
		int queuedForParent,
		int pendingReplicateCount,
		int pendingReplicateBytes,
		int nextReplicateBytes
	) =>
		queuedForParent >= 0
		&& queuedForParent < MaxPendingReplicatesPerParent
		&& (hasParentQueue || pendingParentCount < MaxPendingReplicateParents)
		&& pendingReplicateCount >= 0
		&& pendingReplicateCount < MaxPendingReplicateCount
		&& pendingReplicateBytes >= 0
		&& nextReplicateBytes > 0
		&& nextReplicateBytes <= MaxPendingReplicateBytes - pendingReplicateBytes;

	private static int EstimatePendingReplicateBytes(NetReplicateData replicateData)
	{
		long bytes = 128;
		bytes +=
			(long)(
				(replicateData.Name?.Length ?? 0)
					+ (replicateData.ClassName?.Length ?? 0)
					+ (replicateData.NodePath?.Length ?? 0)
					+ (replicateData.ParentNodePath?.Length ?? 0)
					+ (replicateData.ParentNodeID?.Length ?? 0)
					+ (replicateData.NetworkID?.Length ?? 0)
					+ (replicateData.AtomicGroupNetworkID?.Length ?? 0)
			) * sizeof(char);
		bytes += sizeof(int);
		bytes += sizeof(long);

		if (replicateData.Props != null)
		{
			foreach (NetPropReplicateData property in replicateData.Props)
				bytes +=
					64L
					+ (long)(property.Name?.Length ?? 0) * sizeof(char)
					+ (property.ValueRaw?.Length ?? 0);
		}

		return (int)Math.Min(int.MaxValue, bytes);
	}

	private bool TryQueuePendingReplicate(string parentID, NetReplicateData replicateData)
	{
		int estimatedBytes = EstimatePendingReplicateBytes(replicateData);
		bool hasParentQueue = _pendingReplicates.TryGetValue(
			parentID,
			out List<PendingReplicate>? queued
		);
		if (
			!CanQueuePendingReplicate(
				hasParentQueue,
				_pendingReplicates.Count,
				queued?.Count ?? 0,
				_pendingReplicateCount,
				_pendingReplicateBytes,
				estimatedBytes
			)
		)
			return false;

		if (!hasParentQueue)
			_pendingReplicates[parentID] = queued = [];
		queued!.Add(new(replicateData, estimatedBytes));
		_pendingReplicateCount++;
		_pendingReplicateBytes += estimatedBytes;
		return true;
	}

	private void RemovePendingReplicateUsage(List<PendingReplicate> pending)
	{
		_pendingReplicateCount -= pending.Count;
		_pendingReplicateBytes -= pending.Sum(item => item.EstimatedBytes);
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable, TransferChannel = 2)]
	private void NetRecvReplicateRemove(string[] nodePaths, bool isStreamingOut)
	{
		if (NetService.IsServer)
			return;
		if (nodePaths == null || !HasValidReplicateRemoveBatchSize(nodePaths.Length))
		{
			RejectIncomingChunk("received an empty or oversized replicated object removal batch");
			return;
		}
		long queuedBytes = 32;
		foreach (string nodePath in nodePaths)
		{
			if (string.IsNullOrEmpty(nodePath) || nodePath.Length > MaxNetworkObjectIDLength)
			{
				RejectIncomingChunk("received an invalid replicated object removal ID");
				return;
			}
			queuedBytes += nodePath.Length * sizeof(char) + 32;
		}
		if (queuedBytes > MaxQueuedIncomingBytes)
		{
			RejectIncomingChunk("replicated object removal batch exceeded the 16 MiB limit");
			return;
		}
		int accountedBytes = (int)queuedBytes;
		if (_queuedIncomingBytes > MaxQueuedIncomingBytes - accountedBytes)
		{
			RejectIncomingChunk("queued replication data exceeded the 16 MiB limit");
			return;
		}
		if (!CanQueueIncomingMessage(_incomingReplicationMessages.Count))
		{
			RejectIncomingChunk(
				$"queued replication data exceeded the {MaxQueuedIncomingMessages}-message limit"
			);
			return;
		}
		_incomingReplicationMessages.Enqueue(
			new(
				IncomingReplicationKind.Remove,
				null,
				nodePaths,
				false,
				-1,
				0,
				1,
				1,
				false,
				0,
				accountedBytes,
				isStreamingOut
			)
		);
		_queuedIncomingBytes += accountedBytes;
	}

	private void ApplyIncomingReplicateRemove(string networkID, bool isStreamingOut)
	{
		HashSet<string> removedIDs = DiscardPendingReplicateTree(networkID);
		NetworkedObject? targetObj = NetService.Root.GetNetObjectFromID(networkID);
		if (targetObj != null)
			foreach (NetworkedObject descendant in targetObj.GetNetworkDescendants())
				removedIDs.Add(descendant.NetworkedObjectID);
		foreach (string removedID in removedIDs)
		{
			MarkNetworkObjectRemoved(removedID);
			_localResidencyGenerations.Remove(removedID);
			NetService.Root.Streaming.ClearReplicatedAtomicGroupState(removedID);
			NetService.PropSync.DiscardPendingProps(removedID);
			NetService.TransformSync.DiscardPendingTransform(removedID);
		}

		// Add removed reference if replicating
		if (!NetService.IsPlaceReplicationDone)
		{
			_removedRef.Add(networkID);
		}

		// If target still exists, remove
		if (targetObj != null)
		{
			if (isStreamingOut)
				NetService.Root.Streaming.NotifyReplicatedStreamOut(targetObj);
			if (_useNetworkLog)
			{
				BV.Print($"[Net] [-] Remove {targetObj.NetworkPath}");
			}
			targetObj.ForceDelete();
		}
		else
		{
			if (_useNetworkLog)
			{
				BV.Print($"[Net] [-] [?] Net Obj doesn't exist {networkID}");
			}
		}
	}

	private HashSet<string> DiscardPendingReplicateTree(string rootNetworkID)
	{
		Queue<string> removedIDs = new();
		HashSet<string> visitedIDs = [];
		removedIDs.Enqueue(rootNetworkID);
		while (removedIDs.Count > 0)
		{
			string removedID = removedIDs.Dequeue();
			if (!visitedIDs.Add(removedID))
				continue;

			foreach (string parentID in _pendingReplicates.Keys.ToArray())
			{
				if (!_pendingReplicates.TryGetValue(parentID, out List<PendingReplicate>? pending))
					continue;
				for (int index = pending.Count - 1; index >= 0; index--)
				{
					PendingReplicate item = pending[index];
					bool waitingForRemovedParent = parentID == removedID;
					if (!waitingForRemovedParent && item.Data.NetworkID != removedID)
						continue;

					pending.RemoveAt(index);
					_pendingReplicateCount--;
					_pendingReplicateBytes -= item.EstimatedBytes;
					if (waitingForRemovedParent)
						removedIDs.Enqueue(item.Data.NetworkID);
				}
				if (pending.Count == 0)
					_pendingReplicates.Remove(parentID);
			}
		}
		return visitedIDs;
	}

	// Flush pending replicates
	public void FlushPendingReplicates(NetworkedObject netObj)
	{
		string netID = netObj.NetworkedObjectID;
		if (_pendingReplicates.TryGetValue(netID, out List<PendingReplicate>? queued))
		{
			_pendingReplicates.Remove(netID);
			RemovePendingReplicateUsage(queued);
			if (_useNetworkLog)
			{
				BV.Print($"[Net] [{NetService.LocalPeerID}] Resolve Pending {netID}");
			}
			ApplyPendingReplicates(netObj, queued);
		}
	}
}
