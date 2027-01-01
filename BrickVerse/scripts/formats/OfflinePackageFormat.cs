// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BrickVerse.Datamodel;
using BrickVerse.Shared.AssetLoaders;

#if CREATOR
using BrickVerse.Creator;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Datamodel.Resources;
using BrickVerse.Providers.AssetLoaders;
using BrickVerse.Schemas.Progress;
#endif

namespace BrickVerse.Formats;

public enum ClientExportMode
{
	Offline,
	Online,
}

public sealed class PackagedAssetReference
{
	[JsonConverter(typeof(JsonStringEnumConverter<ResourceType>))]
	public ResourceType Type { get; set; }
	public string Id { get; set; } = "";
}

public sealed class ClientExportManifest
{
	public const int CurrentFormatVersion = 2;
	public string ExportId { get; set; } = "";
	public string ProductName { get; set; } = "";

	public int FormatVersion { get; set; } = CurrentFormatVersion;
	public ClientExportMode Mode { get; set; }
	public long OnlineWorldId { get; set; }
	public long MenuWorldId { get; set; }
	public string? RealtimeEndpoint { get; set; }
	public string DistributionChannel { get; set; } = "Direct";
	public string? StorePage { get; set; }
	public bool RequiresBrickVerseAccount { get; set; }
	public bool UsesBrickVerseGameServers { get; set; }
	public bool IncludesServerScripts { get; set; }
	public DateTimeOffset CreatedAt { get; set; }
	public List<PackagedAssetReference> Assets { get; set; } = [];
}

public static class ClientExportRuntime
{
	internal static long LoginWorldId { get; set; }
	internal static string? LoginGameName { get; set; }
	internal static bool HasMenu { get; set; }
	public const string ManifestPath = "client-export.json";
	public static ClientExportManifest? Current { get; internal set; }
	public static bool IsPackagedClient => Current != null;
	public static bool IsOffline => Current?.Mode == ClientExportMode.Offline;

	public static string? ResolvePackagePath(string? configuredPath)
	{
		if (!string.IsNullOrWhiteSpace(configuredPath))
			return configuredPath;
		string? directory = Path.GetDirectoryName(Godot.OS.GetExecutablePath());
		if (directory == null) return null;
		string path = Path.Combine(directory, "experience.bvxlo");
		return File.Exists(path) ? path : null;
	}

	public static ClientExportManifest ReadManifest(string path)
	{
		using var file = File.OpenRead(path);
		ExportSignature.Verify(file);
		using ZipArchive archive = new(file, ZipArchiveMode.Read);
		using Stream stream = (archive.GetEntry(ManifestPath)
			?? throw new InvalidDataException("Missing client export manifest.")).Open();
		return JsonSerializer.Deserialize(stream, OfflinePackageJsonContext.Default.ClientExportManifest)
			?? throw new InvalidDataException("Invalid client export manifest.");
	}

	internal static void LoadFrom(IReadOnlyDictionary<string, byte[]> files)
	{
		Current = files.TryGetValue(ManifestPath, out byte[]? bytes)
			? JsonSerializer.Deserialize(
				Encoding.UTF8.GetString(bytes),
				OfflinePackageJsonContext.Default.ClientExportManifest
			)
			: null;
	}

	public static string GetAssetArchivePath(ResourceType type, string id)
	{
		string safeId = Uri.EscapeDataString(id.Trim());
		return $"assets/{type.ToString().ToLowerInvariant()}/{safeId}.bin";
	}

	public static byte[]? TryReadPackagedAsset(World? world, ResourceType type, string id)
	{
		string path = GetAssetArchivePath(type, id);
		return world?.IO.FileStructure.TryGetValue(path, out byte[]? bytes) == true ? bytes : null;
	}

	public static async Task<ClientExportManifest> MountPackageAsync(World world, byte[] package)
	{
		Dictionary<string, byte[]> mounted = [];
		using MemoryStream input = new(package);
		await Task.Run(() => ExportSignature.Verify(input));
		using ZipArchive archive = new(input, ZipArchiveMode.Read);
		foreach (ZipArchiveEntry entry in archive.Entries)
		{
			if (
				!entry.FullName.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)
				&& !entry.FullName.Equals(ManifestPath, StringComparison.OrdinalIgnoreCase)
			)
				continue;
			await using Stream entryStream = entry.Open();
			using MemoryStream contents = new();
			await entryStream.CopyToAsync(contents);
			mounted[entry.FullName.Replace('\\', '/')] = contents.ToArray();
		}

