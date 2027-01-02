using System.Reflection;
using BrickVerse.Attributes;
using BrickVerse.Networking;
using BrickVerse.Networking.Synchronizers;

namespace BrickVerse.Tests;

public sealed class ReplicationAcknowledgementTests
{
	[Theory]
	[InlineData("NetRecvChunk")]
	[InlineData("NetAckPlaceReplicationChunk")]
	[InlineData("NetAckStreamingChunk")]
	[InlineData("NetRecvReplicate")]
	[InlineData("NetRecvReplicateRemove")]
	public void ReplicationLifecycleTrafficUsesItsOwnReliableChannel(string methodName)
	{
		MethodInfo? method = typeof(NetworkReplicateSync).GetMethod(methodName,
			BindingFlags.NonPublic | BindingFlags.Instance);
		Assert.NotNull(method);
		NetRpcAttribute? rpc = method.GetCustomAttribute<NetRpcAttribute>();
		Assert.NotNull(rpc);
		Assert.Equal(TransferMode.Reliable, rpc.TransferMode);
		Assert.Equal(2, rpc.TransferChannel);
	}

	[Fact]
	public void LaterAcknowledgementRecoversMissingEarlierAcknowledgement()
	{
		// The receiver processes chunks in order. ACK 867 proves 864..866 were
		// applied, even if their individual acknowledgements did not arrive.
		Assert.Equal(868, NetworkReplicateSync.AdvanceChunkAcknowledgement(864, 872, 867));
	}

	[Theory]
	[InlineData(864, 872, 863, 864)]
	[InlineData(864, 872, 864, 865)]
	[InlineData(864, 872, 871, 872)]
	[InlineData(864, 872, 872, 864)]
	[InlineData(864, 872, -1, 864)]
	public void DuplicateOrUnsentChunksCannotIncorrectlyAdvanceWindow(
		int acknowledged, int sent, int index, int expected)
	{
		Assert.Equal(expected, NetworkReplicateSync.AdvanceChunkAcknowledgement(acknowledged, sent, index));
	}

	[Theory]
	[InlineData(false, true, 1, false, false)]
	[InlineData(true, false, 1, false, false)]
	[InlineData(true, false, 1, true, true)]
	[InlineData(true, true, 0, true, false)]
	[InlineData(true, true, 1, false, true)]
	public void StreamingPollReconcilesDisabledPeersAndRequiresConnectedServerPeers(
		bool isServer,
		bool streamingEnabled,
		int peerCount,
		bool hasReconciliationWork,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.ShouldPollStreamingPeers(
				isServer,
				streamingEnabled,
				peerCount,
				hasReconciliationWork
			)
		);
	}

	[Theory]
	[InlineData(0, 0, false)]
	[InlineData(4, 0, false)]
	[InlineData(4, 4, true)]
	[InlineData(3, 4, false)]
	public void StreamingAcknowledgementOnlyMatchesCurrentPositiveSequence(
		long expectedSequence,
		long receivedSequence,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.MatchesStreamingAcknowledgement(
				expectedSequence,
				receivedSequence
			)
		);
	}

	[Theory]
	[InlineData(0, 0, 1, true)]
	[InlineData(1, 0, 1, true)]
	[InlineData(1, 0, 2, false)]
	[InlineData(1, 1, 2, false)]
	[InlineData(-1, 0, 1, false)]
	public void StreamingSequenceUsesExactlyOneChunkAndRejectsNegativeValues(
		long sequence,
		int chunkIndex,
		int chunkCount,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.HasValidStreamingChunkMetadata(sequence, chunkIndex, chunkCount)
		);
	}

	[Theory]
	[InlineData(-1, false)]
	[InlineData(0, true)]
	[InlineData(4, true)]
	[InlineData(5, false)]
	public void StreamingRetriesHaveAFiniteLimit(int retryCount, bool expected)
	{
		Assert.Equal(expected, NetworkReplicateSync.CanRetryStreamingChunk(retryCount));
	}

	[Theory]
	[InlineData(false, false, false)]
	[InlineData(false, true, false)]
	[InlineData(true, false, false)]
	[InlineData(true, true, true)]
	public void DeferredReparentUpdateWaitsUntilObjectAndParentAreResident(
		bool objectIsResident,
		bool parentIsResident,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.CanFlushDeferredReplicate(objectIsResident, parentIsResident)
		);
	}
}
