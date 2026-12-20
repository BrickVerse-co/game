// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Data;
using BrickVerse.Shared;
using BrickVerse.Utils;
#if CREATOR
using Godot;
using BrickVerse.Schemas.Progress;
using BrickVerse.Datamodel.Resources;
using BrickVerse.Creator.Managers;
using BrickVerse.Creator;
using BrickVerse.Datamodel.Creator;
using System.Collections.Concurrent;
using System.Threading;
using Script = BrickVerse.Datamodel.Script;
using static BrickVerse.Creator.Managers.AddonsManager;
#endif


namespace BrickVerse.Formats;

public static partial class PackedFormat
{
	internal const string MetaExtension = ".meta";
	private const int MaxParallelism = 10;

	internal static string GetStamp()
	{
		return new DateTimeOffset(DateTime.UtcNow).ToUnixTimeSeconds().ToString();
	}

#if CREATOR
	internal static string GetMetaPath(string absoluteFilePath) => absoluteFilePath + MetaExtension;

	internal static string? ReadMetaId(string metaPath)
	{
		if (!File.Exists(metaPath))
			return null;
		try
		{
			string json = File.ReadAllText(metaPath);
			var dict = JsonSerializer.Deserialize(
				json,
				ProjectJSONGenerationContext.Default.DictionaryStringString
			);
			return dict != null && dict.TryGetValue("id", out string? id) ? id : null;
		}
		catch
		{
			return null;
		}
	}

	internal static void WriteMetaId(string metaPath, string id)
	{
		Dictionary<string, string> dict = new() { ["id"] = id };
		File.WriteAllText(
			metaPath,
			JsonSerializer.Serialize(
				dict,
				ProjectJSONGenerationContext.Default.DictionaryStringString
			)
		);
	}

	public static async Task<byte[]> PackProject(
		string projectPath,
		IProgress<LoadOverlayProgress>? progress = null
	)
	{
		SaveOpenProjectWorlds(projectPath);
		using MemoryStream stream = new();
		using (ZipArchive archive = new(stream, ZipArchiveMode.Create, true))
		{
			await PackProjectToArchive(projectPath, archive, progress);
		}
		return stream.ToArray();
	}

	private static void SaveOpenProjectWorlds(string projectPath)
	{
		string normalizedProjectPath = Path.GetFullPath(projectPath)
			.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		foreach (CreatorSession session in CreatorService.Sessions.ToArray())
		{
			string sessionPath = Path.GetFullPath(session.ProjectFolderPath)
				.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			if (
				!string.Equals(
					sessionPath,
					normalizedProjectPath,
					StringComparison.OrdinalIgnoreCase
				)
			)
				continue;

			foreach (World world in session.OpenedWorlds.ToArray())
			{
				if (string.IsNullOrWhiteSpace(world.WorldFilePath))
					continue;
				string destination = session.GlobalizePath(world.WorldFilePath);
				PolyFormat.SaveWorldToFile(world, destination);
			}
			session.Save();
		}
	}

	public static async Task<byte[]> PackModel(
		Instance model,
		IProgress<LoadOverlayProgress>? progress = null
	)
	{
		using MemoryStream stream = new();
		using (ZipArchive archive = new(stream, ZipArchiveMode.Create, true))
		{
			await PackModelToArchive(model, archive, progress);
		}
		return stream.ToArray();
	}

