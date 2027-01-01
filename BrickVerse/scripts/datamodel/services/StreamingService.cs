// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;
using System.Linq;
using BrickVerse.Attributes;
using BrickVerse.Scripting;
using Godot;

namespace BrickVerse.Datamodel.Services;

/// <summary>Client and server controls for replicated instance streaming.</summary>
[Static("Streaming")]
public sealed partial class StreamingService : Instance
{
	internal const bool DefaultEnabled = true;
	private readonly HashSet<Dynamic> _streamHidden = [];
	private readonly Dictionary<string, int> _pendingReplicatedAtomicStreamIns = [];
	private readonly Dictionary<string, int> _completedReplicatedAtomicStreamIns = [];
	private bool _enabled = DefaultEnabled;
	private float _minimumDistance = 128f;
	private float _maximumDistance = 512f;
	private bool _smartStreaming = true;
	private bool _occlusionCulling = true;
	private double _updateElapsed;

	/// <summary>Fires locally when a streamed object becomes visible to this player.</summary>
	[ScriptProperty]
	public BVSignal<Dynamic> InstanceStreamedIn { get; private set; } = new();

	/// <summary>Fires locally when a streamed object leaves this player's streaming radius.</summary>
	[ScriptProperty]
	public BVSignal<Dynamic> InstanceStreamedOut { get; private set; } = new();

