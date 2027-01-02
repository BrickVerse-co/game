using BrickVerse.Attributes;
using BrickVerse.Networking.Synchronizers;
using BrickVerse.Scripting;

namespace BrickVerse.Tests;

public sealed class ReplicationPendingTests
{
	[Theory]
	[InlineData(-1, false)]
	[InlineData(0, true)]
	[InlineData(599, true)]
	[InlineData(600, false)]
	public void PendingStreamingObjectQueueHasAFixedLimit(int pendingObjectCount, bool expected)
	{
		Assert.Equal(expected, NetworkReplicateSync.CanQueueStreamingObject(pendingObjectCount));
	}

	[Theory]
	[InlineData(-1, false)]
	[InlineData(0, true)]
	[InlineData(65_535, true)]
	[InlineData(65_536, false)]
	public void PendingJoinObjectQueueHasAFixedLimit(int pendingObjectCount, bool expected)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.CanQueuePlaceReplicateObject(pendingObjectCount)
		);
	}

	[Theory]
	[InlineData(0, 0, false)]
	[InlineData(2, 0, false)]
	[InlineData(1, 1, true)]
	[InlineData(2, 2, true)]
	[InlineData(2, 1, false)]
	public void AtomicGroupCompletesOnlyAfterEveryMemberIsResident(
		int expectedMemberCount,
		int residentMemberCount,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.HasCompleteAtomicGroup(
				expectedMemberCount,
				residentMemberCount
			)
		);
	}

	[Theory]
	[InlineData("", 0, true)]
	[InlineData("", 2, false)]
	[InlineData("atomic-root", 1, false)]
	[InlineData("atomic-root", 2, true)]
	public void AtomicGroupMetadataRequiresAGroupAndMultipleMembers(
		string groupNetworkID,
		int memberCount,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.HasValidAtomicGroupMetadata(groupNetworkID, memberCount)
		);
	}

	[Theory]
	[InlineData(-1, false)]
	[InlineData(0, true)]
	[InlineData(131_071, true)]
	[InlineData(131_072, false)]
	public void IncomingMessageQueueHasAFixedLimit(int queuedMessageCount, bool expected)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.CanQueueIncomingMessage(queuedMessageCount)
		);
	}

	[Fact]
	public void NoSyncLogDispatcherCannotKeepStreamingReconciliationActive()
	{
		bool loggerIsNoSync = typeof(LogDispatcher).IsDefined(typeof(NoSyncAttribute), false);

		Assert.True(loggerIsNoSync);
		Assert.False(NetworkReplicateSync.CanStreamReplicateObject(true, loggerIsNoSync));
		Assert.False(NetworkReplicateSync.CanStreamReplicateObject(false, false));
		Assert.True(NetworkReplicateSync.CanStreamReplicateObject(true, false));
	}

	[Theory]
	[InlineData(0, false)]
	[InlineData(1, true)]
	[InlineData(300, true)]
	[InlineData(301, false)]
	public void ReplicateRemoveBatchesHaveAFixedSize(int count, bool expected)
	{
		Assert.Equal(expected, NetworkReplicateSync.HasValidReplicateRemoveBatchSize(count));
	}

	[Theory]
	[InlineData(-1, false)]
	[InlineData(0, true)]
	[InlineData(16_383, true)]
	[InlineData(16_384, false)]
	public void PendingTransformQueueHasAFixedLimit(int pendingTransformCount, bool expected)
	{
		Assert.Equal(
			expected,
			ReplicationQueueLimits.CanQueuePendingTransform(pendingTransformCount)
		);
	}

	[Theory]
	[InlineData(0, 0, true)]
	[InlineData(2, 2, true)]
	[InlineData(2, 1, false)]
	[InlineData(2, 3, false)]
	[InlineData(0, -1, false)]
	public void TransformResidencyMustMatchTheCurrentObjectGeneration(
		long currentGeneration,
		long receivedGeneration,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			ReplicationQueueLimits.IsResidencyGenerationCurrent(
				currentGeneration,
				receivedGeneration
			)
		);
	}

	[Theory]
	[InlineData(0, 0, true)]
	[InlineData(0, 2, true)]
	[InlineData(2, 1, false)]
	[InlineData(2, 2, true)]
	[InlineData(-1, 0, false)]
	public void ReplicationCannotMoveResidencyGenerationBackwards(
		long currentGeneration,
		long incomingGeneration,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			ReplicationQueueLimits.CanAdvanceResidencyGeneration(
				currentGeneration,
				incomingGeneration
			)
		);
	}

	[Theory]
	[InlineData(0, 0, 262_144, true)]
	[InlineData(16_383, 16_777_184, 32, true)]
	[InlineData(16_384, 0, 32, false)]
	[InlineData(1, 16_777_216, 1, false)]
	[InlineData(-1, 0, 1, false)]
	public void PendingPropertyQueueHasCountAndByteLimits(
		int pendingPropCount,
		int pendingPropBytes,
		int nextPropBytes,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			ReplicationQueueLimits.CanQueuePendingProp(
				pendingPropCount,
				pendingPropBytes,
				nextPropBytes
			)
		);
	}

	[Theory]
	[InlineData(16_384, 16_777_216, 64, 64, true)]
	[InlineData(16_384, 16_777_216, 64, 65, false)]
	[InlineData(1, 64, 65, 64, false)]
	[InlineData(0, 0, 0, 1, false)]
	public void ReplacingPendingPropertyKeepsCountAndByteLimits(
		int pendingCount,
		int currentBytes,
		int previousBytes,
		int nextBytes,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			ReplicationQueueLimits.CanReplacePendingProp(
				pendingCount,
				currentBytes,
				previousBytes,
				nextBytes
			)
		);
	}

	[Theory]
	[InlineData(false, 0, 0, 0, 0, 100, true)]
	[InlineData(false, 4096, 0, 0, 0, 100, false)]
	[InlineData(true, 4096, 1023, 10, 100, 100, true)]
	[InlineData(true, 1, 1024, 10, 100, 100, false)]
	[InlineData(false, 1, 1024, 10, 100, 100, false)]
	[InlineData(true, 1, 1, 16_384, 100, 100, false)]
	[InlineData(true, 1, 1, 16_383, 16_777_116, 100, true)]
	[InlineData(true, 1, 1, 16_383, 16_777_117, 100, false)]
	public void PendingReplicationQueuesRespectAllLimits(
		bool hasParentQueue,
		int pendingParentCount,
		int queuedForParent,
		int pendingReplicateCount,
		int pendingReplicateBytes,
		int nextReplicateBytes,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.CanQueuePendingReplicate(
				hasParentQueue,
				pendingParentCount,
				queuedForParent,
				pendingReplicateCount,
				pendingReplicateBytes,
				nextReplicateBytes
			)
		);
	}
}
