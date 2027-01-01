// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using BrickVerse.Creator.Utils;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Datamodel.Services;
using BrickVerse.Formats;
using BrickVerse.Scripting;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;
using static BrickVerse.Creator.Managers.ProjectManager;
using Script = BrickVerse.Datamodel.Script;

namespace BrickVerse.Creator.Managers;

public static class ProjectManager
{
	private const string RecentsPath = "user://creator/recents";
	private const string ProjectTemplatesPath = "res://modules/creator/world-templates/";
	private const string GitIgnoreContent = "# BrickVerse specific ignores\n.bvproject/\n";

	public static async Task<RecentData[]> GetRecents(bool loadData = true, bool refreshRemote = true)
	{
		string recentsPath = ProjectSettings.GlobalizePath(RecentsPath);
		if (File.Exists(recentsPath))
		{
			string raw = File.ReadAllText(recentsPath);
			RecentData[] data =
				JsonSerializer.Deserialize(
					raw,
					RecentsFileGenerationContext.Default.RecentDataArray
				) ?? [];
			bool migrated = false;
			for (int index = 0; index < data.Length; index++)
			{
				RecentData normalized = NormalizeRecent(data[index]);
				migrated |=
					normalized.FolderPath != data[index].FolderPath
					|| normalized.LastWorldPath != data[index].LastWorldPath;
				data[index] = normalized;
			}
			if (migrated)
				File.WriteAllText(
					recentsPath,
					JsonSerializer.Serialize(
						data,
						RecentsFileGenerationContext.Default.RecentDataArray
					)
				);

			List<RecentData> finalData = [];
			List<Task<RecentData?>> tasks = [];

			foreach (RecentData r in data)
			{
				if (!Directory.Exists(r.FolderPath))
					continue;

				if (loadData)
				{
					string projectMetaFile = Path.GetFullPath(
						Path.Join(r.FolderPath, Globals.ProjectMetaFileName)
					);
					if (!File.Exists(projectMetaFile))
						continue;

					tasks.Add(LoadRecentProject(r, refreshRemote));
				}
				else
				{
					finalData.Add(r);
				}
			}

			if (tasks.Count > 0)
			{
				RecentData?[] loaded = await Task.WhenAll(tasks);
				finalData.AddRange(loaded.Where(x => x.HasValue).Select(x => x!.Value));
			}

			return [.. finalData.OrderByDescending(x => x.LastOpened)];
		}
		else
		{
			return [];
		}
	}

	private const string FoldersConfig = "user://creator/project-folders.cfg";

	public static void AddProjectFolder(string path)
	{
		var config = new ConfigFile();
		config.Load(FoldersConfig);
		var roots = config.GetValue("projects", "folders", Array.Empty<string>()).AsStringArray();
		config.SetValue("projects", "folders", roots.Append(path).Distinct().ToArray());
		Directory.CreateDirectory(ProjectSettings.GlobalizePath("user://creator"));
		if (config.Save(FoldersConfig) != Error.Ok)
			CreatorService.Interface.PopupAlert("Could not save the project folder.");
	}

	public static async Task<RecentData[]> GetLocalProjects(RecentData[] recents)
	{
		var known = recents.Select(x => x.FolderPath).ToHashSet(
			OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal
		);
		var config = new ConfigFile();
		config.Load(FoldersConfig);
		var roots = config.GetValue("projects", "folders", Array.Empty<string>()).AsStringArray()
			.Prepend(CreatorService.DefaultProjectsAbsolutePath).Distinct();
		var projects = new List<RecentData>(recents);
		foreach (string root in roots.Where(Directory.Exists))
		foreach (string folder in Directory.EnumerateDirectories(root).Prepend(root))
		{
			if (!known.Add(folder) || !File.Exists(Path.Join(folder, Globals.ProjectMetaFileName)))
				continue;
			var project = await LoadRecentProject(new RecentData { FolderPath = folder }, false);
			if (project.HasValue)
				projects.Add(project.Value);
		}
		return projects.ToArray();
	}

	private static async Task<RecentData?> LoadRecentProject(RecentData recent, bool refresh = true)
	{
		string projectMetaFile = Path.GetFullPath(
			Path.Join(recent.FolderPath, Globals.ProjectMetaFileName)
		);
		try
		{
			string projectTxt = await File.ReadAllTextAsync(projectMetaFile);
			CreatorProjectMetadata metadata = JsonSerializer.Deserialize(
				projectTxt,
				ProjectJSONGenerationContext.Default.CreatorProjectMetadata
			);
			if (refresh)
				metadata = await RefreshRemoteMetadata(metadata, projectMetaFile);
			return new RecentData
			{
				WorldId = metadata.WorldId,
				UniverseId = metadata.UniverseId,
				PlaceName = metadata.ProjectName,
				IconID = metadata.IconID,
				ThumbnailUrl = metadata.ThumbnailUrl,
				FolderPath = recent.FolderPath,
				LastOpened = recent.LastOpened,
				LastWorldPath = recent.LastWorldPath,
			};
		}
		catch (Exception ex)
		{
			BV.PrintWarn($"Could not refresh recent project '{recent.FolderPath}': {ex.Message}");
			return null;
		}
	}

