// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using BrickVerse.Attributes;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Services;
using BrickVerse.Networking;
using BrickVerse.Networking.Synchronizers;
using BrickVerse.Shared;
using BrickVerse.Utils;
using BrickVerse.Utils.Compression;
using BrickVerse.Utils.DTOs;
using Godot;
using MemoryPack;
using static BrickVerse.Datamodel.Services.NetworkService;

namespace BrickVerse.Client.Networking;

[Internal]
public partial class NetworkTransformSync : Instance
{
	private const double BatchInterval = 0.05;
	private const int MaxSnapshotChunkBytes = 1000;
	private const int MaxCompressedTransformBytes = 256 * 1024;
	private const int MaxDecompressedTransformBytes = 8 * 1024 * 1024;
	private const int MaxDecompressedSnapshotChunkBytes = 512 * 1024;
	internal const int MaxPendingTransformObjects = ReplicationQueueLimits.MaxPendingTransformObjects;
	private const int SnapshotObjectsPerChunk = 300;
	private const int SnapshotChunksInFlight = 4;
	private const int SnapshotChunksPerFrame = 4;
	private const int IncomingSnapshotChunksPerFrame = 1;
	private const double SnapshotAckFallbackSeconds = 1.5;

	internal NetworkService NetService = null!;
	private readonly Dictionary<string, PendingTransform> _pendingTransforms = [];
	private readonly Dictionary<int, TransformSnapshotSendSession> _snapshotSendSessions = [];
	private readonly Queue<(byte[] Bytes, int Index, int Count)> _incomingSnapshotChunks = new();
	private int _snapshotChunksExpected;
	private int _snapshotChunksReceived;
	internal int SnapshotChunksExpected => _snapshotChunksExpected;
	internal int SnapshotChunksReceived => _snapshotChunksReceived;

	private sealed class TransformSnapshotSendSession(int peerID, byte[][] chunks)
	{
		public int PeerID { get; } = peerID;
		public byte[][] Chunks { get; } = chunks;
		public int NextChunkIndex { get; set; }
		public int AcknowledgedChunkCount { get; set; }
		public double ElapsedWithoutAck { get; set; }
		public bool UseLegacyPacing { get; set; }
	}

	// Pending Transform batch update
	private readonly Dictionary<string, PendingBatchTransform> _pendingBatchUpdate = [];
	private double _batchTimer = 0.0;

	private static readonly bool _useNetworkLog = false;

	static NetworkTransformSync()
	{
		if (Globals.IsInGDEditor)
			return;
		_useNetworkLog = OS.HasFeature("netlog");
	}

	public override void Init()
	{
		SetProcess(true);
		base.Init();
	}

	public override void Process(double delta)
	{
		base.Process(delta);
		if (NetService.IsServer)
		{
			foreach (TransformSnapshotSendSession session in _snapshotSendSessions.Values.ToArray())
			{
				if (!session.UseLegacyPacing)
				{
					session.ElapsedWithoutAck += delta;
					session.UseLegacyPacing =
						session.ElapsedWithoutAck >= SnapshotAckFallbackSeconds;
				}

				SendNextSnapshotChunks(session);
				if (session.UseLegacyPacing && session.NextChunkIndex >= session.Chunks.Length)
					_snapshotSendSessions.Remove(session.PeerID);
			}

			_batchTimer += delta;

			if (_batchTimer >= BatchInterval)
			{
				if (_pendingBatchUpdate.Count > 0)
					BroadcastBatchedTransforms();
				_pendingBatchUpdate.Clear();
				_batchTimer = 0.0;
			}
		}
		else
		{
			ProcessIncomingSnapshotChunks();
		}
	}