		if (!mounted.TryGetValue(ManifestPath, out byte[]? manifestBytes))
			throw new InvalidDataException("This package does not contain a client export manifest.");
		foreach ((string path, byte[] contents) in mounted)
			world.IO.FileStructure[path] = contents;
		LoadFrom(world.IO.FileStructure);
		return Current ?? throw new InvalidDataException("The client export manifest is invalid.");
	}

	internal static void PreserveMountedFiles(
		IReadOnlyDictionary<string, byte[]> current,
		Dictionary<string, byte[]> replacement
	)
	{
		foreach ((string path, byte[] contents) in current)
			if (path.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) || path == ManifestPath)
				replacement.TryAdd(path, contents);
	}
}

#if CREATOR
public static partial class PackedFormat
{
	public const string OfflineProjectExtension = ".bvxlo";
	public const string ManualAssetsFileName = "offline-assets.json";

	private static readonly Regex TypedAssetRegex = new(
		@"(?ix)\b(?<type>Texture|Sound|Mesh|Animation|Video|Font|Prefab|Asset)(?:ID|Id)?\b\s*(?:=|:|,)\s*[""']?(?<id>[0-9]{1,20})[""']?",
		RegexOptions.Compiled | RegexOptions.CultureInvariant
	);
	private static readonly Regex AssetUriRegex = new(
		@"(?ix)\bbvasset://(?<type>texture|sound|mesh|animation|video|font|prefab)/(?<id>[A-Za-z0-9_-]+)",
		RegexOptions.Compiled | RegexOptions.CultureInvariant
	);
	private static readonly Regex RequireAssetRegex = new(
		@"(?ix)\brequire\s*\(\s*[""']?(?<id>[0-9]{1,20})[""']?\s*\)",
		RegexOptions.Compiled | RegexOptions.CultureInvariant
	);

	public static IReadOnlyList<PackagedAssetReference> DiscoverPackagedAssets(string projectPath)
	{
		Dictionary<string, PackagedAssetReference> found = new(StringComparer.OrdinalIgnoreCase);
		foreach (string file in Directory.EnumerateFiles(projectPath, "*", SearchOption.AllDirectories))
		{
			string relative = Path.GetRelativePath(projectPath, file).Replace('\\', '/');
			if (relative.StartsWith(".bvproject/", StringComparison.OrdinalIgnoreCase))
				continue;
			string extension = Path.GetExtension(file).ToLowerInvariant();
			if (extension is not (".lua" or ".luau" or ".js" or ".ts" or ".json" or ".txt" or ".cs"))
				continue;
			try
			{
				AddAssetReferences(File.ReadAllText(file), found);
			}
			catch (IOException) { }
			catch (UnauthorizedAccessException) { }
		}
		AddOpenWorldAssetReferences(projectPath, found);

		string manualPath = Path.Combine(projectPath, ".bvproject", ManualAssetsFileName);
		if (File.Exists(manualPath))
		{
			List<PackagedAssetReference>? manual = JsonSerializer.Deserialize(
				File.ReadAllText(manualPath),
				OfflinePackageJsonContext.Default.ListPackagedAssetReference
			);
			foreach (PackagedAssetReference asset in manual ?? [])
				AddAsset(found, asset.Type, asset.Id);
		}

		return found.Values
			.OrderBy(asset => asset.Type)
			.ThenBy(asset => asset.Id, StringComparer.OrdinalIgnoreCase)
			.ToArray();
	}

