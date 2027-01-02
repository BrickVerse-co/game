// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BrickVerse.Client;
using BrickVerse.Creator.LSP;
using BrickVerse.Creator.Managers;
using BrickVerse.Creator.Settings;
using BrickVerse.Creator.UI;
using BrickVerse.Creator.UI.Splashes;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Datamodel.Data;
using BrickVerse.Datamodel.Resources;
using BrickVerse.Datamodel.Services;
using BrickVerse.DocsGen;
using BrickVerse.Formats;
using BrickVerse.Scripting;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;
using Script = BrickVerse.Datamodel.Script;

namespace BrickVerse.Creator;

public partial class CreatorSession : Node, IDisposable
{
	private const string LuauRCContent =
		@"{
	""languageMode"": ""nocheck""
}";
	private const string VSCodeSetupContent =
		@"{
	""luau-lsp.platform.type"": ""standard"",
	""luau-lsp.types.definitionFiles"": {
		""@bvproject"": ""./.bvproject/luau/def.d.luau"",
    },
	""files.exclude"": {
		""**/*.meta"": true
    }
}";

	private static int _worldSessionCounter = 0;

	private Godot.Timer _backupTimer = null!;
	private bool _vscodeFileWritten = false;
	private bool _fileScanQueued = false;
	private bool _backupInProgress;

	private bool _cleanupQueued = false;
	private bool _disposed = false;

	public string ProjectFolderPath = "";
	public string ProjectFilePath = "";
	public string OldIndexFilePath = "";
	public string InputMapFilePath = "";
	public string BVProjectFolderPath = "";

	public CreatorProjectMetadata Metadata;
	public InputMapData InputMap = new();

	public FileBrowserTab FileBrowserTab = null!;
	public List<World> OpenedWorlds = [];

	// Index ID - Path
	public Dictionary<string, string> IndexToFile = [];

	public readonly Dictionary<string, string> FileToIndex = [];
	public readonly Dictionary<string, World> WorldPathToRoot = [];
	public readonly Dictionary<string, World> PrefabPathToRoot = [];

	public LuaCompletionService? LuaCompletion;

	public async Task Init()
	{
		string projectData = await File.ReadAllTextAsync(ProjectFilePath);

		// Migrate main place to main world
		string migratedProjectData = projectData.Replace("\"MainPlace\":", "\"MainWorld\":");
		if (migratedProjectData != projectData)
		{
			projectData = migratedProjectData;
			File.WriteAllText(ProjectFilePath, projectData);
		}

		Metadata = PackedFormat.ReadProjectMetadata(projectData);
		Metadata = await ProjectManager.RefreshRemoteMetadata(Metadata, ProjectFilePath);
		OldIndexFilePath = Path.GetFullPath(ProjectFolderPath.PathJoin(Globals.ProjectIndexName));
		InputMapFilePath = Path.GetFullPath(
			ProjectFolderPath.PathJoin(Globals.ProjectInputMapName)
		);
		BVProjectFolderPath = Path.GetFullPath(ProjectFolderPath.PathJoin(".bvproject"));
		ReconcileProjectMetadata();
		FileBrowserTab = FileBrowser.Singleton.Insert(this);

		await SetupFolders();
		RescanFolder();

		await Task.WhenAll(
			Task.Run(SetupLuaDocs),
			Task.Run(() => ScriptIdeSupportGenerator.Generate(ProjectFolderPath))
		);
		ReadInputMap();

		_backupTimer = new();
		_backupTimer.Timeout += BackupTimeout;
		Globals.Singleton.AddChild(_backupTimer);
		StartBackupTimer();
		StartLuauLSP();
	}

	private void ReconcileProjectMetadata()
	{
		bool changed = false;

		if (Metadata.WorldId < 0)
		{
			Metadata.WorldId = 0;
			changed = true;
		}
		if (Metadata.UniverseId < 0)
		{
			Metadata.UniverseId = 0;
			changed = true;
		}

		if (string.IsNullOrWhiteSpace(Metadata.ProjectName))
		{
			Metadata.ProjectName = new DirectoryInfo(ProjectFolderPath).Name;
			changed = true;
		}

		string mainWorld = string.IsNullOrWhiteSpace(Metadata.MainWorld)
			? "main.bvxw"
			: Metadata.MainWorld.SanitizePath();
		string mainWorldPath = GlobalizePath(mainWorld);

		if (!File.Exists(mainWorldPath))
		{
			string[] candidates = Directory
				.EnumerateFiles(ProjectFolderPath, "*", SearchOption.AllDirectories)
				.Where(path =>
					!path.StartsWith(BVProjectFolderPath, StringComparison.OrdinalIgnoreCase)
					&& (
						path.EndsWith(".bvxw", StringComparison.OrdinalIgnoreCase)
						|| path.EndsWith(".bvworld", StringComparison.OrdinalIgnoreCase)
					)
				)
				.OrderByDescending(path =>
					Path.GetFileName(path).Equals("main.bvxw", StringComparison.OrdinalIgnoreCase)
				)
				.ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
				.ToArray();

			if (candidates.Length == 0)
			{
				throw new FileNotFoundException(
					$"Project main world '{mainWorld}' is missing and no world files could be recovered.",
					mainWorldPath
				);
			}

			mainWorld = Path.GetRelativePath(ProjectFolderPath, candidates[0]).SanitizePath();
			BV.PrintWarn($"Project main world was missing; recovered '{mainWorld}'.");
			changed = true;
		}

		if (Metadata.MainWorld != mainWorld)
		{
			Metadata.MainWorld = mainWorld;
			changed = true;
		}

		if (changed)
		{
			SaveMetadataFile();
		}
	}

	public override void _Process(double delta)
	{
		if (_fileScanQueued)
		{
			_fileScanQueued = false;
			RescanFolder();
		}
		base._Process(delta);
	}

	private async void StartLuauLSP()
	{
		try
		{
			//BV.Print("Starting Luau LSP...");
			LuaCompletion = new(this);
			await LuaCompletion.InitAsync();
		}
		catch (Exception ex)
		{
			if (ex is not OperationCanceledException || !_disposed)
				BV.PrintErr(ex);
			LuaCompletion = null;
		}
	}

	private void MigrateIndexFile()
	{
		if (!File.Exists(OldIndexFilePath))
			return;

		BV.Print("Migrating index.json to .meta files...");

		string raw = File.ReadAllText(OldIndexFilePath);
		Dictionary<string, string> legacyIndex;

		try
		{
			legacyIndex =
				JsonSerializer.Deserialize(
					raw,
					ProjectJSONGenerationContext.Default.DictionaryStringString
				) ?? [];
		}
		catch (Exception ex)
		{
			BV.PrintErr("-> Failed to read legacy index.json: ", ex);
			return;
		}

		foreach ((string id, string relativePath) in legacyIndex)
		{
			string absolutePath = Path.GetFullPath(Path.Join(ProjectFolderPath, relativePath));

			if (!File.Exists(absolutePath))
			{
				BV.Print($"-> Skipping missing: {relativePath}");
				continue;
			}

			string metaPath = PackedFormat.GetMetaPath(absolutePath);

			if (File.Exists(metaPath))
			{
				BV.Print($"-> Skipping already migrated file: {relativePath}");
				continue;
			}

			BV.Print($"-> Writing .meta for: {relativePath}");
			PackedFormat.WriteMetaId(metaPath, id);
		}

		string archivePath = OldIndexFilePath + ".old";
		File.Move(OldIndexFilePath, archivePath);
		BV.Print("Migration complete.");
	}

	private async Task SetupFolders()
	{
		await Task.Run(() =>
		{
			// File maintenance is independent of Godot state and can run without
			// blocking animation/input on the Creator thread.
			string addonTemp = Path.GetFullPath(BVProjectFolderPath.PathJoin("addon-temp"));
			if (Directory.Exists(addonTemp))
				Directory.Delete(addonTemp, true);
			if (!Directory.Exists(BVProjectFolderPath))
				Directory.CreateDirectory(BVProjectFolderPath);
			MigrateIndexFile();
		});
	}

	private void SetupLuaDocs()
	{
		const string definitionSchemaVersion = "8";
		string expectedDefinitionVersion = $"{Globals.AppVersion}:luau-{definitionSchemaVersion}";
		string luauRcPath = ProjectFolderPath.PathJoin(".luaurc");
		string luauPath = BVProjectFolderPath.PathJoin("luau");
		if (!Directory.Exists(luauPath))
		{
			Directory.CreateDirectory(luauPath);
		}

		string versionPath = BVProjectFolderPath.PathJoin("version");

		if (!File.Exists(versionPath))
		{
			//BV.Print("Writing version...");
			File.WriteAllText(versionPath, "");
		}

		//BV.Print("Reading version...");
		string versionData = File.ReadAllText(versionPath);

		string definitionPath = luauPath.PathJoin("def.d.luau");
		string definitions = File.Exists(definitionPath) ? File.ReadAllText(definitionPath) : "";
		bool definitionsAreComplete =
	File.Exists(definitionPath)
	&& definitions.Split('\n')
		.Any(static line => line.Trim() == "declare world: World")
	&& definitions.Split('\n')
		.Any(static line => line.Trim() == "declare game: World")
	&& definitions.Split('\n')
		.Any(static line => line.Trim() == "declare script: Script")
	&& definitions.Contains("declare function print(", StringComparison.Ordinal)
	&& LuaDefinitionGenerator.ContainsAllEnums(definitions);

		if (
			versionData != expectedDefinitionVersion
			|| !definitionsAreComplete
			|| Globals.IsInGDEditor
		)
		{
			//BV.Print("Generating doc...");
			LuaDefinitionGenerator.GenerateDocFiles(luauPath);

			//BV.Print("Writing doc...");
			File.WriteAllText(versionPath, expectedDefinitionVersion);
			File.WriteAllText(luauRcPath, LuauRCContent);
		}
	}

	public void Save()
	{
		SaveInputMap();
		SaveFileIndex();
	}

	private void StartBackupTimer()
	{
		float backupInterval = CreatorSettingsService.Instance.Get<float>(
			CreatorSettingKeys.Backup.BackupInterval
		);
		_backupTimer.Start(backupInterval * 60f);
	}

	private async void BackupTimeout()
	{
		await SaveBackup();
		StartBackupTimer();
	}

	public World OpenWorld(
		string filePath,
		World? worldOverride = null,
		bool migrateCoords = false
	) =>
		OpenWorldCore(filePath, worldOverride, migrateCoords, asynchronous: false)
			.GetAwaiter()
			.GetResult();

	public Task<World> OpenWorldAsync(
		string filePath,
		World? worldOverride = null,
		bool migrateCoords = false,
		Action<string>? reportStatus = null,
		Action<string>? reportDetail = null
	) =>
		OpenWorldCore(
			filePath,
			worldOverride,
			migrateCoords,
			asynchronous: true,
			reportStatus,
			reportDetail
		);

	public World OpenPrefab(string filePath)
	{
		filePath = filePath.SanitizePath();
		if (PrefabPathToRoot.TryGetValue(filePath, out World? existing))
		{
			Tabs.Singleton.FocusWorld(existing);
			return existing;
		}

		string absolutePath = GlobalizePath(filePath);
		if (!File.Exists(absolutePath))
			throw new FileNotFoundException("Model file not found", absolutePath);

		World root = Globals.LoadInstance<World>();
		root.SessionType = World.SessionTypeEnum.Creator;
		root.WorldSessionID = ++_worldSessionCounter;
		root.LinkedSession = this;
		root.PrefabFilePath = filePath;

		NetworkService network = new();
		network.Attach(root);
		network.NetworkParent = root;
		network.NetworkMode = NetworkService.NetworkModeEnum.Creator;
		network.IsServer = true;

		DatamodelBridge bridge = new();
		root.InitEntry();
		root.GDNode.AddChild(bridge, true, Node.InternalMode.Back);
		Tabs.Singleton.Insert(
			new Tabs.GameTab { World = root, Title = $"{Path.GetFileName(filePath)} — Prefab" }
		);
		OpenedWorlds.Add(root);
		PrefabPathToRoot[filePath] = root;

		void Deleted()
		{
			root.Deleted -= Deleted;
			OpenedWorlds.Remove(root);
			PrefabPathToRoot.Remove(filePath);
			bridge.QueueFree();
			AddonsManager.UnregisterRoot(root);
			if (OpenedWorlds.Count == 0)
				QueueDispose();
		}
		root.Deleted += Deleted;

		bridge.Attach(root);
		root.Root = root;
		root.Setup();
		SyncFileIndex();
		root.IO.IndexToFile = IndexToFile;
		root.IO.FileToIndex = FileToIndex;

		Explorer.Singleton?.BeginBulkUpdate(root);
		try
		{
			root.PrefabRoot =
				PolyFormat.LoadModelFromFile(root, absolutePath, root.Environment)
				?? throw new InvalidDataException($"Failed to load prefab '{filePath}'.");
			root.PrefabRoot.LinkedModel = root.Assets.GetFileLinkByPath(filePath);
			root.PrefabRoot.EditableChildren = true;
			root.InvokeReady();
			root.CreatorContext.Selections.SelectOnly(root.PrefabRoot);
			root.CreatorContext.Freelook.MoveToSelected();
		}
		catch
		{
			root.ForceDelete();
			throw;
		}
		finally
		{
			Explorer.Singleton?.EndBulkUpdate(root);
		}

		RescanFolder();
		return root;
	}

	private async Task<World> OpenWorldCore(
		string filePath,
		World? worldOverride,
		bool migrateCoords,
		bool asynchronous,
		Action<string>? reportStatus = null,
		Action<string>? reportDetail = null
	)
	{
		filePath = filePath.SanitizePath();
		if (WorldPathToRoot.ContainsKey(filePath))
			throw new InvalidOperationException("World already opened");
		string placePath = GlobalizePath(filePath);
		if (!File.Exists(placePath))
			throw new FileNotFoundException("World file not found");
		_cleanupQueued = false;
		reportDetail?.Invoke($"Opening {Path.GetFileName(placePath)}");
		byte[] worldData = asynchronous
			? await ReadWorldFileAsync(placePath, reportDetail)
			: File.ReadAllBytes(placePath);
		reportDetail?.Invoke("Creating the world runtime");
		if (asynchronous)
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

		World root = worldOverride ?? Globals.LoadInstance<World>();
		bool isMainWorld = string.Equals(
			filePath,
			Metadata.MainWorld.SanitizePath(),
			StringComparison.OrdinalIgnoreCase
		);

		root.SessionType = World.SessionTypeEnum.Creator;
		if (isMainWorld && Metadata.WorldId > 0)
		{
			root.WorldID = Metadata.WorldId;
			root.UniverseID = Metadata.UniverseId;
		}

		_worldSessionCounter++;
		root.WorldSessionID = _worldSessionCounter;

		DatamodelBridge dmBridge = new();

		root.WorldFilePath = filePath;
		root.LinkedSession = this;

		if (worldOverride == null)
		{
			// Attach new netService if no override
			NetworkService netService = new();
			netService.Attach(root);
			netService.NetworkParent = root;
			netService.NetworkMode = NetworkService.NetworkModeEnum.Creator;
			netService.IsServer = true;
		}

		reportDetail?.Invoke("Initializing world services");
		root.InitEntry();

		root.GDNode.AddChild(dmBridge, true, Node.InternalMode.Back);

		BV.Print("Opening ", filePath);
		BV.Print("-> Full Path: ", placePath);

		reportDetail?.Invoke("Attaching the world viewport");
		Tabs.Singleton.Insert(new Tabs.GameTab() { World = root, Title = placePath.GetFile() });

		OpenedWorlds.Add(root);
		WorldPathToRoot.Add(filePath, root);

		void deletedHandler()
		{
			BV.Print(filePath, " closed");
			root.Deleted -= deletedHandler;
			OpenedWorlds.Remove(root);
			WorldPathToRoot.Remove(filePath);
			dmBridge.QueueFree();

			AddonsManager.UnregisterRoot(root);

			if (OpenedWorlds.Count == 0)
			{
				QueueDispose();
			}
		}

		root.Deleted += deletedHandler;

		dmBridge.Attach(root, worldOverride != null);

		root.Root = root;
		root.Setup();

		reportDetail?.Invoke("Preparing the project file index");
		SyncFileIndex();

		root.IO.IndexToFile = IndexToFile;
		root.IO.FileToIndex = FileToIndex;

		if (worldOverride == null)
		{
			// Load world
			Explorer.Singleton?.BeginBulkUpdate(root);
			try
			{
				if (asynchronous)
					await PolyFormat.LoadWorldAsync(
						root,
						worldData,
						migrateCoords,
						reportStatus,
						reportDetail
					);
				else
					PolyFormat.LoadWorld(root, worldData, migrateCoords);
				reportStatus?.Invoke("Finalizing world instances");
				reportDetail?.Invoke("Running instance ready hooks");
				if (asynchronous)
					await root.GDNode.ToSignal(
						root.GDNode.GetTree(),
						SceneTree.SignalName.ProcessFrame
					);
				root.InvokeReady();
			}
			catch (Exception ex)
			{
				BV.PrintErr(ex);
				root.ForceDelete();
				throw new InvalidDataException($"Failed to load world '{filePath}'.", ex);
			}
			finally
			{
				reportDetail?.Invoke("Populating Explorer in the background");
				Explorer.Singleton?.EndBulkUpdate(root);
			}
		}
		else
		{
			root.InvokeReady();
		}

		if (isMainWorld && Metadata.WorldId > 0)
		{
			root.WorldID = Metadata.WorldId;
			root.UniverseID = Metadata.UniverseId;
		}

		RescanFolder();

		// run addons
		AddonsManager.RunAddons(root);

		return root;
	}

	private static async Task<byte[]> ReadWorldFileAsync(string path, Action<string>? reportDetail)
	{
		const int ReadBufferSize = 1024 * 1024;
		await using FileStream stream = new(
			path,
			FileMode.Open,
			System.IO.FileAccess.Read,
			FileShare.Read,
			ReadBufferSize,
			FileOptions.Asynchronous | FileOptions.SequentialScan
		);
		if (stream.Length > int.MaxValue)
			throw new IOException("World files larger than 2 GiB are not supported.");

		int length = checked((int)stream.Length);
		byte[] data = GC.AllocateUninitializedArray<byte>(length);
		reportDetail?.Invoke($"Reading {FormatBytes(length)} from disk");
		int offset = 0;
		long lastReport = 0;
		while (offset < length)
		{
			int read = await stream.ReadAsync(
				data.AsMemory(offset, Math.Min(ReadBufferSize, length - offset))
			);
			if (read == 0)
				throw new EndOfStreamException(
					$"World file ended after {offset:N0} of {length:N0} bytes."
				);
			offset += read;
			long now = System.Environment.TickCount64;
			if (offset == length || now - lastReport >= 100)
			{
				reportDetail?.Invoke(
					$"Read {FormatBytes(offset)} of {FormatBytes(length)} ({offset * 100L / Math.Max(1, length)}%)"
				);
				lastReport = now;
			}
		}
		return data;
	}

	private static string FormatBytes(long bytes) =>
		bytes >= 1024 * 1024 ? $"{bytes / 1024d / 1024d:0.0} MiB" : $"{bytes / 1024d:0.0} KiB";

	public void QueueDispose()
	{
		_cleanupQueued = true;
		BV.CallDeferred(() =>
		{
			if (_cleanupQueued)
				Dispose();
		});
	}

	public void CloseWorld(string filePath)
	{
		if (!WorldPathToRoot.TryGetValue(filePath, out var root))
			return;
		root.ForceDelete();
	}

	public World? OpenMainWorld(World? worldOverride = null)
	{
		return OpenWorld(Metadata.MainWorld, worldOverride);
	}

	public Task<World> OpenMainWorldAsync(
		World? worldOverride = null,
		Action<string>? reportStatus = null,
		Action<string>? reportDetail = null
	) =>
		OpenWorldAsync(
			Metadata.MainWorld,
			worldOverride,
			reportStatus: reportStatus,
			reportDetail: reportDetail
		);

	public void RescanFolder()
	{
		RefreshFileIndex();

		IndexToFile.Clear();
		FileToIndex.Clear();

		// Rebuild IndexToFile index
		foreach (
			string metaPath in Directory.EnumerateFiles(
				ProjectFolderPath,
				"*" + PackedFormat.MetaExtension,
				SearchOption.AllDirectories
			)
		)
		{
			// Compare a normalized relative path rather than absolute strings: project
			// paths may use '/', while Directory enumeration uses '\\' on Windows.
			if (IsInternalProjectFile(metaPath))
				continue;

			string targetAbsolute = metaPath[..^PackedFormat.MetaExtension.Length];
			if (!File.Exists(targetAbsolute))
				continue; // stale meta, ignore

			string? id = PackedFormat.ReadMetaId(metaPath);
			if (string.IsNullOrEmpty(id))
				continue;

			string relative = Path.GetRelativePath(ProjectFolderPath, targetAbsolute)
				.SanitizePath();
			IndexToFile[id] = relative;
			FileToIndex[relative] = id;
		}

		FileBrowserTab?.ScanRootFolder();
	}

	public void QueueRescanFolder() => _fileScanQueued = true;

	public void SetMainWorld(string worldPath)
	{
		Metadata.MainWorld = worldPath.SanitizePath();
		CreatorService.Interface.StatusBar?.SetStatus("Set main world to " + worldPath);
		SaveMetadataFile();
	}

	public void SaveMetadataFile()
	{
		File.WriteAllText(
			ProjectFilePath,
			JsonSerializer.Serialize(
				Metadata,
				ProjectJSONGenerationContext.Default.CreatorProjectMetadata
			)
		);
	}

	public Task<byte[]> OpenFile(string src)
	{
		src = Path.GetFullPath(Path.Join(ProjectFolderPath, src));
		return File.ReadAllBytesAsync(src);
	}

	public string GlobalizePath(string path)
	{
		string a = Path.GetFullPath(Path.Join(ProjectFolderPath, path)).SanitizePath();
		if (
			!PathUtils.IsPathInsideDirectory(a, ProjectFolderPath)
			&& a != ProjectFolderPath.SanitizePath()
		)
			throw new InvalidOperationException($"Target path is not allowed ({a})");
		return a;
	}

	public string LocalizePath(string path)
	{
		string a = Path.GetRelativePath(ProjectFolderPath, path).SanitizePath();
		if (!PathUtils.IsPathInsideDirectory(a, ProjectFolderPath))
			throw new InvalidOperationException("Target path is not allowed");
		return a;
	}

	public FileAttributes GetFileAttributes(string path)
	{
		return File.GetAttributes(GlobalizePath(path));
	}

	public void CreateScript(string atPath)
	{
		if (!ScriptLanguageRegistry.TryFromPath(atPath, out ScriptLanguageDefinition language))
			throw new NotSupportedException(
				$"Unsupported script extension '{Path.GetExtension(atPath)}'"
			);
		string scriptPath = Path.Join(ProjectFolderPath, atPath).SanitizePath();
		string relativeScriptPath = Path.GetRelativePath(ProjectFolderPath, scriptPath)
			.SanitizePath();

		ScriptTypeEnum scriptType = CreatorService.GetScriptTypeFromPath(scriptPath);

		string scriptName = CreatorService.GetScriptNameFromPath(scriptPath);

		ScriptTypeKind typeKind = scriptType switch
		{
			ScriptTypeEnum.Server => ScriptTypeKind.Server,
			ScriptTypeEnum.Client => ScriptTypeKind.Client,
			_ => ScriptTypeKind.Module,
		};
		string scriptSource = ScriptLanguageRegistry.CreateStarterSource(
			language.Language,
			typeKind,
			scriptName
		);

		string fileBaseFolder = scriptPath.GetBaseDir();

		if (!Directory.Exists(fileBaseFolder))
		{
			Directory.CreateDirectory(fileBaseFolder);
		}

		File.WriteAllText(scriptPath, scriptSource);

		if (CreatorService.Interface.PendingCreateScriptAt != null)
		{
			if (World.Current == null)
				return;
			World currentGame = World.Current;
			Script? scriptToCreate = null;
			switch (scriptType)
			{
				case ScriptTypeEnum.Server:
					scriptToCreate = currentGame.New<ServerScript>();
					break;
				case ScriptTypeEnum.Client:
					scriptToCreate = currentGame.New<ClientScript>();
					break;
				case ScriptTypeEnum.Module:
					scriptToCreate = currentGame.New<ModuleScript>();
					break;
			}
			if (scriptToCreate != null)
			{
				scriptToCreate.Name = scriptName.ToPascalCase();
				scriptToCreate.ChosenLanguage = language.Language;
				scriptToCreate.LinkedScript = currentGame.Assets.GetFileLinkByPath(
					relativeScriptPath
				);
				scriptToCreate.Parent = CreatorService.Interface.PendingCreateScriptAt;
				currentGame.CreatorContext.Selections.DeselectAll();
				currentGame.CreatorContext.Selections.Select(scriptToCreate);
			}
			CreatorService.Interface.PendingCreateScriptAt = null;
		}

		// Add auto select
		FileBrowserTab.BrowserTree.AutoSelects.Clear();
		FileBrowserTab.BrowserTree.AutoSelects.Add(relativeScriptPath);
		RescanFolder();
	}

	public async Task CreateWorld(string atPath)
	{
		atPath = atPath.SanitizePath();
		string globalized = GlobalizePath(atPath);

		if (!atPath.EndsWith(".bvxw") && !atPath.EndsWith(".bvworld"))
		{
			throw new InvalidOperationException(
				"World file must end with .bvxw or .bvworld extension"
			);
		}

		if (File.Exists(globalized))
		{
			throw new Exception("The world already exists");
		}

		await File.WriteAllBytesAsync(globalized, []);
		FileBrowserTab.AutoSelects.Add(atPath);
		RescanFolder();
	}

	public async Task CreateFolder(string atPath)
	{
		atPath = atPath.SanitizePath();
		string globalized = GlobalizePath(atPath);

		if (Directory.Exists(globalized))
		{
			throw new Exception("Folder already exists");
		}

		Directory.CreateDirectory(globalized);
		FileBrowserTab.AutoSelects.Add(atPath + "/");
		RescanFolder();
	}

	public async Task CreateFile(string atPath)
	{
		atPath = atPath.SanitizePath();
		string globalized = GlobalizePath(atPath);

		if (File.Exists(globalized))
		{
			throw new Exception("File already exists");
		}

		await File.WriteAllBytesAsync(globalized, []);
		FileBrowserTab.AutoSelects.Add(atPath);
		RescanFolder();
	}

	public void RemoveFile(string src, bool toRecycleBin = false)
	{
		if (src == Globals.ProjectMetaFileName)
			throw new InvalidOperationException("Cannot delete the project metadata file");
		if (src == Globals.ProjectInputMapName)
			throw new InvalidOperationException("Cannot delete the input map");
		if (World.Current != null && World.Current.WorldFilePath == src)
			throw new InvalidOperationException("Cannot delete currently opened world");
		if (src == "")
			throw new InvalidOperationException("Cannot delete the root folder");

		string absoluteSrc = GlobalizePath(src);

		if (toRecycleBin)
		{
			Error err = OS.MoveToTrash(absoluteSrc);
			if (err != Error.Ok)
				BV.PrintWarn($"Failed to move to recycle bin: {absoluteSrc}");

			// Move the .meta file to trash if it exists
			string metaPath = PackedFormat.GetMetaPath(absoluteSrc);
			if (File.Exists(metaPath))
			{
				err = OS.MoveToTrash(metaPath);
				if (err != Error.Ok)
					BV.PrintWarn($"Failed to move .meta to recycle bin: {metaPath}");
			}
		}
		else if (File.GetAttributes(absoluteSrc) == FileAttributes.Directory)
		{
			Directory.Delete(absoluteSrc, true);
		}
		else
		{
			File.Delete(absoluteSrc);

			// Delete the .meta file if it exists
			string metaPath = PackedFormat.GetMetaPath(absoluteSrc);
			if (File.Exists(metaPath))
				File.Delete(metaPath);
		}

		QueueRescanFolder();
	}

	public void RenameFile(string src, string renameTo)
	{
		if (src == Globals.ProjectMetaFileName)
			return;
		if (!FileExists(src))
			return;
		string srcRelative = src.SanitizePath();
		src = GlobalizePath(src);

		string newPathRelative;
		string newPath;

		if (File.GetAttributes(src) == FileAttributes.Directory)
		{
			string parentDir = srcRelative.TrimEnd('/').GetBaseDir();
			newPathRelative = parentDir.PathJoin(renameTo).SanitizePath() + "/";
			newPath = GlobalizePath(newPathRelative);

			Directory.Move(src, newPath);
			UpdateDirectoryIndex(srcRelative, newPathRelative);
		}
		else
		{
			newPathRelative = srcRelative.GetBaseDir().PathJoin(renameTo).SanitizePath();
			newPath = GlobalizePath(newPathRelative);

			File.Move(src, newPath);
		}

		if (FileToIndex.TryGetValue(srcRelative, out string? id))
		{
			BV.Print("Renaming change index");
			IndexToFile[id] = newPathRelative;
			SyncFileIndex();
		}

		FileBrowserTab.AutoSelects.Add(newPathRelative);
		QueueRescanFolder();
	}

	public bool FileExists(string src)
	{
		src = GlobalizePath(src);
		if (src.EndsWith('/'))
		{
			return Directory.Exists(src);
		}
		return File.Exists(src);
	}

	public string? MoveFile(string src, string dest)
	{
		string srcRelative = src.SanitizePath();
		string destRelative = dest.SanitizePath();
		string absoluteSrc = GlobalizePath(src);
		string absoluteDest = GlobalizePath(dest);

		string srcFile = absoluteSrc.GetFile();
		string? finalDest = null;

		FileAttributes srcA = File.GetAttributes(absoluteSrc);
		FileAttributes destA = File.GetAttributes(absoluteDest);

		if (srcA == FileAttributes.Directory && destA == FileAttributes.Directory)
		{
			DirectoryInfo srcInfo = new(absoluteSrc);
			finalDest = (Path.Join(destRelative, srcInfo.Name) + "/").SanitizePath();
			Directory.Move(absoluteSrc, Path.Join(absoluteDest, srcInfo.Name));

			UpdateDirectoryIndex(srcRelative, finalDest);
		}

		if (srcA != FileAttributes.Directory && destA == FileAttributes.Directory)
		{
			finalDest = Path.Join(destRelative, srcFile).SanitizePath();
			string newAbsolute = Path.Join(absoluteDest, srcFile);
			File.Move(absoluteSrc, newAbsolute);

			// Move the slibing .meta file
			string oldMeta = PackedFormat.GetMetaPath(absoluteSrc);
			string newMeta = PackedFormat.GetMetaPath(newAbsolute);
			if (File.Exists(oldMeta))
				File.Move(oldMeta, newMeta);
		}

		if (finalDest != null)
		{
			string key = IndexToFile.FirstOrDefault(x => x.Value == srcRelative).Key;
			if (key != null)
			{
				BV.Print("Updating index: ", key);
				IndexToFile[key] = finalDest;
			}
			SyncFileIndex();
		}

		QueueRescanFolder();
		return finalDest;
	}

	private void UpdateDirectoryIndex(string oldDirPath, string newDirPath)
	{
		// Ensure paths end with separator
		oldDirPath = oldDirPath.TrimEnd('/') + "/";
		newDirPath = newDirPath.TrimEnd('/') + "/";

		List<KeyValuePair<string, string>> filesToUpdate =
		[
			.. IndexToFile.Where(x => x.Value.StartsWith(oldDirPath)),
		];

		foreach ((string key, string val) in filesToUpdate)
		{
			string relativePath = val[oldDirPath.Length..];
			string newPath = newDirPath + relativePath;

			BV.Print($"Updating subfile index: {key} from {val} to {newPath}");
			IndexToFile[key] = newPath.SanitizePath();
		}

		SyncFileIndex();
	}

	public async void SaveModel(Instance src, string dest)
	{
		try
		{
			BV.Print("Writing model to ", dest);
			bool prevEditPref = src.EditableChildren;
			src.EditableChildren = false;

			FileLinkAsset? link = src.Root.Assets.GetFileLinkByPath(dest);
			dest = GlobalizePath(dest);

			string baseDir = dest.GetBaseDir();

			if (!Directory.Exists(baseDir))
			{
				Directory.CreateDirectory(baseDir);
			}

			src.LinkedModel = link;

			var data = PolyFormat.SaveModel(src);
			PolyFormat.SaveModelToFile(src, dest);

			foreach (Instance item in src.GetDescendants())
			{
				item.ModelRoot ??= src;
			}

			// Inject model data
			foreach (World root in OpenedWorlds)
			{
				foreach ((_, FileLinkAsset fileLink) in root.Assets.FileLinks.ToArray())
				{
					if (fileLink.LinkedPath == link.LinkedPath)
					{
						foreach (NetworkedObject linkedWith in fileLink.LinkedTo.ToArray())
						{
							if (linkedWith is Instance i && i.LinkedModel != null && i != src)
							{
								PolyFormat.InjectModelData(data, i);
								i.LinkedModel = src.LinkedModel;
							}
						}
					}
				}
			}

			SyncFileIndex();

			src.EditableChildren = prevEditPref;
			BV.Print("Success! ", src.LinkedModel.Name);

			QueueRescanFolder();
		}
		catch (Exception ex)
		{
			BV.PrintErr(ex);
			CreatorService.Interface.PopupAlert(ex.Message, "Failed creating model");
		}
	}

	public async Task<Instance?> InsertModel(string path, Instance parent)
	{
		try
		{
			BV.Print("Inserting model from ", path);
			string pathRelative = path;
			path = GlobalizePath(path);
			Instance? i = PolyFormat.LoadModelFromFile(parent.Root, path, parent);
			if (i != null)
			{
				i.LinkedModel = i.Root.Assets.GetFileLinkByPath(pathRelative);
				parent.Root.CreatorContext.Selections.SelectOnly(i);

				return i;
			}
			return null;
		}
		catch (Exception ex)
		{
			BV.PrintErr(ex);
			CreatorService.Interface.PopupAlert(ex.Message, "Failed inserting model");
			return null;
		}
	}

	public void ToggleCompressed(string path)
	{
		path = GlobalizePath(path);
		bool isCompressed = PolyFormat.IsPolyFileCompressed(path);
		if (isCompressed)
		{
			FileSwitchToUncompressed(path);
		}
		else
		{
			FileSwitchToCompressed(path);
		}
	}

	public static void FileSwitchToCompressed(string path)
	{
		string ext = path.GetExtension();
		if (ext == "bvxw" || ext == "bvworld" || ext == "model")
		{
			BV.Print(path, " switching to compressed...");
			byte[] data = File.ReadAllBytes(path);
			byte[] final = PolyFormat.CompressPolyContent(data);
			File.WriteAllBytes(path, final);
		}
	}

	public static void FileSwitchToUncompressed(string path)
	{
		string ext = path.GetExtension();
		if (ext == "bvxw" || ext == "bvworld" || ext == "model")
		{
			BV.Print(path, " switching to uncompressed...");
			byte[] data = File.ReadAllBytes(path);
			byte[] final = PolyFormat.DecompressPolyContent(data);
			File.WriteAllBytes(path, final);
		}
	}

	public void RunScript(string path)
	{
		if (World.Current == null)
		{
			BV.Print("World current is null, did not run script");
			return;
		}
		Script s = new() { Root = World.Current };
		path = GlobalizePath(path);
		s.Source = File.ReadAllText(path);
		s.ChosenLanguage = ScriptLanguageRegistry.FromPath(path);
		s.PermissionFlags =
			Scripting.ScriptPermissionFlags.IORead | Scripting.ScriptPermissionFlags.IOWrite;
		s.Parent = World.Current.TemporaryContainer;
		s.Run();
	}

	/// <summary>
	/// Sync file index to all game's IO
	/// </summary>
	internal void SyncFileIndex()
	{
		FileToIndex.Clear();
		foreach (KeyValuePair<string, string> item in IndexToFile)
		{
			FileToIndex[item.Value] = item.Key;
		}
		foreach (World item in OpenedWorlds)
		{
			item.IO.IndexToFile = IndexToFile;
			item.IO.FileToIndex = FileToIndex;
		}
	}

	internal void RefreshFileIndex()
	{
		List<string> staleIds = [];

		// Clear orphan .meta files
		foreach (
			string metaPath in Directory.EnumerateFiles(
				ProjectFolderPath,
				"*" + PackedFormat.MetaExtension,
				SearchOption.AllDirectories
			)
		)
		{
			if (IsInternalProjectFile(metaPath))
				continue;

			string targetPath = metaPath[..^PackedFormat.MetaExtension.Length];
			if (!File.Exists(targetPath))
				File.Delete(metaPath);
		}

		// Clear files that doesn't exist anymore
		foreach (var item in IndexToFile)
		{
			string absolutePath = GlobalizePath(item.Value);

			if (!File.Exists(absolutePath))
			{
				// file gone, queue stale entry for removal
				staleIds.Add(item.Key);

				// Clean up any orphaned .meta file
				string orphanMeta = PackedFormat.GetMetaPath(absolutePath);
				if (File.Exists(orphanMeta))
					File.Delete(orphanMeta);

				continue;
			}

			// Write .meta file alongside the actual file
			string metaPath = PackedFormat.GetMetaPath(absolutePath);
			PackedFormat.WriteMetaId(metaPath, item.Key);
		}

		// Remove stale entries
		foreach (string id in staleIds)
			IndexToFile.Remove(id);
	}

	public void SaveFileIndex()
	{
		SyncFileIndex();
		RefreshFileIndex();
	}

	private bool IsInternalProjectFile(string absolutePath)
	{
		string relative = Path.GetRelativePath(ProjectFolderPath, absolutePath)
			.Replace('\\', '/')
			.TrimStart('/');
		return relative.Equals(".bvproject", StringComparison.OrdinalIgnoreCase)
			|| relative.StartsWith(".bvproject/", StringComparison.OrdinalIgnoreCase);
	}

	public bool TryRepairBackupFileLink(string linkedId, string internalPath, out string livePath)
	{
		livePath = "";
		string normalized = internalPath.Replace('\\', '/').TrimStart('/');
		const string backupPrefix = ".bvproject/backups/";
		if (!normalized.StartsWith(backupPrefix, StringComparison.OrdinalIgnoreCase))
			return false;
		string afterPrefix = normalized[backupPrefix.Length..];
		int snapshotSeparator = afterPrefix.IndexOf('/');
		if (snapshotSeparator < 0 || snapshotSeparator == afterPrefix.Length - 1)
			return false;
		string candidate = afterPrefix[(snapshotSeparator + 1)..].SanitizePath().TrimStart('/');
		string absolute = GlobalizePath(candidate);
		if (!File.Exists(absolute))
			return false;

		IndexToFile[linkedId] = candidate;
		foreach (
			string stale in FileToIndex
				.Where(pair => pair.Value == linkedId)
				.Select(pair => pair.Key)
				.ToArray()
		)
			FileToIndex.Remove(stale);
		FileToIndex[candidate] = linkedId;
		PackedFormat.WriteMetaId(PackedFormat.GetMetaPath(absolute), linkedId);
		SyncFileIndex();
		livePath = candidate;
		return true;
	}

	internal void ReadInputMap()
	{
		if (!File.Exists(InputMapFilePath))
		{
			//BV.Print("Writing input map...");

			// Write default input map
			InputActionAxis h = InputMap.BindAxis("Horizontal");
			h.Positive.AddButton(new() { KeyCode = Enums.KeyCodeEnum.D });
			h.Positive.AddButton(new() { KeyCode = Enums.KeyCodeEnum.Right });
			h.Positive.AddButton(new() { KeyCode = Enums.KeyCodeEnum.GamepadAxisLeftX });
			h.Negative.AddButton(new() { KeyCode = Enums.KeyCodeEnum.A });
			h.Negative.AddButton(new() { KeyCode = Enums.KeyCodeEnum.Left });

			InputActionAxis v = InputMap.BindAxis("Vertical");
			v.Positive.AddButton(new() { KeyCode = Enums.KeyCodeEnum.W });
			v.Positive.AddButton(new() { KeyCode = Enums.KeyCodeEnum.Up });
			v.Positive.AddButton(new() { KeyCode = Enums.KeyCodeEnum.GamepadAxisLeftY });
			v.Negative.AddButton(new() { KeyCode = Enums.KeyCodeEnum.S });
			v.Negative.AddButton(new() { KeyCode = Enums.KeyCodeEnum.Down });

			SaveInputMap();
		}
		else
		{
			//BV.Print("Reading input map... ", InputMapFilePath);
			string inputData = File.ReadAllText(InputMapFilePath);
			try
			{
				InputMap = InputMapData.LoadFromString(inputData);
			}
			catch (Exception ex)
			{
				BV.PrintErr(ex);
			}
		}
	}

	public void SaveInputMap()
	{
		//BV.Print("Writing input map... ", InputMapFilePath);
		string jsonContent = InputMap.SaveToString();
		File.WriteAllText(InputMapFilePath, jsonContent);
	}

	public async Task SaveBackup()
	{
		if (_backupInProgress)
			return;
		_backupInProgress = true;
		try
		{
			await SaveBackupCore();
		}
		finally
		{
			_backupInProgress = false;
		}
	}

	private async Task SaveBackupCore()
	{
		CreatorService.Interface.StatusBar?.SetStatus("Backing up world...");

		string backupFolderPath = BVProjectFolderPath.PathJoin("backups");
		if (!Directory.Exists(backupFolderPath))
		{
			Directory.CreateDirectory(backupFolderPath);
		}

		int maxCount = CreatorSettingsService.Instance.Get<int>(
			CreatorSettingKeys.Backup.MaxBackupCount
		);

		ProjectSnapshotManager.SnapshotInfo snapshot = await ProjectSnapshotManager.CreateAsync(
			ProjectFolderPath,
			backupFolderPath,
			stagingFolder =>
			{
				foreach (World game in OpenedWorlds)
				{
					if (game.WorldFilePath == null)
					{
						BV.PrintWarn("Skipping game instance, no linked world file path");
						continue;
					}
					string writeTo = ProjectSnapshotManager.ResolveInside(
						stagingFolder,
						game.WorldFilePath
					);
					Directory.CreateDirectory(Path.GetDirectoryName(writeTo)!);
					PolyFormat.SaveWorldToFile(game, writeTo);
				}
			}
		);
		ProjectSnapshotManager.Prune(backupFolderPath, maxCount);
		CreatorService.Interface.StatusBar?.SetStatus(
			$"Project backed up ({snapshot.FileCount} files)!"
		);
	}

	public void CreateVSCodeConfig()
	{
		if (_vscodeFileWritten)
			return;
		string p = ProjectFolderPath.PathJoin(".vscode");
		if (!Directory.Exists(p))
		{
			Directory.CreateDirectory(p);
		}
		else
		{
			return;
		}

		File.WriteAllText(p.PathJoin("settings.json"), VSCodeSetupContent);
		_vscodeFileWritten = true;
	}

	public new void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;
		_cleanupQueued = false;

		LuaCompletion?.Shutdown();

		Tabs.Singleton.CloseTabsOfSession(this);
		CreatorService.Sessions.Remove(this);
		if (ReferenceEquals(CreatorService.CurrentSession, this))
			CreatorService.CurrentSession = null;

		QueueFree();
		(this as Node).Dispose();
		if (CreatorService.Sessions.Count == 0 && World.Current == null)
		{
			DisplayServer.WindowSetTitle($"BrickVerse Creator v{Globals.AppVersion}");
			StartupSplash.Singleton.Open();
		}

		GC.SuppressFinalize(this);
	}
}