	public static async Task PackProjectToArchive(
		string projectPath,
		ZipArchive archive,
		IProgress<LoadOverlayProgress>? progress = null
	)
	{
		string metaJsonPath = projectPath.PathJoin(Globals.ProjectMetaFileName);
		string inputJsonPath = projectPath.PathJoin(Globals.ProjectInputMapName);

		progress?.Report(new() { Status = "Packing project...", Current = 0 });

		// Pack input
		ZipArchiveEntry inputEntry = archive.CreateEntry("input.json");
		using (Stream inputStream = inputEntry.Open())
		using (StreamWriter writer = new(inputStream))
		{
			writer.Write(File.ReadAllText(inputJsonPath));
		}

		ZipArchiveEntry metaEntry = archive.CreateEntry("meta.json");
		using (Stream inputStream = metaEntry.Open())
		using (StreamWriter writer = new(inputStream))
		{
			writer.Write(File.ReadAllText(metaJsonPath));
		}

		Dictionary<string, string> indexToFile = [];

		string[] allFiles = Directory.GetFiles(projectPath, "*", SearchOption.AllDirectories);
		foreach (string file in allFiles)
		{
			// Skip files inside the .bvproject folder
			string relativeP = Path.GetRelativePath(projectPath, file).SanitizePath();
			if (relativeP.StartsWith(".bvproject/"))
				continue;

			if (file.EndsWith(MetaExtension))
			{
				// Store all file with meta

				string? id = ReadMetaId(file);
				if (string.IsNullOrEmpty(id))
					continue;

				string targetRelative = relativeP[..^MetaExtension.Length];
				if (!File.Exists(Path.Join(projectPath, targetRelative)))
					continue;

				indexToFile[id] = targetRelative;
			}
			else if (file.EndsWith(".bvxw") || file.EndsWith(".bvworld"))
			{
				// Store all world file
				indexToFile["world_" + relativeP] = relativeP;
			}
		}

		// List of files to process
		List<(string id, string linkedPath, string originPath)> filesToProcess = [];

		foreach ((string id, string linkedPath) in indexToFile)
		{
			string originPath = Path.GetFullPath(Path.Join(projectPath, linkedPath));
			BV.Print("Exporting ", linkedPath);

			if (!File.Exists(originPath))
			{
				BV.PrintErr(linkedPath, " doesn't exist");
				continue;
			}
			if (!PathUtils.IsPathInsideDirectory(originPath, projectPath))
			{
				BV.PrintErr(linkedPath, " is beyond project directory");
				continue;
			}

			filesToProcess.Add((id, linkedPath, originPath));
		}

		// Read all files in parallel
		ConcurrentDictionary<string, byte[]> fileContents = new();
		int totalFiles = filesToProcess.Count;
		int readCount = 0;

		ParallelOptions parallelOptions = new()
		{
			MaxDegreeOfParallelism = Math.Min(MaxParallelism, System.Environment.ProcessorCount),
		};

		await Parallel.ForEachAsync(
			filesToProcess,
			parallelOptions,
			async (fileInfo, ct) =>
			{
				var (id, linkedPath, originPath) = fileInfo;

				byte[] fileData = await File.ReadAllBytesAsync(originPath, ct);
				fileContents[linkedPath] = fileData;

				int current = Interlocked.Increment(ref readCount);
				progress?.Report(
					new LoadOverlayProgress
					{
						Status = $"Reading {linkedPath}",
						Current = current,
						Total = totalFiles,
					}
				);
			}
		);

		// Write to zip sequentially
		int processedCount = 0;
		foreach (var (id, linkedPath, originPath) in filesToProcess)
		{
			processedCount++;
			progress?.Report(
				new LoadOverlayProgress
				{
					Status = $"Packing {linkedPath}",
					Current = processedCount,
					Total = totalFiles,
				}
			);

			if (fileContents.TryGetValue(linkedPath, out byte[]? fileData))
			{
				ZipArchiveEntry entry = archive.CreateEntry(linkedPath);
				using Stream entryStream = entry.Open();
				entryStream.Write(fileData);
			}
		}

		// Pack index
		ZipArchiveEntry indexEntry = archive.CreateEntry("index.json");
		using Stream indexStream = indexEntry.Open();
		using StreamWriter indexWriter = new(indexStream);
		string indexJson = JsonSerializer.Serialize(
			indexToFile,
			ProjectJSONGenerationContext.Default.DictionaryStringString
		);
		indexWriter.Write(indexJson);
	}