	public void SyncAllTransformToPeer(int peerID)
	{
		NetworkedObject[] allNetObjs = NetService
			.Root.GetReplicateDescendants()
			.Where(obj => NetService.ReplicateSync.IsReplicatedToPeer(peerID, obj))
			.ToArray();
		NetBatchTransformData[] transforms = PackTransforms(allNetObjs, peerID);
		List<byte[]> chunks = [];
		foreach (
			NetBatchTransformData[] chunk in ArrayUtils.Chunk(transforms, SnapshotObjectsPerChunk)
		)
			AppendCompressedChunks(chunk, chunks);

		if (chunks.Count == 0)
			chunks.Add(
				ZstdCompressionUtils.Compress(
					SerializeUtils.Serialize(Array.Empty<NetBatchTransformData>())
				)
			);

		long compressedBytes = chunks.Sum(chunk => (long)chunk.Length);
		TransformSnapshotSendSession session = new(peerID, [.. chunks]);
		_snapshotSendSessions[peerID] = session;
		BV.Print(
			$"[JoinTransform] Snapshot queued for peer {peerID}: transforms={transforms.Length}, chunks={chunks.Count}, compressedBytes={compressedBytes}, window={SnapshotChunksInFlight}."
		);
		SendNextSnapshotChunks(session);
	}

	private static void AppendCompressedChunks(
		NetBatchTransformData[] transforms,
		List<byte[]> output
	)
	{
		byte[] compressed = ZstdCompressionUtils.Compress(SerializeUtils.Serialize(transforms));
		if (compressed.Length <= MaxSnapshotChunkBytes || transforms.Length <= 1)
		{
			output.Add(compressed);
			return;
		}

		int middle = transforms.Length / 2;
		AppendCompressedChunks(transforms[..middle], output);
		AppendCompressedChunks(transforms[middle..], output);
	}

