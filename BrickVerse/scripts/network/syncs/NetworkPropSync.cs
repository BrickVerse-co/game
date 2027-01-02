// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using BrickVerse.Attributes;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Data;
using BrickVerse.Datamodel.Services;
using BrickVerse.Shared;
using BrickVerse.Utils;
using BrickVerse.Utils.DTOs;
using Godot;
using MemoryPack;
using static BrickVerse.Datamodel.Services.NetworkService;

namespace BrickVerse.Networking.Synchronizers;

[Internal]
public sealed partial class NetworkPropSync : Instance
{
	private const double BatchInterval = 0.05;
	private const int MaxSerializedPropBytes = 256 * 1024;
	private const int MaxPropBatchBytes = 2 * 1024 * 1024;
	private const int MaxPendingPropObjects = 4096;
	private const int MaxPendingPropsPerObject = 1024;
	internal const int MaxPendingPropCount = ReplicationQueueLimits.MaxPendingPropCount;
	internal const int MaxPendingPropBytes = ReplicationQueueLimits.MaxPendingPropBytes;

	internal NetworkService NetService = null!;

	// Queue of pending prop updates (waiting for their NetworkedObject to spawn)
	private readonly Dictionary<string, Dictionary<string, NetPropReplicateData>> _pendingProps = [];
	private int _pendingPropCount;
	private int _pendingPropBytes;

	// Queue of pending references (waiting for recipient to spawn)
	public readonly Dictionary<NetPropNetworkedObjectRef, NetworkedObject> PendingRefs = [];

	// Batch broadcasts list
	private readonly List<BatchBroadcastData> _batchBroadcasts = [];
	private double _batchTimer = 0.0;

	private static readonly bool _useNetworkLog = false;