	private static async Task PackModelToArchive(
		Instance model,
		ZipArchive archive,
		IProgress<LoadOverlayProgress>? progress = null
	)
	{
		progress?.Report(new() { Status = "Packing Model" });

		FileLinkAsset[] fileLinks = [.. model.Root.Assets.FileLinks.Values];

		Dictionary<string, string> indexToFile = [];

		// List files to be processed
		List<(string archivePath, byte[] contents)> filesToProcess = [];

		foreach (FileLinkAsset f in fileLinks)
		{
			bool hadUsed = false;
			foreach (NetworkedObject item in f.LinkedTo)
			{
				if (item == model || (item is Instance iI && iI.IsDescendantOf(model)))
				{
					hadUsed = true;
					break;
				}
			}
			if (!hadUsed)
				continue;

			// Read through the FileLink rather than directly from the project folder.
			// Imported prefabs use @temp paths, so direct project reads drop their
			// scripts when a model is re-published from a clean project.
			byte[]? contents = f.ReadFile();
			if (contents == null)
			{
				BV.PrintWarn("Skipping missing prefab file link: ", f.LinkedID);
				continue;
			}

			string extension = Path.GetExtension(f.LinkedPath ?? "script.luau");
			if (string.IsNullOrWhiteSpace(extension))
				extension = ".luau";
			string archivePath = $"embedded/{f.LinkedID.Replace(':', '_')}{extension}";
			indexToFile[f.LinkedID] = archivePath;
			filesToProcess.Add((archivePath, contents));
		}

		// Write to zip sequentially
		int writeIndex = 0;
		foreach (var (archivePath, contents) in filesToProcess)
		{
			writeIndex++;
			progress?.Report(
				new()
				{
					Status = $"Embedding {archivePath} ({writeIndex}/{filesToProcess.Count})",
					Current = writeIndex,
					Total = filesToProcess.Count,
				}
			);
			ZipArchiveEntry entry = archive.CreateEntry(archivePath);
			using Stream entryStream = entry.Open();
			await entryStream.WriteAsync(contents);
		}

		// Pack main model data
		byte[] modelData = PolyFormat.SaveCompressedModelAsByte(model);
		ZipArchiveEntry entryFile = archive.CreateEntry("model.bvmodel");
		using (Stream entryStream = entryFile.Open())
		{
			entryStream.Write(modelData);
		}

		// Pack index
		ZipArchiveEntry indexEntry = archive.CreateEntry("index.json");
		using Stream indexStream = indexEntry.Open();
		using StreamWriter indexWriter = new(indexStream);
		string indexJson = JsonSerializer.Serialize(
			indexToFile,
			ProjectJSONGenerationContext.Default.DictionaryStringString
		);
		indexWriter.Write(indexJson);
	}

	public static async Task PackProjectToFile(
		string projectPath,
		string filePath,
		IProgress<LoadOverlayProgress>? progress = null
	)
	{
		byte[] data = await PackProject(projectPath, progress);
		File.WriteAllBytes(filePath, data);
	}

	public static async Task PackModelToFile(Instance model, string filePath)
	{
		byte[] data = await PackModel(model);
		File.WriteAllBytes(filePath, data);
	}

	public static async Task<byte[]> PackAddon(
		Script script,
		AddonMetadata metadata,
		IProgress<LoadOverlayProgress>? progress = null
	)
	{
		using MemoryStream stream = new();
		using (ZipArchive archive = new(stream, ZipArchiveMode.Create, true))
		{
			await PackModelToArchive(script, archive, progress);

			// Add metadata
			ZipArchiveEntry metaEntry = archive.CreateEntry("addonmeta.json");
			using Stream metaStream = metaEntry.Open();
			using StreamWriter metaWriter = new(metaStream);
			string metaJson = JsonSerializer.Serialize(
				metadata,
				AddonJSONGenerationContext.Default.AddonMetadata
			);
			await metaWriter.WriteAsync(metaJson);
		}
		return stream.ToArray();
	}

	public static async Task PackAddonToFile(Script script, string filePath, AddonMetadata metadata)
	{
		byte[] data = await PackAddon(script, metadata);
		await File.WriteAllBytesAsync(filePath, data);
	}

	public static AddonData LoadAddonArchive(World root, byte[] data)
	{
		using MemoryStream stream = new(data);
		using ZipArchive archive = new(stream, ZipArchiveMode.Read);
		return LoadAddonFromArchive(root, archive);
	}