	private void SendNextSnapshotChunks(TransformSnapshotSendSession session)
	{
		if (session.UseLegacyPacing)
		{
			int sent = 0;
			while (
				session.NextChunkIndex < session.Chunks.Length && sent++ < SnapshotChunksPerFrame
			)
			{
				int index = session.NextChunkIndex++;
				RpcId(
					session.PeerID,
					nameof(NetRecvTransformSnapshotChunk),
					session.Chunks[index],
					index,
					session.Chunks.Length
				);
			}
			return;
		}

		while (
			session.NextChunkIndex < session.Chunks.Length
			&& session.NextChunkIndex - session.AcknowledgedChunkCount < SnapshotChunksInFlight
		)
		{
			int index = session.NextChunkIndex++;
			RpcId(
				session.PeerID,
				nameof(NetRecvTransformSnapshotChunk),
				session.Chunks[index],
				index,
				session.Chunks.Length
			);
		}
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void NetAckTransformSnapshotChunk(int chunkIndex)
	{
		if (!NetService.IsServer)
			return;

		int peerID = RemoteSenderId;
		if (!_snapshotSendSessions.TryGetValue(peerID, out TransformSnapshotSendSession? session))
			return;
		if (session.UseLegacyPacing)
			return;

		if (chunkIndex < session.AcknowledgedChunkCount)
			return;

		if (chunkIndex != session.AcknowledgedChunkCount)
		{
			BV.PrintErr(
				$"[JoinTransform] Out-of-order chunk acknowledgement from peer {peerID}: received={chunkIndex}, expected={session.AcknowledgedChunkCount}."
			);
			return;
		}

		session.AcknowledgedChunkCount++;
		if (session.AcknowledgedChunkCount == session.Chunks.Length)
		{
			_snapshotSendSessions.Remove(peerID);
			BV.Print(
				$"[JoinTransform] Peer {peerID} acknowledged all {session.Chunks.Length} transform chunks."
			);
			return;
		}

		SendNextSnapshotChunks(session);
	}

	internal void CancelTransformSnapshotSend(int peerID)
	{
		_snapshotSendSessions.Remove(peerID);
	}

	public void BroadcastChunk(NetworkedObject[] netObjs)
	{
		if (NetService.NetInstance == null)
			return;
		foreach (int peerID in NetService.NetInstance.PeerIds)
		{
			NetworkedObject[] visible = netObjs
				.Where(obj => NetService.ReplicateSync.IsReplicatedToPeer(peerID, obj))
				.ToArray();
			if (visible.Length == 0)
				continue;
			byte[] rawData = ZstdCompressionUtils.Compress(
				SerializeUtils.Serialize(PackTransforms(visible, peerID))
			);
			RpcId(peerID, nameof(NetRecvChunk), rawData, false);
		}
	}

	private NetBatchTransformData[] PackTransforms(NetworkedObject[] netObjs, int peerID)
	{
		List<NetBatchTransformData> data = [];
		foreach (NetworkedObject item in netObjs)
		{
			if (
				item is Dynamic dyn
				&& NetService.ReplicateSync.TryGetPeerResidencyGeneration(
					peerID,
					dyn.NetworkedObjectID,
					out long residencyGeneration
				)
			)
			{
				data.Add(
					new()
					{
						NetID = dyn.NetworkedObjectID,
						Value = TransformPayloadDto.ToArray(dyn.GetLocalTransform()),
						ResidencyGeneration = residencyGeneration,
					}
				);
			}
		}
		return [.. data];
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetRecvChunk(byte[] rawBytes, bool isFirstInit)
	{
		if (rawBytes is not { Length: > 0 } || rawBytes.Length > MaxCompressedTransformBytes)
			throw new NetworkException("Invalid compressed transform batch size.");
		NetBatchTransformData[] netObjsData = SerializeUtils.Deserialize<NetBatchTransformData[]>(
			ZstdCompressionUtils.Decompress(rawBytes, MaxDecompressedTransformBytes)
		)!;

		foreach (NetBatchTransformData item in netObjsData)
		{
			// There might be newer pending transforms
			if (_pendingTransforms.ContainsKey(item.NetID))
			{
				continue;
			}
			RecvUpdateTransformHandler(
				item.NetID,
				item.ResidencyGeneration,
				TransformPayloadDto.FromArray(item.Value),
				1,
				true,
				false
			);
		}

		if (isFirstInit)
		{
			NetService.NetTransformSyncd();
		}
	}

	[NetRpc(AuthorityMode.Server, TransferMode = TransferMode.Reliable)]
	private void NetRecvTransformSnapshotChunk(byte[] rawBytes, int chunkIndex, int chunkCount)
	{
		if (rawBytes is not { Length: > 0 } || rawBytes.Length > MaxCompressedTransformBytes)
			throw new NetworkException("Invalid compressed transform snapshot size.");
		if (chunkCount <= 0 || chunkIndex < 0 || chunkIndex >= chunkCount)
			throw new NetworkException(
				$"Invalid transform snapshot chunk {chunkIndex}/{chunkCount}."
			);

		if (_snapshotChunksExpected == 0)
			_snapshotChunksExpected = chunkCount;

		if (chunkCount != _snapshotChunksExpected)
			throw new NetworkException(
				$"Out-of-order transform snapshot chunk {chunkIndex}/{chunkCount}; expected {_snapshotChunksReceived}/{_snapshotChunksExpected}."
			);

		int nextQueuedChunk = _snapshotChunksReceived + _incomingSnapshotChunks.Count;
		if (chunkIndex < nextQueuedChunk)
		{
			if (chunkIndex < _snapshotChunksReceived)
				RpcId(1, nameof(NetAckTransformSnapshotChunk), chunkIndex);
			return;
		}

		if (chunkIndex != nextQueuedChunk)
			throw new NetworkException(
				$"Out-of-order transform snapshot chunk {chunkIndex}/{chunkCount}; expected {nextQueuedChunk}/{_snapshotChunksExpected}."
			);

		// Queue reliable snapshot data so a large world cannot monopolize the
		// Godot main thread while every transform is applied in one RPC drain.
		_incomingSnapshotChunks.Enqueue((rawBytes, chunkIndex, chunkCount));
	}

	private void ProcessIncomingSnapshotChunks()
	{
		for (
			int processed = 0;
			processed < IncomingSnapshotChunksPerFrame && _incomingSnapshotChunks.Count > 0;
			processed++
		)
		{
			(byte[] rawBytes, int chunkIndex, int chunkCount) = _incomingSnapshotChunks.Dequeue();

			NetBatchTransformData[] transforms;
			try
			{
				transforms =
					SerializeUtils.Deserialize<NetBatchTransformData[]>(
						ZstdCompressionUtils.Decompress(rawBytes, MaxDecompressedSnapshotChunkBytes)
					) ?? throw new NetworkException("Decoded transform chunk was empty.");
			}
			catch (Exception ex)
			{
				BV.PrintErr(
					$"[JoinTransform] Could not decode chunk {chunkIndex + 1}/{chunkCount}; "
						+ $"continuing join and skipping its transforms. {ex.GetType().Name}: {ex.Message}"
				);
				CompleteTransformSnapshotChunk(chunkIndex);
				continue;
			}

			int skippedTransforms = 0;
			string? firstSkippedNetId = null;
			string? firstSkippedReason = null;
			foreach (NetBatchTransformData item in transforms)
			{
				try
				{
					if (string.IsNullOrWhiteSpace(item.NetID))
						throw new NetworkException("Transform entry has no network ID.");
					if (_pendingTransforms.ContainsKey(item.NetID))
						continue;
					if (item.Value is not { Length: 16 })
						throw new NetworkException("Transform payload must contain 16 bytes.");

					RecvUpdateTransformHandler(
						item.NetID,
						item.ResidencyGeneration,
						TransformPayloadDto.FromArray(item.Value),
						1,
						true,
						false
					);
				}
				catch (Exception ex)
				{
					skippedTransforms++;
					firstSkippedNetId ??= item.NetID;
					firstSkippedReason ??= $"{ex.GetType().Name}: {ex.Message}";
				}
			}

			if (skippedTransforms > 0)
			{
				BV.PrintErr(
					$"[JoinTransform] Skipped {skippedTransforms} invalid transform(s) in chunk "
						+ $"{chunkIndex + 1}/{chunkCount}; first object={firstSkippedNetId ?? "<unknown>"}. "
						+ firstSkippedReason
				);
			}

			CompleteTransformSnapshotChunk(chunkIndex);
		}
	}

	private void CompleteTransformSnapshotChunk(int chunkIndex)
	{
		_snapshotChunksReceived++;
		RpcId(1, nameof(NetAckTransformSnapshotChunk), chunkIndex);
		if (_snapshotChunksReceived == _snapshotChunksExpected)
			NetService.NetTransformSyncd();
	}

	public void SendUpdateTransform(
		Dynamic dyn,
		bool isReliable = false,
		int sendTo = 0,
		bool lerpTransform = false
	)
	{
		// If not ready, return
		if (!dyn.IsNetworkReady || !dyn.ShouldReplicate)
			return;
		if (!dyn.Root.IsLoaded)
			return;

		// If is in creator, return
		if (NetService.NetworkMode == NetworkModeEnum.Creator)
			return;

		// Check if self has the network authority
		if (!CheckDynAuthor(dyn, NetService.LocalPeerID))
			return;

		TransformPayloadDto payload = TransformPayloadDto.FromGDTransform(dyn.GetLocalTransform());
		string objID = dyn.NetworkedObjectID;
		long residencyGeneration;
		if (NetService.IsServer && sendTo != 0)
		{
			if (
				!NetService.ReplicateSync.TryGetPeerResidencyGeneration(
					sendTo,
					objID,
					out residencyGeneration
				)
			)
				return;
		}
		else if (NetService.IsServer)
		{
			residencyGeneration = 0;
		}
		else
		{
			residencyGeneration = NetService.ReplicateSync.GetLocalResidencyGeneration(objID);
		}

		if (sendTo != 0)
		{
			if (isReliable)
			{
				RpcId(
					sendTo,
					nameof(NetRecvUpdateTransformReliable),
					objID,
					residencyGeneration,
					payload,
					lerpTransform
				);
			}
			else
			{
				RpcId(
					sendTo,
					nameof(NetRecvUpdateTransform),
					objID,
					residencyGeneration,
					payload,
					lerpTransform
				);
			}
		}
		else
		{
			if (NetService.IsServer && NetService.NetInstance != null)
			{
				foreach (int peerID in NetService.NetInstance.PeerIds)
				{
					if (
						!NetService.ReplicateSync.TryGetPeerResidencyGeneration(
							peerID,
							objID,
							out long peerResidencyGeneration
						)
					)
						continue;
					RpcId(
						peerID,
						isReliable
							? nameof(NetRecvUpdateTransformReliable)
							: nameof(NetRecvUpdateTransform),
						objID,
						peerResidencyGeneration,
						payload,
						lerpTransform
					);
				}
			}
			else if (isReliable)
			{
				if (_useNetworkLog)
				{
					BV.Print($"[Net] [Transform] {dyn.NetworkPath} Reliable update");
				}

				Rpc(
					nameof(NetRecvUpdateTransformReliable),
					objID,
					residencyGeneration,
					payload,
					lerpTransform
				);
			}
			else
			{
				Rpc(
					nameof(NetRecvUpdateTransform),
					objID,
					residencyGeneration,
					payload,
					lerpTransform
				);
			}
		}
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.UnreliableOrdered)]
	private void NetRecvUpdateTransform(
		string objID,
		long residencyGeneration,
		TransformPayloadDto transform,
		bool lerpTransform
	)
	{
		RecvUpdateTransformHandler(
			objID,
			residencyGeneration,
			transform,
			RemoteSenderId,
			false,
			lerpTransform
		);
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable)]
	private void NetRecvUpdateTransformReliable(
		string objID,
		long residencyGeneration,
		TransformPayloadDto transform,
		bool lerpTransform
	)
	{
		RecvUpdateTransformHandler(
			objID,
			residencyGeneration,
			transform,
			RemoteSenderId,
			true,
			lerpTransform
		);
	}

