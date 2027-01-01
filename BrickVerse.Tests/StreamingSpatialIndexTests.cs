using BrickVerse.Networking.Synchronizers;

namespace BrickVerse.Tests;

public sealed class StreamingSpatialIndexTests
{
	[Theory]
	[InlineData(-1f, 0f, 511f, 0f)]
	[InlineData(0f, 0f, -511f, 0f)]
	[InlineData(1023f, 1023f, 0f, 0f)]
	public void NearbyCellsIncludeObjectsAcrossPositiveAndNegativeBoundaries(
		float objectX,
		float objectZ,
		float focusX,
		float focusZ
	)
	{
		StreamingSpatialIndex<string> index = new();
		index.Add("object", objectX, objectZ, StreamingSpatialIndex<string>.MaximumIndexedDistance);

		Assert.Contains("object", index.Query(focusX, focusZ));
	}

	[Fact]
	public void AlwaysAndLongRangeObjectsRemainCandidatesAtEveryFocus()
	{
		StreamingSpatialIndex<string> index = new();
		index.Add("persistent", 0, 0, 0, always: true);
		index.Add("long-range", 1_000_000, 1_000_000, 4096);

		var candidates = index.Query(-500_000, -500_000);

		Assert.Contains("persistent", candidates);
		Assert.Contains("long-range", candidates);
	}
}