	private static void AddOpenWorldAssetReferences(
		string projectPath,
		Dictionary<string, PackagedAssetReference> found
	)
	{
		string normalized = Path.GetFullPath(projectPath).TrimEnd(Path.DirectorySeparatorChar);
		foreach (CreatorSession session in CreatorService.Sessions)
		{
			if (!string.Equals(
				Path.GetFullPath(session.ProjectFolderPath).TrimEnd(Path.DirectorySeparatorChar),
				normalized,
				StringComparison.OrdinalIgnoreCase
			))
				continue;
			foreach (World world in session.OpenedWorlds)
				foreach (NetworkedObject asset in world.Assets.GetNetworkedChildren())
					switch (asset)
					{
						case BVMeshAsset mesh:
							AddAsset(found, ResourceType.Mesh, mesh.AssetID);
							break;
						case BVMeshAnimationAsset animation:
							AddAsset(found, ResourceType.Animation, animation.AssetID);
							break;
						case BVAudioAsset audio:
							AddAsset(found, ResourceType.Sound, audio.AudioID);
							break;
						case BVVideoAsset video:
							AddAsset(found, ResourceType.Video, video.VideoID);
							break;
						case BVFontAsset font:
							AddAsset(found, ResourceType.Font, font.FontID);
							break;
						case BVImageAsset image:
							ResourceType type = image.ImageType switch
							{
								ImageTypeEnum.UserAvatar => ResourceType.UserBodyshot,
								ImageTypeEnum.UserAvatarHeadshot => ResourceType.UserHeadshot,
								ImageTypeEnum.GuildIcon => ResourceType.GuildIcon,
								ImageTypeEnum.GuildBanner => ResourceType.GuildBanner,
								_ => ResourceType.Texture,
							};
							AddAsset(found, type, image.ImageID);
							break;
					}
		}
	}

	internal static async Task PackOfflineProjectToFile(
		BrickVerse.Creator.UI.ExportAuthorization authorization, string productName,
		string projectPath,
		string filePath,
		ClientExportMode mode,
		IProgress<LoadOverlayProgress>? progress = null,
		long menuWorldId = 0, string? realtimeEndpoint = null,
		string distributionChannel = "Direct", string? storePage = null
	)
	{
		byte[] basePackage = await PackProject(projectPath, progress);
		IReadOnlyList<PackagedAssetReference> assets = DiscoverPackagedAssets(projectPath);
		ClientExportManifest manifest = new()
		{
			Mode = mode,
			ExportId = authorization.Id, ProductName = productName,
			OnlineWorldId = mode == ClientExportMode.Online ? authorization.WorldId : 0,
			RealtimeEndpoint = mode == ClientExportMode.Offline ? realtimeEndpoint : null,
			DistributionChannel = distributionChannel,
			StorePage = storePage,
			MenuWorldId = mode == ClientExportMode.Online ? menuWorldId : 0,
			RequiresBrickVerseAccount = mode == ClientExportMode.Online,
			UsesBrickVerseGameServers = mode == ClientExportMode.Online,
			IncludesServerScripts = false,
			CreatedAt = DateTimeOffset.UtcNow,
			Assets = [.. assets],
		};

		using MemoryStream output = new();
		await output.WriteAsync(basePackage);
		using (ZipArchive archive = new(output, ZipArchiveMode.Update, true))
		{
			if (mode == ClientExportMode.Offline || manifest.MenuWorldId > 0)
				StripServerScripts(archive);
			else
				foreach (ZipArchiveEntry entry in archive.Entries.ToArray())
					entry.Delete();
			int current = 0;
			BVAssetProvider provider = new();
			foreach (PackagedAssetReference asset in assets)
			{
				current++;
				progress?.Report(new()
				{
					Status = $"Packaging {asset.Type} {asset.Id}",
					Current = current,
					Total = assets.Count,
				});
				byte[] bytes = await provider.FetchRawResourceAsync(asset.Type, asset.Id);
				ZipArchiveEntry entry = archive.CreateEntry(
					ClientExportRuntime.GetAssetArchivePath(asset.Type, asset.Id),
					CompressionLevel.Optimal
				);
				await using Stream stream = entry.Open();
				await stream.WriteAsync(bytes);
			}

			ZipArchiveEntry manifestEntry = archive.CreateEntry(ClientExportRuntime.ManifestPath);
			await using Stream manifestStream = manifestEntry.Open();
			await JsonSerializer.SerializeAsync(
				manifestStream,
				manifest,
				OfflinePackageJsonContext.Default.ClientExportManifest
			);
		}

		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
		progress?.Report(new() { Status = "Verifying export with BrickVerse…" });
		await authorization.Seal(output);
		await File.WriteAllBytesAsync(filePath, output.ToArray());
	}