	[Editable, ScriptProperty, SyncVar, DefaultValue(DefaultEnabled)]
	public bool Enabled
	{
		get => _enabled;
		set
		{
			if (_enabled == value)
				return;
			_enabled = value;
			OnPropertyChanged();
			ApplyViewportSettings();
			if (!value)
				RestoreHiddenInstances();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public float MinimumDistance
	{
		get => _minimumDistance;
		set
		{
			float sanitized = Mathf.Max(0, value);
			if (Mathf.IsEqualApprox(_minimumDistance, sanitized))
				return;
			_minimumDistance = sanitized;
			if (_maximumDistance < sanitized)
				_maximumDistance = sanitized;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public float MaximumDistance
	{
		get => _maximumDistance;
		set
		{
			float sanitized = Mathf.Max(_minimumDistance, value);
			if (Mathf.IsEqualApprox(_maximumDistance, sanitized))
				return;
			_maximumDistance = sanitized;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public bool SmartStreaming
	{
		get => _smartStreaming;
		set
		{
			if (_smartStreaming == value)
				return;
			_smartStreaming = value;
			OnPropertyChanged();
		}
	}

	[Editable, ScriptProperty, SyncVar]
	public bool OcclusionCulling
	{
		get => _occlusionCulling;
		set
		{
			if (_occlusionCulling == value)
				return;
			_occlusionCulling = value;
			OnPropertyChanged();
			ApplyViewportSettings();
		}
	}

	public override void Init()
	{
		base.Init();
		SetProcess(true);
		ApplyViewportSettings();
	}

	public override void PreDelete()
	{
		RestoreHiddenInstances();
		base.PreDelete();
	}

	public override void Process(double delta)
	{
		base.Process(delta);
		if (!ShouldUseLocalVisibilityStreaming(_enabled, Root.Network.IsServer, Root.Network.ClientConnected))
		{
			if (_streamHidden.Count > 0)
				RestoreHiddenInstances();
			_updateElapsed = 0;
			return;
		}
		if (Root.Entry == null)
			return;
		_updateElapsed += delta;
		if (_updateElapsed < 0.25)
			return;
		_updateElapsed = 0;
		UpdateStreaming();
	}

	internal static bool ShouldUseLocalVisibilityStreaming(
		bool enabled,
		bool isServer,
		bool clientConnected
	) => enabled && !isServer && !clientConnected;

	private void ApplyViewportSettings()
	{
		if (Root?.RootViewport != null)
			Root.RootViewport.UseOcclusionCulling = _enabled && _occlusionCulling;
	}

	private void UpdateStreaming()
	{
		Camera3D? camera = Root.Environment.CurrentGDCamera;
		if (camera == null || !GodotObject.IsInstanceValid(camera))
			return;

		float effectiveMaximum = _maximumDistance;
		if (_smartStreaming)
		{
			float frameBudget = Mathf.Clamp((float)Engine.GetFramesPerSecond() / 60f, 0f, 1f);
			effectiveMaximum = Mathf.Lerp(_minimumDistance, _maximumDistance, frameBudget);
		}

		HashSet<Dynamic> evaluated = [];
		foreach (Dynamic dynamic in Root.Objects.Values.OfType<Dynamic>().ToArray())
		{
			Dynamic target = ResolveStreamingTarget(dynamic, out bool persistent);
			if (!evaluated.Add(target) || !Node.IsInstanceValid(target.GDNode3D))
				continue;

			if (persistent || IsCharacterPart(target))
			{
				StreamIn(target);
				continue;
			}

			float maximum =
				target.StreamingDistance > 0 ? target.StreamingDistance : effectiveMaximum;
			float minimum =
				target.StreamingDistance > 0
					? Mathf.Min(_minimumDistance, target.StreamingDistance * 0.75f)
					: _minimumDistance;
			float distance = target.GDNode3D.GlobalPosition.DistanceTo(camera.GlobalPosition);

			// Hysteresis keeps objects from flickering at the boundary: visible
			// objects leave at MaximumDistance and return at MinimumDistance.
			if (_streamHidden.Contains(target))
			{
				if (distance <= minimum)
					StreamIn(target);
			}
			else if (distance > maximum)
			{
				StreamOut(target);
			}
		}

		foreach (
			Dynamic stale in _streamHidden
				.Where(item => item.IsDeleted || !Node.IsInstanceValid(item.GDNode3D))
				.ToArray()
		)
			_streamHidden.Remove(stale);
	}

	private static Dynamic ResolveStreamingTarget(Dynamic dynamic, out bool persistent)
	{
		persistent = false;
		Dynamic target = dynamic;
		for (Instance? current = dynamic; current != null; current = current.Parent)
		{
			if (current is not Dynamic ancestor)
				continue;
			if (ancestor.StreamingMode == Dynamic.StreamingModeEnum.Persistent)
			{
				persistent = true;
				return ancestor;
			}
			if (ancestor.StreamingMode == Dynamic.StreamingModeEnum.Nonatomic)
				break;
			if (ancestor.StreamingMode == Dynamic.StreamingModeEnum.Atomic)
				target = ancestor;
		}
		return target;
	}

	internal Dynamic? GetAtomicStreamingRoot(NetworkedObject obj)
	{
		Dynamic? target = null;
		for (NetworkedObject? current = obj; current != null; current = current.NetworkParent)
		{
			if (current is not Dynamic dynamic)
				continue;
			if (dynamic.StreamingMode == Dynamic.StreamingModeEnum.Persistent)
				return null;
			if (dynamic.StreamingMode == Dynamic.StreamingModeEnum.Nonatomic)
				break;
			if (dynamic.StreamingMode == Dynamic.StreamingModeEnum.Atomic)
				target = dynamic;
		}
		return target;
	}

	internal bool ShouldReplicateToPlayer(Player player, NetworkedObject obj, bool isResident)
	{
		if (!_enabled || obj is Player || IsOwnedByPlayerCharacter(player, obj))
			return true;

		if (!TryGetSpatialStreamingTarget(obj, out Dynamic target, out float maximum))
			return true;

		float minimum =
			target.StreamingDistance > 0
				? Mathf.Min(_minimumDistance, target.StreamingDistance * 0.75f)
				: _minimumDistance;
		float threshold = isResident ? maximum : minimum;
		return target.GetGlobalPosition().DistanceTo(player.GetGlobalPosition()) <= threshold;
	}

	internal bool TryGetSpatialStreamingTarget(
		NetworkedObject obj,
		out Dynamic target,
		out float maximumDistance
	)
	{
		target = null!;
		maximumDistance = 0;
		if (!_enabled || obj is Player)
			return false;

		Dynamic? dynamic = obj as Dynamic;
		for (
			NetworkedObject? current = obj.NetworkParent;
			dynamic == null && current != null;
			current = current.NetworkParent
		)
			dynamic = current as Dynamic;
		if (dynamic == null || !Node.IsInstanceValid(dynamic.GDNode3D))
			return false;

		target = ResolveStreamingTarget(dynamic, out bool persistent);
		if (persistent || IsCharacterPart(target) || !Node.IsInstanceValid(target.GDNode3D))
			return false;

		maximumDistance =
			target.StreamingDistance > 0 ? target.StreamingDistance : _maximumDistance;
		return true;
	}

	private static bool IsOwnedByPlayerCharacter(Player player, NetworkedObject obj)
	{
		for (NetworkedObject? current = obj; current != null; current = current.NetworkParent)
			if (current == player || current == player.Character)
				return true;
		return false;
	}

	private void StreamOut(Dynamic dynamic)
	{
		if (dynamic.IsHidden || !_streamHidden.Add(dynamic))
			return;
		dynamic.GDNode3D.Visible = false;
		SetGroupStreamingState(dynamic, false);
	}

	private void StreamIn(Dynamic dynamic)
	{
		if (!_streamHidden.Remove(dynamic))
			return;
		if (Node.IsInstanceValid(dynamic.GDNode3D))
			dynamic.GDNode3D.Visible = !dynamic.IsHidden;
		SetGroupStreamingState(dynamic, true);
	}

	private void SetGroupStreamingState(Dynamic root, bool streamedIn)
	{
		SetStreamingState(root, streamedIn);
		bool atomic = root.StreamingMode == Dynamic.StreamingModeEnum.Atomic;
		foreach (NetworkedObject descendant in root.GetNetworkDescendants())
		{
			if (atomic && descendant is Dynamic dynamic)
				SetStreamingState(dynamic, streamedIn);
			if (streamedIn && descendant is Script script)
				script.TryRun();
		}
	}

	internal void NotifyReplicatedStreamIn(Dynamic dynamic)
	{
		dynamic.SetStreamedInState(true);
		InstanceStreamedIn.Invoke(dynamic);
	}

	internal void NotifyReplicatedAtomicMember(
		NetworkedObject member,
		string groupNetworkID,
		int expectedMemberCount
	)
	{
		if (string.IsNullOrEmpty(groupNetworkID) || expectedMemberCount <= 0)
			return;

		if (
			!_pendingReplicatedAtomicStreamIns.TryGetValue(groupNetworkID, out int currentExpected)
			|| expectedMemberCount > currentExpected
		)
			_pendingReplicatedAtomicStreamIns[groupNetworkID] = expectedMemberCount;

		if (
			_completedReplicatedAtomicStreamIns.TryGetValue(
				groupNetworkID,
				out int completedCount
			)
			&& completedCount != expectedMemberCount
		)
			_completedReplicatedAtomicStreamIns.Remove(groupNetworkID);

		if (member is Dynamic dynamic)
		{
			dynamic.SetStreamedInState(false);
			if (dynamic.GDNode3D != null && Node.IsInstanceValid(dynamic.GDNode3D))
				dynamic.GDNode3D.Visible = false;
		}

		TryCompleteReplicatedAtomicStreamIn(groupNetworkID);
	}

	internal void CompleteReplicatedAtomicStreamIn(string groupNetworkID, int expectedMemberCount)
	{
		if (string.IsNullOrEmpty(groupNetworkID) || expectedMemberCount <= 0)
			return;

		_pendingReplicatedAtomicStreamIns[groupNetworkID] = expectedMemberCount;
		_completedReplicatedAtomicStreamIns[groupNetworkID] = expectedMemberCount;
		TryCompleteReplicatedAtomicStreamIn(groupNetworkID);
	}

	internal void ClearReplicatedAtomicGroupState(NetworkedObject root)
	{
		HashSet<string> groupIDs = [];
		Dynamic? rootGroup = GetAtomicStreamingRoot(root);
		if (rootGroup != null)
			groupIDs.Add(rootGroup.NetworkedObjectID);
		foreach (NetworkedObject descendant in root.GetNetworkDescendants())
		{
			Dynamic? group = GetAtomicStreamingRoot(descendant);
			if (group != null)
				groupIDs.Add(group.NetworkedObjectID);
		}
		foreach (string groupID in groupIDs)
			ClearReplicatedAtomicGroupState(groupID);
	}

	internal void ClearReplicatedAtomicGroupState(string groupNetworkID)
	{
		_pendingReplicatedAtomicStreamIns.Remove(groupNetworkID);
		_completedReplicatedAtomicStreamIns.Remove(groupNetworkID);
	}

	internal void NotifyReplicatedStreamOut(NetworkedObject root)
	{
		ClearReplicatedAtomicGroupState(root);
		if (root is Dynamic dynamic)
			SetStreamingState(dynamic, false);
		foreach (NetworkedObject descendant in root.GetNetworkDescendants())
			if (descendant is Dynamic child)
				SetStreamingState(child, false);
	}

	private void SetStreamingState(Dynamic dynamic, bool streamedIn)
	{
		if (dynamic.IsStreamedIn == streamedIn)
			return;
		dynamic.SetStreamedInState(streamedIn);
		if (streamedIn)
			InstanceStreamedIn.Invoke(dynamic);
		else
			InstanceStreamedOut.Invoke(dynamic);
	}

	private void TryCompleteReplicatedAtomicStreamIn(string groupNetworkID)
	{
		if (
			!_pendingReplicatedAtomicStreamIns.TryGetValue(groupNetworkID, out int expectedMemberCount)
			|| !_completedReplicatedAtomicStreamIns.TryGetValue(
				groupNetworkID,
				out int completedMemberCount
			)
			|| completedMemberCount != expectedMemberCount
		)
			return;

		if (Root?.GetNetObjectFromID(groupNetworkID) is not Dynamic groupRoot)
			return;

		int materializedMemberCount = IsReplicatedAtomicMember(groupRoot, groupRoot) ? 1 : 0;
		NetworkedObject[] descendants = groupRoot.GetNetworkDescendants();
		foreach (NetworkedObject descendant in descendants)
			if (IsReplicatedAtomicMember(groupRoot, descendant))
				materializedMemberCount++;
		if (materializedMemberCount < expectedMemberCount)
			return;

		if (IsReplicatedAtomicMember(groupRoot, groupRoot))
			StreamInReplicatedAtomicDynamic(groupRoot);
		foreach (NetworkedObject descendant in descendants)
		{
			if (!IsReplicatedAtomicMember(groupRoot, descendant))
				continue;
			if (descendant is Dynamic dynamic)
				StreamInReplicatedAtomicDynamic(dynamic);
			else if (descendant is Script script)
				script.TryRun();
		}

		_pendingReplicatedAtomicStreamIns.Remove(groupNetworkID);
	}

	private bool IsReplicatedAtomicMember(Dynamic groupRoot, NetworkedObject member) =>
		member.ShouldReplicate
		&& !member.GetType().IsDefined(typeof(NoSyncAttribute), false)
		&& GetAtomicStreamingRoot(member) == groupRoot;

	private void StreamInReplicatedAtomicDynamic(Dynamic dynamic)
	{
		if (dynamic.GDNode3D != null && Node.IsInstanceValid(dynamic.GDNode3D))
			dynamic.GDNode3D.Visible = !dynamic.IsHidden;
		SetStreamingState(dynamic, true);
	}

	private static bool IsCharacterPart(Instance instance)
	{
		for (Instance? current = instance; current != null; current = current.Parent)
			if (current is Player or NPC or BrickversianModel)
				return true;
		return false;
	}

	private void RestoreHiddenInstances()
	{
		foreach (Dynamic dynamic in _streamHidden.ToArray())
		{
			if (Node.IsInstanceValid(dynamic.GDNode3D))
				dynamic.GDNode3D.Visible = !dynamic.IsHidden;
			SetGroupStreamingState(dynamic, true);
		}
		_streamHidden.Clear();
		if (Root?.RootViewport != null)
			Root.RootViewport.UseOcclusionCulling = false;
	}
}