	public static AddonData LoadAddonFile(World root, string filePath)
	{
		using FileStream fs = File.OpenRead(filePath);
		using ZipArchive archive = new(fs, ZipArchiveMode.Read);
		return LoadAddonFromArchive(root, archive);
	}

	private static AddonData LoadAddonFromArchive(World root, ZipArchive archive)
	{
		ZipArchiveEntry metaEntry =
			archive.GetEntry("addonmeta.json")
			?? throw new InvalidDataException("addonmeta.json file missing");
		ModelData? modelData =
			ReadModelDataFromArchive(archive)
			?? throw new InvalidDataException("Invalid addon format");
		Instance? i = LoadPackedModelData(root, modelData.Value, root.CreatorContext, "@temp");

		// Detach model to allow reparenting
		i?.DetachModel();

		if (i is Script s)
		{
			using Stream metaStream = metaEntry.Open();
			using StreamReader metaReader = new(metaStream);
			string metaRaw = metaReader.ReadToEnd();
			AddonMetadata metadata = JsonSerializer.Deserialize(
				metaRaw,
				AddonJSONGenerationContext.Default.AddonMetadata
			);

			return new() { Metadata = metadata, EntryScript = s };
		}
		else
		{
			throw new InvalidDataException("Addon root is not a script");
		}
	}

	public struct AddonData
	{
		public AddonMetadata Metadata;
		public Script EntryScript;
	}
#endif

	public static CreatorProjectMetadata ReadProjectMetadata(string content)
	{
		return JsonSerializer.Deserialize(
			content,
			ProjectJSONGenerationContext.Default.CreatorProjectMetadata
		);
	}

	public static WorldData LoadPackedWorld(World root, byte[] data, string? entryPath = null)
	{
		using MemoryStream stream = new(data);
		using ZipArchive archive = new(stream, ZipArchiveMode.Read);
		return LoadPackedWorldFromArchive(root, archive, entryPath);
	}

	public static async Task<WorldData> LoadPackedWorldAsync(
		World root,
		byte[] data,
		string? entryPath = null
	)
	{
		Dictionary<string, byte[]> files = await Task.Run(() =>
		{
			using MemoryStream stream = new(data);
			using ZipArchive archive = new(stream, ZipArchiveMode.Read);
			Dictionary<string, byte[]> extracted = [];
			foreach (ZipArchiveEntry entry in archive.Entries)
			{
				if (entry.FullName.EndsWith('/'))
					continue;
				using Stream entryStream = entry.Open();
				using MemoryStream contents = new();
				entryStream.CopyTo(contents);
				extracted[entry.FullName.SanitizePath()] = contents.ToArray();
			}
			return extracted;
		});

		ClientExportRuntime.PreserveMountedFiles(root.IO.FileStructure, files);
		root.IO.FileStructure = files;
		ClientExportRuntime.LoadFrom(files);
		if (files.TryGetValue("index.json", out byte[]? indexBytes))
		{
			Dictionary<string, string>? indexToFile = JsonSerializer.Deserialize(
				System.Text.Encoding.UTF8.GetString(indexBytes),
				ProjectJSONGenerationContext.Default.DictionaryStringString
			);
			if (indexToFile != null)
			{
				root.IO.IndexToFile = indexToFile;
				root.IO.FileToIndex.Clear();
				foreach (KeyValuePair<string, string> item in indexToFile)
					root.IO.FileToIndex[item.Value] = item.Key;
			}
		}

		if (!files.TryGetValue("meta.json", out byte[]? metadataBytes))
			throw new InvalidDataException("Metadata not present");
		CreatorProjectMetadata metadata = ReadProjectMetadata(
			System.Text.Encoding.UTF8.GetString(metadataBytes)
		);
		if (root.WorldID == 0 && metadata.WorldId > 0)
			root.WorldID = metadata.WorldId;
		if (root.UniverseID == 0 && metadata.UniverseId > 0)
			root.UniverseID = metadata.UniverseId;
		if (files.TryGetValue("input.json", out byte[]? inputBytes))
			root.Input.MapData = InputMapData.LoadFromString(
				System.Text.Encoding.UTF8.GetString(inputBytes)
			);

		entryPath = (entryPath ?? metadata.MainWorld).SanitizePath();
		if (!files.TryGetValue(entryPath, out byte[]? entryBytes))
			throw new InvalidDataException($"Packed world entry '{entryPath}' is missing.");
		await PolyFormat.LoadWorldAsync(root, entryBytes);
		return new() { Metadata = metadata };
	}