	public static async Task<CreatorProjectMetadata> RefreshRemoteMetadata(
		CreatorProjectMetadata metadata,
		string? metadataPath = null
	)
	{
		if (metadata.UniverseId <= 0 || !CreatorAPI.IsUserAuthenticated)
			return metadata;

		try
		{
			using JsonDocument response = await CreatorAPI.GetAuthenticatedJson(
				$"/v3/universe/{metadata.UniverseId}"
			);
			if (response.RootElement.TryGetProperty("universe", out JsonElement universe))
			{
				if (
					universe.TryGetProperty("name", out JsonElement universeName)
					&& universeName.ValueKind == JsonValueKind.String
					&& !string.IsNullOrWhiteSpace(universeName.GetString())
				)
					metadata.ProjectName = universeName.GetString()!;

				if (
					universe.TryGetProperty("worlds", out JsonElement worlds)
					&& worlds.ValueKind == JsonValueKind.Array
				)
				{
					JsonElement? primary = null;
					foreach (JsonElement world in worlds.EnumerateArray())
					{
						if (
							world.TryGetProperty("isRootWorld", out JsonElement root)
							&& root.ValueKind == JsonValueKind.True
						)
						{
							primary = world;
							break;
						}
					}
					if (
						primary.HasValue
						&& primary.Value.TryGetProperty("id", out JsonElement id)
						&& long.TryParse(id.ToString(), out long worldId)
					)
						metadata.WorldId = worldId;
				}
			}

			using JsonDocument thumbnails = await BVAPI.GetJson(
				$"/v3/universe/{metadata.UniverseId}/thumbnails"
			);
			if (
				thumbnails.RootElement.TryGetProperty("thumbnails", out JsonElement items)
				&& items.ValueKind == JsonValueKind.Array
			)
			{
				JsonElement? selected = null;
				foreach (JsonElement item in items.EnumerateArray())
				{
					if (
						!item.TryGetProperty("type", out JsonElement type)
						|| type.GetString() != "IMAGE"
					)
						continue;
					selected ??= item;
					if (
						item.TryGetProperty("primary", out JsonElement primary)
						&& primary.ValueKind == JsonValueKind.True
					)
					{
						selected = item;
						break;
					}
				}
				if (selected.HasValue)
				{
					if (
						selected.Value.TryGetProperty("thumbnailId", out JsonElement thumbnailId)
						&& long.TryParse(thumbnailId.ToString(), out long iconId)
					)
						metadata.IconID = iconId;
					if (
						selected.Value.TryGetProperty("url", out JsonElement url)
						&& url.ValueKind == JsonValueKind.String
					)
						metadata.ThumbnailUrl = url.GetString() ?? "";
				}
				else
				{
					metadata.IconID = null;
					metadata.ThumbnailUrl = "";
				}
			}

			if (!string.IsNullOrWhiteSpace(metadataPath))
				await File.WriteAllTextAsync(
					metadataPath,
					JsonSerializer.Serialize(
						metadata,
						ProjectJSONGenerationContext.Default.CreatorProjectMetadata
					)
				);
		}
		catch (Exception ex)
		{
			// Offline Creator startup should continue using the last cached metadata.
			BV.PrintWarn($"Could not update project metadata from the API: {ex.Message}");
		}
		return metadata;
	}

	public static async Task AddToRecents(string folderPath, string? worldPath = null)
	{
		folderPath = CanonicalProjectFolder(folderPath);
		string recentsPath = ProjectSettings.GlobalizePath(RecentsPath);
		List<RecentData> existing = [.. await GetRecents(false)];

		existing.RemoveAll(x => x.FolderPath == folderPath);

		existing.Add(
			new()
			{
				FolderPath = folderPath,
				LastOpened = DateTime.Now,
				LastWorldPath =
					string.IsNullOrWhiteSpace(worldPath) ? ""
					: Path.IsPathRooted(worldPath)
						? Path.GetRelativePath(folderPath, worldPath).SanitizePath()
					: worldPath.SanitizePath().TrimStart('/'),
			}
		);

		File.WriteAllText(
			recentsPath,
			JsonSerializer.Serialize(
				[.. existing],
				RecentsFileGenerationContext.Default.RecentDataArray
			)
		);
	}

