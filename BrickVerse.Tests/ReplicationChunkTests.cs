using System;
using System.Collections.Generic;
using BrickVerse.Datamodel.Services;
using BrickVerse.Networking;
using BrickVerse.Networking.Synchronizers;
using BrickVerse.Utils;
using BrickVerse.Utils.Compression;

namespace BrickVerse.Tests;

public sealed class ReplicationChunkTests
{
	[Theory]
	[InlineData(0, false)]
	[InlineData(1, true)]
	[InlineData(524_288, true)]
	[InlineData(524_289, false)]
	public void DirectReplicationPayloadsStayWithinTheReceiverLimit(int payloadBytes, bool expected)
	{
		Assert.Equal(expected, NetworkReplicateSync.CanSendSingleReplicatePayload(payloadBytes));
	}

	[Fact]
	public void SingleObjectChunkFitsTheReceiverCompressedByteLimit()
	{
		NetworkService.NetReplicateData data = CreateObjectWithPayload(300 * 1024);

		List<NetworkService.NetReplicateData[]> chunks = NetworkReplicateSync.BuildChunks([data]);
		Assert.Single(chunks);

		byte[] compressed = ZstdCompressionUtils.Compress(SerializeUtils.Serialize(chunks[0]));
		Assert.True(compressed.Length > 256 * 1024);
		Assert.True(
			compressed.Length <= NetworkReplicateSync.MaxIncomingChunkBytes,
			$"The sender produced a {compressed.Length}-byte chunk, above the {NetworkReplicateSync.MaxIncomingChunkBytes}-byte receiver limit."
		);
	}

	[Fact]
	public void SingleObjectAboveTheDecompressedLimitIsRejectedBeforeSending()
	{
		NetworkService.NetReplicateData data = CreateObjectWithPayload(600 * 1024);

		NetworkException exception = Assert.Throws<NetworkException>(() => NetworkReplicateSync.BuildChunks([data]));

		Assert.Contains(data.NetworkID, exception.Message);
	}

	[Fact]
	public void SingleObjectArrayOverTheDecompressedLimitIsRejectedBeforeSending()
	{
		int low = 0;
		int high = NetworkReplicateSync.MaxDecodedChunkBytes;
		while (low < high)
		{
			int middle = low + (high - low + 1) / 2;
			NetworkService.NetReplicateData candidate = CreateObjectWithPayload(middle);
			if (SerializeUtils.Serialize(candidate).Length <= NetworkReplicateSync.MaxDecodedChunkBytes)
				low = middle;
			else
				high = middle - 1;
		}

		NetworkService.NetReplicateData data = CreateObjectWithPayload(low);
		Assert.True(SerializeUtils.Serialize(data).Length <= NetworkReplicateSync.MaxDecodedChunkBytes);
		Assert.True(SerializeUtils.Serialize(new[] { data }).Length > NetworkReplicateSync.MaxDecodedChunkBytes);

		NetworkException exception = Assert.Throws<NetworkException>(() => NetworkReplicateSync.BuildChunks([data]));

		Assert.Contains(data.NetworkID, exception.Message);
	}

	[Theory]
	[InlineData(0, 1, true)]
	[InlineData(0, 2_097_152, true)]
	[InlineData(0, 2_097_153, false)]
	[InlineData(1_500_000, 597_152, true)]
	[InlineData(1_500_000, 597_153, false)]
	public void JoinReplicationRoundsStayWithinTheServerMemoryBudget(
		int currentBytes,
		int nextBytes,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.CanAddToPlaceReplicationRound(currentBytes, nextBytes)
		);
	}

	[Theory]
	[InlineData(0, 0, 524_288, true)]
	[InlineData(1, 200_000, 62_144, true)]
	[InlineData(1, 200_000, 62_145, false)]
	[InlineData(1, 0, 524_288, false)]
	[InlineData(300, 0, 1, false)]
	public void StreamedChunksStayWithinObjectAndDecodedByteBudgets(
		int objectCount,
		int currentBytes,
		int nextBytes,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.CanAddToStreamingChunk(objectCount, currentBytes, nextBytes)
		);
	}

	[Theory]
	[InlineData(0, 1_048_576, true)]
	[InlineData(15_728_640, 1_048_576, true)]
	[InlineData(15_728_641, 1_048_576, false)]
	[InlineData(16_777_216, 1, false)]
	[InlineData(-1, 1, false)]
	public void ServerStreamingInFlightBytesStayWithinGlobalBudget(
		int currentBytes,
		int nextBytes,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			NetworkReplicateSync.CanReserveStreamingChunk(currentBytes, nextBytes)
		);
	}

	private static NetworkService.NetReplicateData CreateObjectWithPayload(int payloadBytes)
	{
		byte[] payload = new byte[payloadBytes];
		new Random(42).NextBytes(payload);

		return new NetworkService.NetReplicateData
		{
			Name = "LargeObject",
			ClassName = "Part",
			NodePath = "Workspace.LargeObject",
			ParentNodePath = "Workspace",
			ParentNodeID = "workspace",
			NetworkID = "large-object",
			Props =
			[
				new NetworkService.NetPropReplicateData
				{
					Name = "Payload",
					ValueRaw = payload,
				},
			],
		};
	}
}