	private static WorldData LoadPackedWorldFromArchive(
		World root,
		ZipArchive archive,
		string? entryPath = null
	)
	{
		CreatorProjectMetadata metadata;

		// Preload files
		Dictionary<string, byte[]> files = [];

		foreach (ZipArchiveEntry entry in archive.Entries)
		{
			if (entry.FullName.EndsWith('/'))
				continue; // Skip directories
			using Stream entryStream = entry.Open();
			using MemoryStream ms = new();
			entryStream.CopyTo(ms);

			byte[] content = ms.ToArray();
			string relativePath = entry.FullName.SanitizePath();

			files[relativePath] = content;
		}

		ClientExportRuntime.PreserveMountedFiles(root.IO.FileStructure, files);
		root.IO.FileStructure = files;
		ClientExportRuntime.LoadFrom(files);

		// Read index
		if (files.TryGetValue("index.json", out byte[]? indexBytes))
		{
			string indexDataRaw = System.Text.Encoding.UTF8.GetString(indexBytes);
			Dictionary<string, string>? indexToFile = JsonSerializer.Deserialize(
				indexDataRaw,
				ProjectJSONGenerationContext.Default.DictionaryStringString
			);

			if (indexToFile != null)
			{
				root.IO.IndexToFile = indexToFile;
				root.IO.FileToIndex.Clear();
				foreach (KeyValuePair<string, string> item in indexToFile)
				{
					root.IO.FileToIndex[item.Value] = item.Key;
				}
			}
		}

		// Read metadata
		if (files.TryGetValue("meta.json", out byte[]? metadataByte))
		{
			string metaDataRaw = System.Text.Encoding.UTF8.GetString(metadataByte);
			metadata = ReadProjectMetadata(metaDataRaw);
		}
		else
		{
			throw new Exception("Metadata not present");
		}

		if (root.WorldID == 0 && metadata.WorldId > 0)
			root.WorldID = metadata.WorldId;
		if (root.UniverseID == 0 && metadata.UniverseId > 0)
			root.UniverseID = metadata.UniverseId;

		// Load input
		if (files.TryGetValue("input.json", out byte[]? inputBytes))
		{
			string inputMapRaw = System.Text.Encoding.UTF8.GetString(inputBytes);
			root.Input.MapData = InputMapData.LoadFromString(inputMapRaw);
		}

		// Default to main
		entryPath = (entryPath ?? metadata.MainWorld).SanitizePath();

		// Load world
		if (files.TryGetValue(entryPath, out byte[]? entryBytes))
		{
			PolyFormat.LoadWorld(root, entryBytes);
		}
		else
		{
			throw new InvalidDataException($"Packed world entry '{entryPath}' is missing.");
		}

		return new() { Metadata = metadata };
	}

	public static void LoadPackedWorldFile(World root, string filePath, string? entryPath = null)
	{
		using FileStream fs = File.OpenRead(filePath);
		using ZipArchive archive = new(fs, ZipArchiveMode.Read);
		LoadPackedWorldFromArchive(root, archive, entryPath);
	}

	public static ModelData? ReadModelData(byte[] data)
	{
		using MemoryStream stream = new(data);
		using ZipArchive archive = new(stream, ZipArchiveMode.Read);
		return ReadModelDataFromArchive(archive);
	}