	private static RecentData NormalizeRecent(RecentData recent)
	{
		string canonical = CanonicalProjectFolder(recent.FolderPath);
		string lastWorld = (recent.LastWorldPath ?? "").SanitizePath().TrimStart('/');
		if (
			lastWorld.Equals(".bvproject", StringComparison.OrdinalIgnoreCase)
			|| lastWorld.StartsWith(".bvproject/", StringComparison.OrdinalIgnoreCase)
		)
			lastWorld = "";
		recent.FolderPath = canonical;
		recent.LastWorldPath = lastWorld;
		return recent;
	}

	private static string CanonicalProjectFolder(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
			return path;
		string full = Path.GetFullPath(path);
		if (File.Exists(full))
			full = Path.GetDirectoryName(full)!;
		string marker = Path.DirectorySeparatorChar + ".bvproject" + Path.DirectorySeparatorChar;
		int internalIndex = full.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
		if (internalIndex >= 0)
		{
			string owner = full[..internalIndex];
			if (File.Exists(Path.Combine(owner, Globals.ProjectMetaFileName)))
				return owner.SanitizePath();
		}
		for (DirectoryInfo? directory = new(full); directory != null; directory = directory.Parent)
			if (File.Exists(Path.Combine(directory.FullName, Globals.ProjectMetaFileName)))
				return directory.FullName.SanitizePath();
		return full.SanitizePath();
	}

	public static async Task RemoveFromRecents(string folderPath)
	{
		string recentsPath = ProjectSettings.GlobalizePath(RecentsPath);
		List<RecentData> existing = [.. await GetRecents(false)];

		existing.RemoveAll(x => x.FolderPath == folderPath);
		File.WriteAllText(
			recentsPath,
			JsonSerializer.Serialize(
				[.. existing],
				RecentsFileGenerationContext.Default.RecentDataArray
			)
		);
	}

	public static async Task NewProject(
		string destFolder,
		CreatorProjectMetadata metadata,
		bool createFromTemplate = false
	)
	{
		string projectMainPlacePath = Path.GetFullPath(Path.Join(destFolder, metadata.MainWorld));
		string projectMetaPath = Path.GetFullPath(
			Path.Join(destFolder, Globals.ProjectMetaFileName)
		);
		string projectGitIgnore = Path.GetFullPath(Path.Join(destFolder, ".gitignore"));
		string scriptsPath = Path.GetFullPath(Path.Join(destFolder, "scripts"));
		string serverPath = Path.GetFullPath(Path.Join(scriptsPath, "server"));
		string clientPath = Path.GetFullPath(Path.Join(scriptsPath, "client"));
		string modulePath = Path.GetFullPath(Path.Join(scriptsPath, "modules"));

		CreatorService.Interface.LoadOverlay?.SetTitle("Creating new project");
		CreatorService.Interface.LoadOverlay?.SetStatus("Creating...");
		CreatorService.Interface.LoadOverlay?.Show();

		File.WriteAllText(
			projectMetaPath,
			JsonSerializer.Serialize(
				metadata,
				ProjectJSONGenerationContext.Default.CreatorProjectMetadata
			)
		);
		File.WriteAllText(projectGitIgnore, GitIgnoreContent);
		if (!createFromTemplate)
		{
			File.WriteAllBytes(projectMainPlacePath, []);
		}

		if (!Directory.Exists(scriptsPath))
		{
			Directory.CreateDirectory(scriptsPath);
		}
		if (!Directory.Exists(serverPath))
		{
			Directory.CreateDirectory(serverPath);
		}
		if (!Directory.Exists(clientPath))
		{
			Directory.CreateDirectory(clientPath);
		}
		if (!Directory.Exists(modulePath))
		{
			Directory.CreateDirectory(modulePath);
		}

		CreatorService.Interface.LoadOverlay?.SetStatus("Opening Project...");
		await CreatorService.Singleton.CreateNewSession(projectMetaPath);
		CreatorService.Interface.LoadOverlay?.Hide();
	}

	public static async Task NewProjectFromTemplate(
		string destFolder,
		string templateFolderPath,
		CreatorProjectMetadata metadata
	)
	{
		if (!Directory.Exists(destFolder))
		{
			Directory.CreateDirectory(destFolder);
		}
		using DirAccess dir =
			DirAccess.Open(templateFolderPath)
			?? throw new DirectoryNotFoundException(
				$"Template folder not found: {templateFolderPath}"
			);

		CopyResourceDirRecursive(templateFolderPath, destFolder);
		await NewProject(
			destFolder,
			new() { MainWorld = "main.bvxw", ProjectName = metadata.ProjectName },
			true
		);
	}