	private static void StripServerScripts(ZipArchive archive)
	{
		foreach (ZipArchiveEntry entry in archive.Entries
			.Where(item => item.FullName.EndsWith(".bvxw", StringComparison.OrdinalIgnoreCase)
				|| item.FullName.EndsWith(".bvworld", StringComparison.OrdinalIgnoreCase))
			.ToArray())
		{
			byte[] bytes;
			using (Stream stream = entry.Open())
			using (MemoryStream contents = new())
			{
				stream.CopyTo(contents);
				bytes = contents.ToArray();
			}
			PolyFormat.PolyRootData data = PolyFormat.ReadRootDataBytes(bytes);
			bool changed = false;
			List<PolyFormat.PolyObject> roots = [];
			foreach (PolyFormat.PolyObject item in data.Objects)
				if (RemoveServerScripts(item, ref changed))
					roots.Add(item);
			data.Objects = [.. roots];
			if (!changed)
				continue;
			string path = entry.FullName;
			entry.Delete();
			byte[] sanitized = PolyFormat.WriteRootDataBytes(data);
			ZipArchiveEntry replacementWorld = archive.CreateEntry(path, CompressionLevel.NoCompression);
			using Stream replacementWorldStream = replacementWorld.Open();
			replacementWorldStream.Write(sanitized);
		}

		ZipArchiveEntry? indexEntry = archive.GetEntry("index.json");
		if (indexEntry == null)
			return;
		Dictionary<string, string>? index;
		using (Stream stream = indexEntry.Open())
		using (StreamReader reader = new(stream))
			index = JsonSerializer.Deserialize(
				reader.ReadToEnd(),
				ProjectJSONGenerationContext.Default.DictionaryStringString
			);
		indexEntry.Delete();
		foreach (string path in (index ?? []).Values
			.Where(IsServerScriptPath)
			.ToArray())
			archive.GetEntry(path)?.Delete();
		if (index != null)
			foreach (string key in index.Where(item => IsServerScriptPath(item.Value)).Select(item => item.Key).ToArray())
				index.Remove(key);
		ZipArchiveEntry replacement = archive.CreateEntry("index.json");
		using Stream replacementStream = replacement.Open();
		JsonSerializer.Serialize(
			replacementStream,
			index ?? [],
			ProjectJSONGenerationContext.Default.DictionaryStringString
		);
	}

	private static bool RemoveServerScripts(PolyFormat.PolyObject item, ref bool changed)
	{
		if (item.ClassName == nameof(ServerScript))
		{
			changed = true;
			return false;
		}
		List<PolyFormat.PolyObject> children = [];
		foreach (PolyFormat.PolyObject child in item.Children)
			if (RemoveServerScripts(child, ref changed))
				children.Add(child);
		if (children.Count != item.Children.Length)
			changed = true;
		item.Children = [.. children];
		return true;
	}

	private static bool IsServerScriptPath(string path) =>
		path.Contains(".server.", StringComparison.OrdinalIgnoreCase);

	public static void EnsureManualAssetsFile(string projectPath)
	{
		string directory = Path.Combine(projectPath, ".bvproject");
		Directory.CreateDirectory(directory);
		string path = Path.Combine(directory, ManualAssetsFileName);
		if (!File.Exists(path))
			File.WriteAllText(path, "[]" + System.Environment.NewLine);
	}

	private static void AddAssetReferences(
		string source,
		Dictionary<string, PackagedAssetReference> found
	)
	{
		foreach (Match match in TypedAssetRegex.Matches(source))
			AddAsset(found, ParseResourceType(match.Groups["type"].Value), match.Groups["id"].Value);
		foreach (Match match in AssetUriRegex.Matches(source))
			AddAsset(found, ParseResourceType(match.Groups["type"].Value), match.Groups["id"].Value);
		foreach (Match match in RequireAssetRegex.Matches(source))
			AddAsset(found, ResourceType.Prefab, match.Groups["id"].Value);
	}

	private static ResourceType ParseResourceType(string value) => value.ToLowerInvariant() switch
	{
		"texture" => ResourceType.Texture,
		"sound" => ResourceType.Sound,
		"mesh" => ResourceType.Mesh,
		"animation" => ResourceType.Animation,
		"video" => ResourceType.Video,
		"font" => ResourceType.Font,
		"prefab" or "asset" => ResourceType.Prefab,
		_ => ResourceType.Prefab,
	};

	private static void AddAsset(
		Dictionary<string, PackagedAssetReference> found,
		ResourceType type,
		string id
	)
	{
		id = id.Trim();
		if (id.Length == 0 || id == "0")
			return;
		found[$"{type}:{id}"] = new() { Type = type, Id = id };
	}
}
#endif

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ClientExportManifest))]
[JsonSerializable(typeof(List<PackagedAssetReference>))]
internal partial class OfflinePackageJsonContext : JsonSerializerContext { }