	private void RecvUpdateTransformHandler(
		string objID,
		long residencyGeneration,
		TransformPayloadDto transform,
		int fromPeer,
		bool isReliable,
		bool lerpTransform
	)
	{
		if (NetService.ReplicateSync.IsNetworkObjectRemoved(objID))
			return;
		if (
			NetService.IsServer
			&& !NetService.ReplicateSync.IsPeerResidencyGenerationCurrent(
				fromPeer,
				objID,
				residencyGeneration
			)
		)
			return;
		if (NetService.Root.GetNetObjectFromID(objID) is Dynamic dyn)
		{
			if (
				!NetService.IsServer
				&& !NetService.ReplicateSync.IsLocalResidencyGenerationCurrent(
					objID,
					residencyGeneration
				)
			)
				return;
			dyn.UpdateTransformFromNet(
				dyn.TransformNetworkPass(fromPeer, transform),
				isReliable,
				lerpTransform
			);
		}
		else
		{
			if (
				!_pendingTransforms.ContainsKey(objID)
				&& !ReplicationQueueLimits.CanQueuePendingTransform(_pendingTransforms.Count)
			)
				return;
			if (_useNetworkLog)
			{
				BV.Print($"[Net] [Transform] [?] {objID} Pending");
			}
			_pendingTransforms[objID] = new()
			{
				Transform = transform,
				FromPeer = fromPeer,
				ResidencyGeneration = residencyGeneration,
			};
		}
	}

