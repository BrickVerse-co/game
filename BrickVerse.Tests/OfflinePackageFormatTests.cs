using System;
using System.Collections.Generic;
using System.IO;
using BrickVerse.Formats;
using BrickVerse.Shared.AssetLoaders;

namespace BrickVerse.Tests;

public sealed class OfflinePackageFormatTests
{
	[Fact]
	public void DiscoversTypedUrisRequiresAndManualAssets()
	{
		string root = Path.Combine(Path.GetTempPath(), "brickverse-bvxlo-" + Guid.NewGuid().ToString("N"));
		try
		{
			Directory.CreateDirectory(Path.Combine(root, "scripts"));
			Directory.CreateDirectory(Path.Combine(root, ".bvproject"));
			File.WriteAllText(
				Path.Combine(root, "scripts", "main.client.luau"),
				"local mesh = MeshID = '123'\nlocal texture = 'bvasset://texture/456'\nlocal module = require(789)"
			);
			File.WriteAllText(
				Path.Combine(root, ".bvproject", PackedFormat.ManualAssetsFileName),
				"[{\"type\":\"Sound\",\"id\":\"999\"}]"
			);

			IReadOnlyList<PackagedAssetReference> result = PackedFormat.DiscoverPackagedAssets(root);

			Assert.Contains(result, item => item.Type == ResourceType.Mesh && item.Id == "123");
			Assert.Contains(result, item => item.Type == ResourceType.Texture && item.Id == "456");
			Assert.Contains(result, item => item.Type == ResourceType.Prefab && item.Id == "789");
			Assert.Contains(result, item => item.Type == ResourceType.Sound && item.Id == "999");
		}
		finally
		{
			if (Directory.Exists(root))
				Directory.Delete(root, true);
		}
	}

	[Fact]
	public void PackagedAssetPathsAreStableAndEscaped()
	{
		Assert.Equal(
			"assets/mesh/asset%2Fwith%20space.bin",
			ClientExportRuntime.GetAssetArchivePath(ResourceType.Mesh, "asset/with space")
		);
	}
}