	static NetworkPropSync()
	{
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
			_batchTimer += delta;

			if (_batchTimer >= BatchInterval)
			{
				if (_batchBroadcasts.Count > 0)
					BroadcastBatchedProps();
				_batchBroadcasts.Clear();
				_batchTimer = 0.0;
			}
		}
	}

	public static byte[] SerializePropValue(object? propValue)
	{
		if (propValue == null)
		{
			return [];
		}

		if (propValue is Vector2 v2)
			propValue = new Vector2Dto(v2);
		else if (propValue is Vector3 v3)
			propValue = new Vector3Dto(v3);
		else if (propValue is Quaternion q)
			propValue = new UnitQuaternionUInt64Dto(q);
		else if (propValue is Color c)
			propValue = new ColorDto(c);
		else if (propValue is Transform3D t)
			propValue = new Transform3DDto(t);
		else if (propValue is ColorSeries cs)
			propValue = new ColorSeriesDto(cs);
		else if (propValue is NumberSeries ns)
			propValue = new NumberSeriesDto(ns);
		else if (propValue is NumberRange nr)
			propValue = new NumberRangeDto(nr);
		else if (propValue is UIScale us)
			propValue = new UIScaleDto(us);

		Type propType = propValue.GetType();

		if (propType.IsEnum)
		{
			// Enums serialized as int
			int intValue = Convert.ToInt32(propValue);
			return SerializeUtils.Serialize(intValue);
		}

		return SerializeUtils.Serialize(propType, propValue);
	}

	public static object? DeserializePropValue(byte[] data, Type targetType)
	{
		if (data.Length == 0)
		{
			return null;
		}
		if (targetType.IsAssignableTo(typeof(NetworkedObject)))
		{
			if (data.Length == 0)
			{
				return null;
			}

			NetPropNetworkedObjectRef nref = SerializeUtils.Deserialize<NetPropNetworkedObjectRef>(
				data
			)!;

			return nref;
		}

		object? intermediateValue = null;

		if (targetType == typeof(Vector2))
		{
			Vector2Dto? dto = SerializeUtils.Deserialize<Vector2Dto?>(data);
			if (dto != null)
				intermediateValue = dto.ToVector2();
		}
		else if (targetType == typeof(Vector3))
		{
			Vector3Dto? dto = SerializeUtils.Deserialize<Vector3Dto?>(data);
			if (dto != null)
				intermediateValue = dto.ToVector3();
		}
		else if (targetType == typeof(Quaternion))
		{
			UnitQuaternionUInt64Dto? dto = SerializeUtils.Deserialize<UnitQuaternionUInt64Dto?>(
				data
			);
			if (dto != null)
				intermediateValue = dto.ToQuaternion();
		}
		else if (targetType == typeof(Color))
		{
			ColorDto? dto = SerializeUtils.Deserialize<ColorDto?>(data);
			if (dto != null)
				intermediateValue = dto.ToColor();
		}
		else if (targetType == typeof(Transform3D))
		{
			Transform3DDto? dto = SerializeUtils.Deserialize<Transform3DDto?>(data);
			if (dto != null)
				intermediateValue = dto.ToTransform3D();
		}
		else if (targetType == typeof(ColorSeries))
		{
			ColorSeriesDto? dto = SerializeUtils.Deserialize<ColorSeriesDto?>(data);
			if (dto != null)
				intermediateValue = dto.ToColorRange();
		}
		else if (targetType == typeof(NumberSeries))
		{
			NumberSeriesDto? dto = SerializeUtils.Deserialize<NumberSeriesDto?>(data);
			if (dto != null)
				intermediateValue = dto.ToNumberSeries();
		}
		else if (targetType == typeof(NumberRange))
		{
			NumberRangeDto? dto = SerializeUtils.Deserialize<NumberRangeDto?>(data);
			if (dto != null)
				intermediateValue = dto.ToNumberRange();
		}
		else if (targetType == typeof(UIScale))
		{
			UIScaleDto? dto = SerializeUtils.Deserialize<UIScaleDto?>(data);
			if (dto != null)
				intermediateValue = dto.ToUIScale();
		}
		else
		{
			// Standard source-generated type info
			if (targetType.IsEnum)
			{
				int enumValue = SerializeUtils.Deserialize<int>(data);
				if (Enum.IsDefined(targetType, enumValue))
				{
					intermediateValue = Enum.ToObject(targetType, enumValue);
				}
				else
				{
					BV.PrintErr("Enum not defined: ", targetType.Name, ": ", enumValue);
					return null;
				}
			}
			else
			{
				try
				{
					intermediateValue = SerializeUtils.Deserialize(targetType, data);
				}
				catch (Exception ex)
				{
					BV.PrintErr(ex);
					return null;
				}
			}
		}

		return intermediateValue;
	}

	public static async Task<byte[]> SerializePropValueAsync(object? propValue)
	{
		if (propValue == null)
		{
			return [];
		}
		if (propValue is Vector2 v2)
			propValue = new Vector2Dto(v2);
		else if (propValue is Vector3 v3)
			propValue = new Vector3Dto(v3);
		else if (propValue is Quaternion q)
			propValue = new UnitQuaternionUInt64Dto(q);
		else if (propValue is Color c)
			propValue = new ColorDto(c);
		else if (propValue is Transform3D t)
			propValue = new Transform3DDto(t);
		else if (propValue is ColorSeries cs)
			propValue = new ColorSeriesDto(cs);
		else if (propValue is NumberSeries ns)
			propValue = new NumberSeriesDto(ns);
		else if (propValue is NumberRange nr)
			propValue = new NumberRangeDto(nr);
		else if (propValue is UIScale us)
			propValue = new UIScaleDto(us);
		Type propType = propValue.GetType();

		using var ms = new MemoryStream();
		if (propType.IsEnum)
		{
			// Enums serialized as int
			int intValue = Convert.ToInt32(propValue);
			await SerializeUtils.SerializeAsync(ms, intValue);
		}
		else
		{
			await SerializeUtils.SerializeAsync(propType, ms, propValue);
		}
		return ms.ToArray();
	}

	public static async Task<object?> DeserializePropValueAsync(byte[] data, Type targetType)
	{
		if (data.Length == 0)
		{
			return null;
		}
		using MemoryStream mem = new(data);
		if (targetType.IsAssignableTo(typeof(NetworkedObject)))
		{
			if (data.Length == 0)
			{
				return null;
			}
			NetPropNetworkedObjectRef? nref =
				await SerializeUtils.DeserializeAsync<NetPropNetworkedObjectRef>(mem)!;
			return nref;
		}
		object? intermediateValue = null;
		if (targetType == typeof(Vector2))
		{
			Vector2Dto? dto = await SerializeUtils.DeserializeAsync<Vector2Dto?>(mem);
			if (dto != null)
				intermediateValue = dto.ToVector2();
		}
		else if (targetType == typeof(Vector3))
		{
			Vector3Dto? dto = await SerializeUtils.DeserializeAsync<Vector3Dto?>(mem);
			if (dto != null)
				intermediateValue = dto.ToVector3();
		}
		else if (targetType == typeof(Quaternion))
		{
			UnitQuaternionUInt64Dto? dto =
				await SerializeUtils.DeserializeAsync<UnitQuaternionUInt64Dto?>(mem);
			if (dto != null)
				intermediateValue = dto.ToQuaternion();
		}
		else if (targetType == typeof(Color))
		{
			ColorDto? dto = await SerializeUtils.DeserializeAsync<ColorDto?>(mem);
			if (dto != null)
				intermediateValue = dto.ToColor();
		}
		else if (targetType == typeof(Transform3D))
		{
			Transform3DDto? dto = await SerializeUtils.DeserializeAsync<Transform3DDto?>(mem);
			if (dto != null)
				intermediateValue = dto.ToTransform3D();
		}
		else if (targetType == typeof(ColorSeries))
		{
			ColorSeriesDto? dto = await SerializeUtils.DeserializeAsync<ColorSeriesDto?>(mem);
			if (dto != null)
				intermediateValue = dto.ToColorRange();
		}
		else if (targetType == typeof(NumberSeries))
		{
			NumberSeriesDto? dto = await SerializeUtils.DeserializeAsync<NumberSeriesDto?>(mem);
			if (dto != null)
				intermediateValue = dto.ToNumberSeries();
		}
		else if (targetType == typeof(NumberRange))
		{
			NumberRangeDto? dto = await SerializeUtils.DeserializeAsync<NumberRangeDto?>(mem);
			if (dto != null)
				intermediateValue = dto.ToNumberRange();
		}
		else if (targetType == typeof(UIScale))
		{
			UIScaleDto? dto = await SerializeUtils.DeserializeAsync<UIScaleDto?>(mem);
			if (dto != null)
				intermediateValue = dto.ToUIScale();
		}
		else
		{
			// Standard source-generated type info
			if (targetType.IsEnum)
			{
				int enumValue = await SerializeUtils.DeserializeAsync<int>(mem);
				if (Enum.IsDefined(targetType, enumValue))
				{
					intermediateValue = Enum.ToObject(targetType, enumValue);
				}
				else
				{
					BV.PrintErr("Enum not defined: ", targetType.Name, ": ", enumValue);
					return null;
				}
			}
			else
			{
				try
				{
					intermediateValue = await SerializeUtils.DeserializeAsync(targetType, mem);
				}
				catch (Exception ex)
				{
					BV.PrintErr(ex);
					return null;
				}
			}
		}
		return intermediateValue;
	}

	public void BroadcastPropUpdate(
		NetworkedObject netObj,
		string propName,
		object? propValue,
		bool unreliable
	)
	{
		if (!netObj.IsNetworkReady)
			return;
		if (!netObj.Root.IsLoaded)
			return;

		if (propValue is NetworkedObject nobj)
		{
			propValue = nobj.GetObjectRef();
			if (propValue == null)
			{
				return;
			}
		}
		string netID = netObj.NetworkedObjectID;
		byte[] data = SerializePropValue(propValue);
		long sequence = netObj.GetSequenceForProp(propName);

		_batchBroadcasts.Add(
			new()
			{
				NetID = netID,
				PropName = propName,
				PropValueRaw = data,
				IsUnreliable = unreliable,
				ExcludePeer = -1,
				Sequence = sequence,
			}
		);
	}

	public void NetSendAllPropUpdate(NetworkedObject netObj, int toPeerId)
	{
		NetPropReplicateData[] propData = netObj.GetNetPropReplicateData();
		string netID = netObj.NetworkedObjectID;

		RpcId(toPeerId, nameof(NetRecvPropUpdateBatch), netID, SerializeUtils.Serialize(propData));
	}

	public void BroadcastPropUpdateToServer(
		NetworkedObject netObj,
		string propName,
		object? propValue,
		bool unreliable
	)
	{
		if (!netObj.IsNetworkReady)
			return;
		if (!netObj.Root.IsLoaded)
			return;

		PropertyInfo? propInfo = netObj.GetSyncProperty(propName);

		if (propInfo == null)
			return;

		// Check authority
		if (!CheckPropHasAuthority(propInfo, netObj, NetService.LocalPeerID))
			return;

		if (propValue is NetworkedObject nobj)
		{
			propValue = nobj.GetObjectRef();
			if (propValue == null)
			{
				return;
			}
		}
		string netID = netObj.NetworkedObjectID;
		byte[] data = SerializePropValue(propValue);

		if (unreliable)
		{
			RpcId(1, nameof(NetRecvPropUpdateToServerUnreliable), netID, propName, data);
		}
		else
		{
			RpcId(1, nameof(NetRecvPropUpdateToServer), netID, propName, data);
		}
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Reliable)]
	private void NetRecvPropUpdateToServer(string netID, string propName, byte[] propValueRaw)
	{
		RecvPropUpdateToServer(RemoteSenderId, netID, propName, propValueRaw, false);
	}

	[NetRpc(AuthorityMode.Any, TransferMode = TransferMode.Unreliable)]
	private void NetRecvPropUpdateToServerUnreliable(
		string netID,
		string propName,
		byte[] propValueRaw
	)
	{
		RecvPropUpdateToServer(RemoteSenderId, netID, propName, propValueRaw, true);
	}

	private void RecvPropUpdateToServer(
		int peerID,
		string netID,
		string propName,
		byte[] propValueRaw,
		bool isUnreliable
	)
	{
		if (propValueRaw == null || propValueRaw.Length > MaxSerializedPropBytes)
		{
			BV.PrintErr($"Rejected oversized property update from peer {peerID}.");
			return;
		}

		NetworkedObject? netObj = NetService.Root.GetNetObjectFromID(netID);

		if (netObj != null)
		{
			PropertyInfo? propInfo = netObj.GetSyncProperty(propName);

			// Target property doesn't exist
			if (propInfo == null)
				return;

			if (CheckPropHasAuthority(propInfo, netObj, peerID))
			{
				// Mark -1 to ignore sequence
				netObj.RecvPropUpdate(propName, propValueRaw, -1);
				_batchBroadcasts.Add(
					new()
					{
						NetID = netObj.NetworkedObjectID,
						PropName = propName,
						PropValueRaw = propValueRaw,
						IsUnreliable = isUnreliable,
						ExcludePeer = peerID,
						Sequence = -1,
					}
				);
			}
		}
	}

	public static bool CheckPropHasAuthority(
		PropertyInfo propInfo,
		NetworkedObject netObj,
		int peerID
	)
	{
		SyncVarAttribute? sv = propInfo.GetCustomAttribute<SyncVarAttribute>();

		bool hasAuthority = false;

		if (sv != null)
		{
			if (sv.AllowAuthorWrite && netObj.NetworkAuthority == peerID)
			{
				// Has authority from AllowAuthorWrite
				hasAuthority = true;
			}

			if (sv.ServerOnly && peerID != 1)
			{
				// Disallow if from non server
				hasAuthority = false;
			}
		}
		else
		{
			// Check normally via NetPropAuthority
			hasAuthority = CheckAuthority(peerID, netObj.NetPropAuthority);
		}

		return hasAuthority;
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable, TransferChannel = 1)]
	private void NetRecvPropUpdateBatch(string netID, byte[] propDataRaw)
	{
		if (NetService.ReplicateSync.IsNetworkObjectRemoved(netID))
			return;
		if (propDataRaw == null || propDataRaw.Length > MaxPropBatchBytes)
		{
			BV.PrintErr("Rejected oversized property batch for ", netID);
			return;
		}

		NetPropReplicateData[] propReplicates;

		try
		{
			propReplicates = propDataRaw is { Length: > 0 }
				? SerializeUtils.Deserialize<NetPropReplicateData[]>(propDataRaw) ?? []
				: [];
		}
		catch (Exception ex)
		{
			BV.PrintErr("Failed to deserialize prop batch for ", netID, ": ", ex);
			return;
		}

		NetworkedObject? netObj = NetService.Root.GetNetObj(netID);

		if (netObj != null)
		{
			foreach (NetPropReplicateData r in propReplicates)
			{
				netObj.RecvPropUpdate(r.Name, r.ValueRaw, r.Sequence);
			}
		}
		else
		{
			QueuePendingProps(netID, propReplicates, true);
		}
	}

	private void QueuePendingProps(
		string netID,
		IEnumerable<NetPropReplicateData> props,
		bool isReliable
	)
	{
		foreach (NetPropReplicateData prop in props)
		{
			if (
				string.IsNullOrEmpty(prop.Name)
				|| prop.ValueRaw is not { Length: <= MaxPropBatchBytes }
			)
			{
				RejectPendingPropQueue(netID, "received an invalid property update", isReliable);
				return;
			}

			if (
				!_pendingProps.TryGetValue(
					netID,
					out Dictionary<string, NetPropReplicateData>? pending
				)
			)
			{
				if (_pendingProps.Count >= MaxPendingPropObjects)
				{
					RejectPendingPropQueue(netID, "pending property object limit reached", isReliable);
					return;
				}
				_pendingProps[netID] = pending = new(StringComparer.Ordinal);
			}

			int estimatedBytes = EstimatePendingPropBytes(prop);
			if (pending.TryGetValue(prop.Name, out NetPropReplicateData previous))
			{
				if (prop.Sequence <= previous.Sequence)
					continue;

				int previousBytes = EstimatePendingPropBytes(previous);
				if (
					!ReplicationQueueLimits.CanReplacePendingProp(
						_pendingPropCount,
						_pendingPropBytes,
						previousBytes,
						estimatedBytes
					)
				)
				{
					RejectPendingPropQueue(netID, "pending property byte limit reached", isReliable);
					return;
				}
				pending[prop.Name] = prop;
				_pendingPropBytes += estimatedBytes - previousBytes;
				continue;
			}

			if (pending.Count >= MaxPendingPropsPerObject)
			{
				RejectPendingPropQueue(netID, "pending property limit reached", isReliable);
				return;
			}
			if (
				!ReplicationQueueLimits.CanQueuePendingProp(
					_pendingPropCount,
					_pendingPropBytes,
					estimatedBytes
				)
			)
			{
				RejectPendingPropQueue(netID, "pending property byte limit reached", isReliable);
				return;
			}
			pending.Add(prop.Name, prop);
			_pendingPropCount++;
			_pendingPropBytes += estimatedBytes;
		}
	}

	private void RejectPendingPropQueue(string netID, string reason, bool isReliable)
	{
		if (!isReliable)
		{
			if (
				_pendingProps.TryGetValue(
					netID,
					out Dictionary<string, NetPropReplicateData>? pending
				)
				&& pending.Count == 0
			)
				_pendingProps.Remove(netID);
			BV.PrintWarn("Dropped an unreliable property update for ", netID, ": ", reason);
			return;
		}
		BV.PrintErr("Could not queue reliable property updates for ", netID, ": ", reason);
		NetService.DisconnectSelf(
			"Could not apply a world update. Please retry. If this keeps happening, report the issue.",
			DisconnectionCodeEnum.ConnectionFailure
		);
	}

	private static int EstimatePendingPropBytes(NetPropReplicateData prop) =>
		(int)
			Math.Min(
				int.MaxValue,
				32L + (long)(prop.Name?.Length ?? 0) * sizeof(char) + (prop.ValueRaw?.Length ?? 0)
			);

	private static int EstimatePendingPropsBytes(IEnumerable<NetPropReplicateData> props)
	{
		long bytes = 0;
		foreach (NetPropReplicateData prop in props)
			bytes += EstimatePendingPropBytes(prop);
		return (int)Math.Min(int.MaxValue, bytes);
	}

	/// Flush pending props
	public void FlushPendingProps(NetworkedObject netObj)
	{
		string netID = netObj.NetworkedObjectID;
		if (
			_pendingProps.TryGetValue(
				netID,
				out Dictionary<string, NetPropReplicateData>? queued
			)
		)
		{
			foreach (NetPropReplicateData r in queued.Values)
			{
				netObj.RecvPropUpdate(r.Name, r.ValueRaw, r.Sequence);
			}

			_pendingProps.Remove(netID);
			_pendingPropCount -= queued.Count;
			_pendingPropBytes -= EstimatePendingPropsBytes(queued.Values);
		}
	}

	internal void DiscardPendingProps(string netID)
	{
		if (
			_pendingProps.Remove(
				netID,
				out Dictionary<string, NetPropReplicateData>? queued
			)
		)
		{
			_pendingPropCount -= queued.Count;
			_pendingPropBytes -= EstimatePendingPropsBytes(queued.Values);
		}
	}

	// Resolve objects that point to another object
	public void LookForResolvePending(NetworkedObject netObj)
	{
		foreach ((NetPropNetworkedObjectRef nref, NetworkedObject target) in PendingRefs)
		{
			if (nref.NetID == netObj.NetworkedObjectID)
			{
				try
				{
					nref.TargetProp!.SetValue(target, netObj);
				}
				catch (Exception ex)
				{
					GD.PushError(nref.TargetProp, $" set failure (id {nref.NetID}) ", ex);
				}
				PendingRefs.Remove(nref);
				break;
			}
		}
	}

	// Broadcast Batched Props to peers
	private void BroadcastBatchedProps()
	{
		if (_batchBroadcasts.Count == 0)
			return;

		var groups = _batchBroadcasts.GroupBy(b => (b.ExcludePeer, b.IsUnreliable));

		foreach (var group in groups)
		{
			var payload = BuildPropPayload([.. group]);
			var (excludePeer, isUnreliable) = group.Key;
			BroadcastBatchPropExcludePeer(payload, isUnreliable, excludePeer);
		}

		_batchBroadcasts.Clear();
	}

	private void BroadcastBatchPropExcludePeer(
		BatchPropObjectData[] payload,
		bool unreliable,
		int excludePeer
	)
	{
		// Ignore if net instance is null (can be in creator)
		if (NetService.NetInstance == null)
			return;

		var rpcName = unreliable
			? nameof(NetRecvBatchedPropsUnreliable)
			: nameof(NetRecvBatchedPropsReliable);
		foreach (int peerID in NetService.NetInstance.PeerIds)
		{
			if (peerID == excludePeer)
				continue;
			BatchPropObjectData[] visible = payload
				.Where(item =>
				{
					NetworkedObject? obj = NetService.Root.GetNetObjectFromID(item.NetID);
					return obj != null && NetService.ReplicateSync.IsReplicatedToPeer(peerID, obj);
				})
				.ToArray();
			if (visible.Length > 0)
				RpcId(peerID, rpcName, SerializeUtils.Serialize(visible));
		}
	}

	// Groups flat broadcast list into per-NetID objects
	private static BatchPropObjectData[] BuildPropPayload(List<BatchBroadcastData> broadcasts)
	{
		return
		[
			.. broadcasts
				.GroupBy(b => b.NetID)
				.Select(g => new BatchPropObjectData
				{
					NetID = g.Key,
					Props =
					[
						.. g.Select(b => new BatchPropEntry
						{
							PropName = b.PropName,
							PropValueRaw = b.PropValueRaw,
							Sequence = b.Sequence,
						}),
					],
				}),
		];
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Reliable)]
	private void NetRecvBatchedPropsReliable(byte[] propsRaw)
	{
		NetRecvBatchedProps(propsRaw, true);
	}

	[NetRpc(AuthorityMode.Authority, TransferMode = TransferMode.Unreliable)]
	private void NetRecvBatchedPropsUnreliable(byte[] propsRaw)
	{
		NetRecvBatchedProps(propsRaw, false);
	}

	private void NetRecvBatchedProps(byte[] propsRaw, bool isReliable)
	{
		if (propsRaw == null || propsRaw.Length > MaxPropBatchBytes)
			return;
		BatchPropObjectData[]? objects;
		try
		{
			objects = SerializeUtils.Deserialize<BatchPropObjectData[]>(propsRaw);
		}
		catch (Exception ex)
		{
			BV.PrintErr("Failed to deserialize property broadcast: ", ex);
			return;
		}
		if (objects == null)
			return;

		foreach (var obj in objects)
		{
			NetworkedObject? netObj = NetService.Root.GetNetObjectFromID(obj.NetID);

			if (netObj == null)
			{
				// Queue for later
				QueuePendingProps(
					obj.NetID,
					obj.Props.Select(p => new NetPropReplicateData
					{
						Name = p.PropName,
						ValueRaw = p.PropValueRaw,
						Sequence = p.Sequence,
					}),
					isReliable
				);
				continue;
			}

			foreach (var prop in obj.Props)
			{
				netObj.RecvPropUpdate(prop.PropName, prop.PropValueRaw, prop.Sequence);
			}
		}
	}

	[MemoryPackable]
	private partial struct BatchPropObjectData
	{
		public string NetID;
		public BatchPropEntry[] Props;
	}

	[MemoryPackable]
	private partial struct BatchPropEntry
	{
		public string PropName;
		public byte[] PropValueRaw;
		public long Sequence;
	}

	private struct BatchBroadcastData
	{
		public string NetID;
		public string PropName;
		public byte[] PropValueRaw;
		public bool IsUnreliable;
		public int ExcludePeer;
		public long Sequence;
	}
}
