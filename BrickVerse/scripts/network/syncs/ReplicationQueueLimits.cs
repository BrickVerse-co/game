// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace BrickVerse.Networking.Synchronizers;

internal static class ReplicationQueueLimits
{
	internal const int MaxPendingTransformObjects = 16_384;
	internal const int MaxPendingPropCount = 16_384;
	internal const int MaxPendingPropBytes = 16 * 1024 * 1024;

	internal static bool IsResidencyGenerationCurrent(long currentGeneration, long receivedGeneration) =>
		currentGeneration >= 0 && currentGeneration == receivedGeneration;

	internal static bool CanAdvanceResidencyGeneration(long currentGeneration, long incomingGeneration) =>
		currentGeneration >= 0 && incomingGeneration >= currentGeneration;

	internal static bool CanQueuePendingTransform(int pendingTransformCount) =>
		pendingTransformCount >= 0 && pendingTransformCount < MaxPendingTransformObjects;

	internal static bool CanQueuePendingProp(int count, int currentBytes, int nextBytes) =>
		count >= 0
		&& count < MaxPendingPropCount
		&& currentBytes >= 0
		&& nextBytes >= 0
		&& currentBytes <= MaxPendingPropBytes - nextBytes;

	internal static bool CanReplacePendingProp(
		int pendingCount,
		int currentBytes,
		int previousBytes,
		int nextBytes
	) =>
		pendingCount > 0
		&& currentBytes >= previousBytes
		&& CanQueuePendingProp(pendingCount - 1, currentBytes - previousBytes, nextBytes);
}