	private static void CopyResourceDirRecursive(string sourceDir, string destDir)
	{
		using DirAccess dir = DirAccess.Open(sourceDir);
		if (dir == null)
			return;

		dir.ListDirBegin();
		string fileName = dir.GetNext();

		while (fileName != "")
		{
			if (fileName == "." || fileName == "..")
			{
				fileName = dir.GetNext();
				continue;
			}

			string sourcePath = $"{sourceDir}/{fileName}";
			string destPath = Path.Combine(destDir, fileName);

			if (dir.CurrentIsDir())
			{
				// Create subdirectory and recurse
				Directory.CreateDirectory(destPath);
				CopyResourceDirRecursive(sourcePath, destPath);
			}
			else
			{
				string extension = sourcePath.GetExtension();

				// Ignore template files
				if (extension == "import" || extension == "png" || extension == "json")
				{
					fileName = dir.GetNext();
					continue;
				}

				// Copy file
				byte[] fileData = Godot.FileAccess.GetFileAsBytes(sourcePath);
				File.WriteAllBytes(destPath, fileData);
			}

			fileName = dir.GetNext();
		}

		dir.ListDirEnd();
	}

	public static async Task ImportLegacyWorld(
		string placePath,
		string destFolder,
		CreatorProjectMetadata metadata
	)
	{
		Stopwatch sw = new();
		sw.Start();
		destFolder = Path.GetFullPath(destFolder);

		string projectMainWorldPath = Path.GetFullPath(Path.Join(destFolder, metadata.MainWorld));
		string projectMetaPath = Path.GetFullPath(
			Path.Join(destFolder, Globals.ProjectMetaFileName)
		);
		string scriptsPath = Path.GetFullPath(Path.Join(destFolder, "scripts"));
		string serverPath = Path.GetFullPath(Path.Join(scriptsPath, "server"));
		string clientPath = Path.GetFullPath(Path.Join(scriptsPath, "client"));
		string modulePath = Path.GetFullPath(Path.Join(scriptsPath, "modules"));

		CreatorService.Interface.LoadOverlay?.SetTitle("Importing Legacy World...");
		CreatorService.Interface.LoadOverlay?.SetStatus("Loading legacy world...");
		CreatorService.Interface.LoadOverlay?.Show();

		File.WriteAllText(
			projectMetaPath,
			JsonSerializer.Serialize(
				metadata,
				ProjectJSONGenerationContext.Default.CreatorProjectMetadata
			)
		);

		if (!Directory.Exists(scriptsPath))
		{
			Directory.CreateDirectory(scriptsPath);
		}
		if (!Directory.Exists(serverPath))
		{
			Directory.CreateDirectory(serverPath);
		}
		if (!Directory.Exists(clientPath))
		{
			Directory.CreateDirectory(clientPath);
		}
		if (!Directory.Exists(modulePath))
		{
			Directory.CreateDirectory(modulePath);
		}

		World3D world3D = new();

		SubViewport tempViewport = new()
		{
			RenderTargetClearMode = SubViewport.ClearMode.Never,
			RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
			World3D = world3D,
		};

		World root = Globals.LoadInstance<World>();
		root.SessionType = World.SessionTypeEnum.Creator;
		root.World3D = world3D;

		NetworkService netService = new();
		netService.Attach(root);

		netService.NetworkMode = NetworkService.NetworkModeEnum.Creator;
		netService.IsServer = true;

		CreatorService.Singleton.AddChild(tempViewport);
		tempViewport.AddChild(root.GDNode);

		root.Root = root;
		root.InitEntry();
		root.Setup();

		await XmlFormat.LoadFile(root, placePath);

		Dictionary<string, string> addedScripts = [];
		Dictionary<string, int> nameCounters = [];
		Dictionary<string, string> sourceToPath = [];

		Dictionary<string, string> indexToFile = [];

		List<Script> scripts = [];

		foreach (Instance item in root.GetDescendants())
		{
			if (item is Script s)
			{
				scripts.Add(s);
			}
		}

		CreatorService.Interface.LoadOverlay?.SetMaxProgress(scripts.Count);

		int i = 0;

		foreach (Script s in scripts)
		{
			string targetFolder;
			ScriptTypeKind scriptType;
			string baseName = s.Name;
			if (s is ServerScript)
			{
				targetFolder = serverPath;
				scriptType = ScriptTypeKind.Server;
			}
			else if (s is ClientScript)
			{
				targetFolder = clientPath;
				scriptType = ScriptTypeKind.Client;
			}
			else
			{
				targetFolder = modulePath;
				scriptType = ScriptTypeKind.Module;
			}
			string targetName = ScriptLanguageRegistry.CreateFileName(
				baseName,
				scriptType,
				s.ChosenLanguage
			);

			// Check if this source already exists
			if (sourceToPath.TryGetValue(s.Source, out string? existingPath))
			{
				// Reuse the existing file path
				s.LinkedScript = root.Assets.GetFileLinkByPath(existingPath);
				i++;
				continue;
			}

			string fullKey = $"{targetFolder}:{targetName}";
			if (addedScripts.ContainsKey(fullKey))
			{
				if (!nameCounters.TryGetValue(fullKey, out int value))
				{
					value = 1;
					nameCounters[fullKey] = value;
				}
				nameCounters[fullKey] = ++value;
				targetName = ScriptLanguageRegistry.CreateFileName(
					$"{baseName}{nameCounters[fullKey]}",
					scriptType,
					s.ChosenLanguage
				);
			}
			string targetFile = Path.GetFullPath(Path.Join(targetFolder, targetName));

			string relativeScriptPath = Path.GetRelativePath(destFolder, targetFile).SanitizePath();

			CreatorService.Interface.LoadOverlay?.SetStatus($"Importing {targetName}");
			CreatorService.Interface.LoadOverlay?.SetProgress(i);

			File.WriteAllText(targetFile, s.Source);

			// Path Mapping
			sourceToPath[s.Source] = relativeScriptPath;

			s.LinkedScript = root.Assets.GetFileLinkByPath(relativeScriptPath);
			addedScripts[fullKey] = targetFile;

			indexToFile[s.LinkedScript.LinkedID] = relativeScriptPath;

			i++;
		}

		CreatorService.Interface.LoadOverlay?.SetStatus("Saving index...");
		foreach ((string id, string relativePath) in indexToFile)
		{
			string absolutePath = Path.GetFullPath(Path.Join(destFolder, relativePath));
			string metaPath = absolutePath + PackedFormat.MetaExtension;
			PackedFormat.WriteMetaId(metaPath, id);
		}

		CreatorService.Interface.LoadOverlay?.SetStatus("Saving world...");
		PolyFormat.SaveWorldToFile(root, projectMainWorldPath);

		root.ForceDelete();

		tempViewport.QueueFree();

		CreatorService.Interface.LoadOverlay?.Hide();
		await CreatorService.Singleton.CreateNewSession(projectMetaPath);
		BV.Print("Legacy conversion took ", sw.ElapsedMilliseconds, "ms");
	}