	private static ModelData? ReadModelDataFromArchive(ZipArchive archive)
	{
		ZipArchiveEntry? entryFile = archive.GetEntry("model.bvmodel");
		if (entryFile == null)
			return null;

		List<string> files =
		[
			.. archive
				.Entries.Where(e => !e.FullName.EndsWith('/'))
				.Select(e => e.FullName.SanitizePath()),
		];

		using Stream entryStream = entryFile.Open();
		using MemoryStream ms = new();
		entryStream.CopyTo(ms);
		byte[] entryByte = ms.ToArray();

		PolyFormat.PolyRootData rootData = PolyFormat.ReadRootDataBytes(entryByte);

		if (rootData.Objects.Length == 0)
			return null;

		string packedModelName = rootData.Objects[0].Name;

		Dictionary<string, byte[]> fileContents = [];
		foreach (ZipArchiveEntry entry in archive.Entries)
		{
			if (entry.FullName.EndsWith('/'))
				continue;

			using Stream stream = entry.Open();
			using MemoryStream memStream = new();
			stream.CopyTo(memStream);
			fileContents[entry.FullName.SanitizePath()] = memStream.ToArray();
		}

		return new()
		{
			ModelName = packedModelName,
			Files = [.. files],
			RootData = rootData,
			FileContents = fileContents,
		};
	}

	public static Instance? LoadPackedModel(
		World root,
		byte[] data,
		Instance? parent = null,
		string? baseAssetFolder = null
	)
	{
		ModelData? modelData = ReadModelData(data);

		if (modelData == null)
			return null;

		return LoadPackedModelData(root, modelData.Value, parent, baseAssetFolder);
	}

	public static Instance? LoadPackedModelData(
		World root,
		ModelData modelData,
		Instance? parent = null,
		string? baseAssetFolder = null
	)
	{
		baseAssetFolder ??= Globals.ToolboxFolderName;
		Dictionary<string, string> finalIndexToFile = [];

		if (modelData.FileContents != null)
		{
			var indexEntry = modelData.FileContents.FirstOrDefault(kvp => kvp.Key == "index.json");
			if (indexEntry.Value != null)
			{
				string indexDataRaw = System.Text.Encoding.UTF8.GetString(indexEntry.Value);
				Dictionary<string, string>? indexToFile = JsonSerializer.Deserialize(
					indexDataRaw,
					ProjectJSONGenerationContext.Default.DictionaryStringString
				);

				if (indexToFile != null)
				{
					foreach (KeyValuePair<string, string> item in indexToFile)
					{
						string originFilePath = item.Value;
						string writeToPath = Path.Join(
								baseAssetFolder,
								modelData.ModelName,
								originFilePath
							)
							.SanitizePath();
						string fileID = item.Key;

						if (
							modelData.FileContents.TryGetValue(
								originFilePath,
								out byte[]? fileContent
							)
						)
						{
							root.IO.WriteBytesToPath(writeToPath, fileContent);
							// The source is now part of this world/project. PolyFormat uses
							// this mapping to create a fresh FileLinkAsset for the imported
							// script or file, rather than retaining the publisher's path.
							finalIndexToFile[fileID] = writeToPath;
						}
						else
						{
							BV.PrintWarn(
								$"Packed model {modelData.ModelName} is missing embedded file {originFilePath}."
							);
						}
					}
				}
			}
		}

		return PolyFormat.LoadModelFromRootData(
			root,
			modelData.RootData,
			parent,
			subLoadContext: new() { IndexToFile = finalIndexToFile }
		);
	}

	public static Instance? LoadPackedModelFile(
		World root,
		string filePath,
		Instance? parent = null,
		string? baseAssetFolder = null
	)
	{
		return LoadPackedModel(root, File.ReadAllBytes(filePath), parent, baseAssetFolder);
	}

	public struct ModelData
	{
		public string ModelName;
		public string[] Files;
		public PolyFormat.PolyRootData RootData;
		public Dictionary<string, byte[]>? FileContents;
	}

	public struct WorldData
	{
		public CreatorProjectMetadata Metadata;
	}
}

public struct CreatorProjectMetadata()
{
	[JsonInclude]
	public long WorldId = 0;

	[JsonInclude]
	public long UniverseId = 0;

	[JsonInclude]
	public string ProjectName = "Project Name";

	[JsonInclude]
	public string MainWorld = "main.bvxw";

	[JsonInclude]
	public long? IconID;

	[JsonInclude]
	public string ThumbnailUrl = "";
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(CreatorProjectMetadata))]
internal partial class ProjectJSONGenerationContext : JsonSerializerContext { }