	private static bool CheckDynAuthor(Dynamic dyn, int fromPeer)
	{
		return CheckAuthority(fromPeer, dyn.NetworkAuthority)
			|| CheckAuthority(fromPeer, dyn.NetTransformAuthority);
	}

	internal void ApplyPendingTransforms(Dynamic dyn)
	{
		string objID = dyn.NetworkedObjectID;

		if (_pendingTransforms.TryGetValue(objID, out var pending))
		{
			if (
				NetService.ReplicateSync.IsLocalResidencyGenerationCurrent(
					objID,
					pending.ResidencyGeneration
				)
			)
				dyn.UpdateTransformFromNet(pending.Transform, true, false);
			_pendingTransforms.Remove(objID);
		}
	}

	internal void DiscardPendingTransform(string netID)
	{
		_pendingTransforms.Remove(netID);
	}

	internal void ClearPendingTransforms() => _pendingTransforms.Clear();

	public void SendTransformToServer(Dynamic dyn, bool lerpTransform = false)
	{
		// Return if not ready
		if (!dyn.IsNetworkReady || !dyn.Root.IsLoaded)
			return;

		// Ignore in creator
		if (NetService.NetworkMode == NetworkModeEnum.Creator)
			return;

		// Check authority
		if (!CheckDynAuthor(dyn, NetService.LocalPeerID))
			return;

		TransformPayloadDto payload = TransformPayloadDto.FromGDTransform(dyn.GetLocalTransform());
		string objID = dyn.NetworkedObjectID;

		RpcId(
			1,
			nameof(NetRecvTransformOnServer),
			objID,
			NetService.ReplicateSync.GetLocalResidencyGeneration(objID),
			payload,
			lerpTransform
		);
	}