	public static async Task InitializeGit(string projPath)
	{
		await RunGitCommand(projPath, "init");
		await RunGitCommand(projPath, "add .");
		await RunGitCommand(projPath, "commit -m \"Initial commit\"");
	}

	private static async Task RunGitCommand(string workingDirectory, string arguments)
	{
		Process p = new();
		p.StartInfo.FileName = "git";
		p.StartInfo.Arguments = arguments;
		p.StartInfo.UseShellExecute = true;
		p.StartInfo.WorkingDirectory = workingDirectory;
		p.StartInfo.WindowStyle = ProcessWindowStyle.Hidden;
		p.Start();
		await p.WaitForExitAsync();
	}

	public static string[] GetProjectTemplatePaths()
	{
		List<string> p = [];
		foreach (string item in DirAccess.GetDirectoriesAt(ProjectTemplatesPath))
		{
			p.Add(ProjectTemplatesPath.PathJoin(item));
		}
		return [.. p];
	}

	public struct RecentData
	{
		[JsonInclude]
		public string FolderPath;

		[JsonInclude]
		public DateTime LastOpened;

		[JsonInclude]
		public string LastWorldPath;

		[JsonIgnore]
		public string PlaceName;

		[JsonIgnore]
		public long? IconID;

		[JsonIgnore]
		public long UniverseId;

		[JsonIgnore]
		public string ThumbnailUrl;

		[JsonIgnore]
		public long? WorldId;
	}

	public struct TemplateProjectJSON
	{
		public string Name { get; set; }
		public string Description { get; set; }
	}
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(RecentData))]
[JsonSerializable(typeof(RecentData[]))]
[JsonSerializable(typeof(DateTime))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long?))]
internal partial class RecentsFileGenerationContext : JsonSerializerContext { }

[JsonSerializable(typeof(TemplateProjectJSON))]
[JsonSerializable(typeof(string))]
internal partial class TemplateProjectJSONGenerationContext : JsonSerializerContext { }
