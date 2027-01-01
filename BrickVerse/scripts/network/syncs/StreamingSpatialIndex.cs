// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;

namespace BrickVerse.Networking.Synchronizers;

internal sealed class StreamingSpatialIndex<T>
{
	internal const float CellSize = 512f;
	internal const float MaximumIndexedDistance = 2048f;
	private const double MaximumIndexedCoordinate = 1_000_000_000;

	private readonly Dictionary<Cell, List<T>> _cells = [];
	private readonly List<T> _always = [];
	private readonly List<T> _wideRange = [];
	private float _maximumIndexedDistance;

	public void Add(T item, float x, float z, float maximumDistance, bool always = false)
	{
		if (always)
		{
			_always.Add(item);
			return;
		}

		if (
			!IsIndexablePosition(x, z)
			|| !float.IsFinite(maximumDistance)
			|| maximumDistance < 0
			|| maximumDistance > MaximumIndexedDistance
		)
		{
			_wideRange.Add(item);
			return;
		}

		Cell cell = ToCell(x, z);
		if (!_cells.TryGetValue(cell, out List<T>? items))
			_cells[cell] = items = [];
		items.Add(item);
		_maximumIndexedDistance = Math.Max(_maximumIndexedDistance, maximumDistance);
	}

	public IEnumerable<T> Query(float x, float z)
	{
		foreach (T item in _always)
			yield return item;
		foreach (T item in _wideRange)
			yield return item;
		if (_cells.Count == 0 || !IsIndexablePosition(x, z))
			yield break;

		int range = (int)Math.Ceiling(_maximumIndexedDistance / CellSize);
		Cell center = ToCell(x, z);
		for (int cellX = center.X - range; cellX <= center.X + range; cellX++)
			for (int cellZ = center.Z - range; cellZ <= center.Z + range; cellZ++)
				if (_cells.TryGetValue(new(cellX, cellZ), out List<T>? items))
					foreach (T item in items)
						yield return item;
	}

	private static bool IsIndexablePosition(float x, float z) =>
		float.IsFinite(x)
		&& float.IsFinite(z)
		&& Math.Abs((double)x) <= MaximumIndexedCoordinate
		&& Math.Abs((double)z) <= MaximumIndexedCoordinate;

	private static Cell ToCell(float x, float z) =>
		new((int)Math.Floor(x / CellSize), (int)Math.Floor(z / CellSize));

	private readonly record struct Cell(int X, int Z);
}