	public void BroadcastTransformFromServer(
		Dynamic dyn,
		bool lerpTransform,
		int excludePeer = -1,
		bool reliable = true
	)
	{
		if (!NetService.IsServer)
			return;
		if (!dyn.IsNetworkReady)
			return;
		string objID = dyn.NetworkedObjectID;

		SetPendingBatch(
			objID,
			new(
				dyn,
				TransformPayloadDto.FromGDTransform(dyn.GetLocalTransform()),
				lerpTransform,
				excludePeer
			)
			{
				Reliable = reliable,
				Forced = true,
			},
			forced: true
		);
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.UnreliableOrdered, CallLocal = false)]
	private void NetRecvTransformOnServer(
		string objID,
		long residencyGeneration,
		TransformPayloadDto transform,
		bool lerpTransform
	)
	{
		int fromPeer = RemoteSenderId;
		if (
			!NetService.ReplicateSync.IsPeerResidencyGenerationCurrent(
				fromPeer,
				objID,
				residencyGeneration
			)
		)
			return;

		if (NetService.Root.GetNetObjectFromID(objID) is Dynamic dyn)
		{
			if (!CheckDynAuthor(dyn, fromPeer))
			{
				BV.PrintErr($"[Net] Unauthorized transform from peer {fromPeer} for {objID}");
				return;
			}

			// server-side validation
			if (!dyn.TransformNetworkCheck(transform))
			{
				BV.PrintErr($"[Net] Invalid transform from peer {fromPeer}");

				// Send correction back
				SendUpdateTransform(dyn, true, fromPeer);
				return;
			}
			TransformPayloadDto processed = dyn.TransformNetworkPass(fromPeer, transform);

			// If is equal approx to last, return
			if (
				processed.IsEqualApprox(
					TransformPayloadDto.FromGDTransform(dyn.GetLocalTransform())
				)
			)
				return;

			// Update on server
			dyn.UpdateTransformFromNet(processed, false, lerpTransform);

			// Add to batch pending
			SetPendingBatch(
				objID,
				new(dyn, processed, lerpTransform, fromPeer) { Reliable = false }
			);
		}
	}

	private void BroadcastGroupedBatch(
		List<BatchTransformData> batch,
		string rpcName,
		TransferMode transferMode,
		int excludePeer = -1
	)
	{
		if (NetService.NetInstance == null || batch.Count == 0)
			return;

		byte[] compressed = ZstdCompressionUtils.Compress(
			SerializeUtils.Serialize<BatchTransformData[]>([.. batch])
		);
		byte[] packet = BuildRpcPacket(rpcName, compressed);

		if (excludePeer == -1)
		{
			NetService.NetInstance.BroadcastMessage(packet, transferMode);
		}
		else
		{
			NetService.NetInstance.BroadcastMessage(packet, transferMode, except: [excludePeer]);
		}
	}

	private void BroadcastBatchedTransforms()
	{
		if (NetService.NetInstance == null || _pendingBatchUpdate.Count == 0)
			return;

		foreach (int peerID in NetService.NetInstance.PeerIds)
		{
			List<BatchTransformData> reliable = [];
			List<BatchTransformData> unreliable = [];
			foreach (var (objID, pending) in _pendingBatchUpdate)
			{
				if (
					pending.ExcludePeer == peerID
					|| !NetService.ReplicateSync.IsReplicatedToPeer(peerID, pending.Dyn)
				)
					continue;
				if (
					!NetService.ReplicateSync.TryGetPeerResidencyGeneration(
						peerID,
						objID,
						out long residencyGeneration
					)
				)
					continue;
				BatchTransformData data = new(
					objID,
					residencyGeneration,
					pending.Transform,
					pending.LerpTransform
				);
				(pending.Reliable ? reliable : unreliable).Add(data);
			}

			SendBatchToPeer(peerID, reliable, nameof(NetRecvBatchedTransformsReliable));
			SendBatchToPeer(peerID, unreliable, nameof(NetRecvBatchedTransformsUnreliable));
		}
	}

	private void SendBatchToPeer(int peerID, List<BatchTransformData> batch, string rpcName)
	{
		if (batch.Count == 0)
			return;
		byte[] compressed = ZstdCompressionUtils.Compress(
			SerializeUtils.Serialize<BatchTransformData[]>([.. batch])
		);
		RpcId(peerID, rpcName, compressed);
	}

	private void SetPendingBatch(string objID, PendingBatchTransform entry, bool forced = false)
	{
		if (_pendingBatchUpdate.TryGetValue(objID, out var existing) && existing.Forced && !forced)
			return;

		// Skip if transform is not changed enough to matter
		// existing.Transform can be null here. Don't ask me why.
		if (
			!forced
			&& existing.Transform != null
			&& existing.Transform.IsEqualApprox(entry.Transform)
		)
			return;

		_pendingBatchUpdate[objID] = entry;
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable)]
	private void NetRecvBatchedTransformsReliable(byte[] transformsRaw)
	{
		RecvBatchedTransforms(transformsRaw, true);
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.UnreliableOrdered)]
	private void NetRecvBatchedTransformsUnreliable(byte[] transformsRaw)
	{
		RecvBatchedTransforms(transformsRaw, false);
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.UnreliableOrdered)]
	private void RecvBatchedTransforms(byte[] transformsRaw, bool isReliable)
	{
		if (
			transformsRaw is not { Length: > 0 }
			|| transformsRaw.Length > MaxCompressedTransformBytes
		)
			return;
		BatchTransformData[]? transforms = SerializeUtils.Deserialize<BatchTransformData[]>(
			ZstdCompressionUtils.Decompress(transformsRaw, MaxDecompressedTransformBytes)
		);
		if (transforms == null)
			return;
		foreach (var data in transforms)
		{
			RecvUpdateTransformHandler(
				data.ObjID,
				data.ResidencyGeneration,
				TransformPayloadDto.FromArray(data.Transform),
				RemoteSenderId,
				isReliable,
				data.Lerp
			);
		}
	}

	private static List<BatchTransformData> GetOrCreateBatch(
		Dictionary<int, List<BatchTransformData>> dict,
		int excludePeer
	)
	{
		if (!dict.TryGetValue(excludePeer, out var list))
		{
			list = [];
			dict[excludePeer] = list;
		}

		return list;
	}

	private struct PendingBatchTransform(
		Dynamic dyn,
		TransformPayloadDto transform,
		bool lerpTransform,
		int excludePeer
	)
	{
		public Dynamic Dyn = dyn;
		public TransformPayloadDto Transform = transform;
		public bool LerpTransform = lerpTransform;
		public int ExcludePeer = excludePeer;
		public bool Reliable = false;
		public bool Forced = false;
	}

	private struct PendingTransform()
	{
		public TransformPayloadDto Transform = null!;
		public int FromPeer;
		public long ResidencyGeneration;
		public int ToPeer = -1;
	}

	[MemoryPackable]
	public partial class BatchTransformData
	{
		public string ObjID = null!;
		public byte[] Transform = null!;
		public bool Lerp = false;
		public long ResidencyGeneration = 0;

		[MemoryPackConstructor]
		public BatchTransformData() { }

		public BatchTransformData(
			string objID,
			long residencyGeneration,
			TransformPayloadDto transform,
			bool lerp
		)
		{
			ObjID = objID;
			ResidencyGeneration = residencyGeneration;
			Transform = TransformPayloadDto.ToArray(transform);
			Lerp = lerp;
		}
	}
}
