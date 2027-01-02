// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#if CREATOR || DEBUG || BV_DOCKER
#define ALLOW_SELFHOST
#endif

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using BrickVerse.Client.Debugger;
using BrickVerse.Client.Settings;
using BrickVerse.Client.Settings.Appliers;
using BrickVerse.Client.WebAPI;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Services;
using BrickVerse.Formats;
using BrickVerse.Providers.CapturePublish;
using BrickVerse.Schemas.API;
using BrickVerse.Schemas.Debugger;
using BrickVerse.Shared;
using BrickVerse.Shared.AssetLoaders;
using BrickVerse.Shared.Settings;
using Godot;
#if CREATOR
using BrickVerse.Creator.Utils;
#endif

namespace BrickVerse.Client;

public sealed partial class ClientEntry : Node3D
{
	private static bool _localTestAttached;
	private const int ServerStatusPollIntervalSeconds = 2;
	private const string LocalTestLogPath = "user://logs/localtest";
	private const string DefaultLocalAddress = "127.0.0.1";
	private const int DefaultLocalPort = 24221;

	public event Action? NetworkEssentialsReady;
	public event Action? OfflineWorldReady;
	public event Action? LeaveGameRequested;
	public event Action? TargetServerReady;

	public NetworkService NetworkService { get; private set; } = null!;
	public DatamodelBridge DatamodelBridge { get; private set; } = null!;
	public World Root { get; private set; } = null!;

	public bool IsFocused { get; private set; }
	public bool IsContained { get; set; }
	public bool IsNetEssentialsReady { get; private set; }
	public bool IsSoloTest { get; private set; }
	public bool TestModeReady { get; private set; }

	public string TestUserID { get; private set; } = Globals.TestUserIdStart;
	public int TestClientCount { get; private set; }

#if ALLOW_SELFHOST
	public Vector3? DebugSpawnPos { get; private set; }
#endif

	internal DebugAgent? DebugAgent { get; private set; }

	private readonly List<int> _localTestClientProcessIds = [];

	private Godot.Timer? _serverStatusPollTimer;
	private bool _serverStatusPollInFlight;
	private APIClientAuthResponseMessage? _clientConnectionInfo;
	private string? _debugServerAddress;
	private int? _debugServerPort;
	private bool _returnToAppShell;
	internal bool ReturnToShell => _returnToAppShell;

	public ClientEntry()
	{
		if (Globals.CurrentAppEntry != Globals.AppEntryEnum.Creator)
		{
			BootstrapRuntimeIdentityFromCommandLine();
			CrashReporter.Initialize(this, CrashApplication.Client);
		}
		Root = Globals.LoadInstance<World>();
	}

	public async void Entry(ClientEntryData? entryData = null)
	{
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		_returnToAppShell = Globals.UsesMobileUI || entryData?.ReturnToAppShell == true;

		try
		{
			Stopwatch stopwatch = Stopwatch.StartNew();
			ClientLaunchOptions launchOptions = BuildLaunchOptions(entryData);

			IsFocused = !IsContained;
			ApplyLocalTestViewport(launchOptions);

#if ALLOW_SELFHOST
			ApplySelfHostedLaunchOptions(launchOptions);
#endif
			ApplyRuntimeIdentity(launchOptions);
			ClientAuthAPI.Initialize(launchOptions.IsServer);

			await ConnectDebugAgentAsync(
				launchOptions.DebugAddress,
				launchOptions.DebugId,
				stopwatch
			);
			ApplyMobileWindowSettings();
			CreateCoreServices(launchOptions.IsServer);
			ApplyLocalTestViewport(launchOptions);
			InitializeWorld(stopwatch);
			// Let the loading UI present the constructed-world state before world IO,
			// replication, authentication, and asset initialization continue.
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			bool startedOfflinePackage = await LoadPackagedClientIfNeededAsync(launchOptions);

#if CREATOR
			ApplyCreatorTestToken(launchOptions.CreatorToken);
#endif

#if ALLOW_SELFHOST
			await LoadSelfHostedWorldIfNeededAsync(launchOptions, stopwatch);
			StartSoloTestClientsIfNeeded(launchOptions);
#endif

			ApplyFpsFlags();

			if (launchOptions.IsServer)
			{
				BV.Print("Starting server...");
				await StartServerAsync(launchOptions);
			}

			if (launchOptions.IsClient && !startedOfflinePackage)
			{
				BV.Print("Starting client...");
				await StartClientAsync(launchOptions);
			}
		}
		catch (Exception ex)
		{
			CrashReporter.Capture(ex, "Client startup", fatal: true);
		}
	}

	private static string FormatLaunchOptions(ClientLaunchOptions options)
	{
		return string.Join(
			", ",
			typeof(ClientLaunchOptions)
				.GetProperties(BindingFlags.Public | BindingFlags.Instance)
				.Select(p =>
				{
					object? value = p.GetValue(options);

					// Hide secrets
					if (
						p.Name
						is nameof(ClientLaunchOptions.AuthToken)
							or nameof(ClientLaunchOptions.CreatorToken)
					)
					{
						value = string.IsNullOrWhiteSpace(value?.ToString()) ? "<null>" : "***";
					}

					return $"{p.Name}={value ?? "<null>"}";
				})
		);
	}

	private static ClientLaunchOptions BuildLaunchOptions(ClientEntryData? entryData)
	{
		Dictionary<string, string> args = Globals.ReadCmdArgs();

		args.TryGetValue("network", out string? networkMode);
		args.TryGetValue("entry", out string? worldEntryPath);
		args.TryGetValue("token", out string? authToken);
		args.TryGetValue("debug", out string? debugAddress);
		args.TryGetValue("debug-id", out string? debugId);
		args.TryGetValue("ltrect", out string? localTestViewportRect);
		args.TryGetValue("ltmode", out string? localTestPresentation);
		args.TryGetValue("port", out string? serverPortText);
		args.TryGetValue("package", out string? packagePath);
		args.TryGetValue("assignment-file", out string? assignmentFile);

		bool runAsServer =
			string.Equals(networkMode, "server", StringComparison.OrdinalIgnoreCase)
			|| (string.IsNullOrWhiteSpace(networkMode) && Globals.IsServerBuild);

		ClientLaunchOptions options = new()
		{
			IsClient = !runAsServer,
			IsServer = runAsServer,
			IsSubWorld = args.ContainsKey("subworld"),
			WorldEntryPath = string.IsNullOrWhiteSpace(worldEntryPath) ? null : worldEntryPath,
			AuthToken = authToken,
			DebugAddress = debugAddress,
			DebugId = debugId,
			LocalTestViewportRect = localTestViewportRect,
			LocalTestPresentation = localTestPresentation,
			ServerPort = int.TryParse(serverPortText, out int serverPort) ? serverPort : null,
			PackagePath = ClientExportRuntime.ResolvePackagePath(packagePath),
			WarmPool = args.ContainsKey("warm-pool"),
			AssignmentFile = string.IsNullOrWhiteSpace(assignmentFile)
				? "/run/brickverse/assignment.env"
				: assignmentFile,
		};

#if ALLOW_SELFHOST
		args.TryGetValue("address", out string? localAddress);
		args.TryGetValue("world", out string? localWorldPath);
		args.TryGetValue("id", out string? testUserId);
		args.TryGetValue("solo", out string? soloWorldPath);
		args.TryGetValue("nplr", out string? soloClientCountText);
		args.TryGetValue("spawnpos", out string? debugSpawnPositionText);
		args.TryGetValue("ctoken", out string? creatorToken);

		options.LocalAddress = localAddress ?? DefaultLocalAddress;
		options.LocalPort = options.ServerPort ?? DefaultLocalPort;
		options.LocalWorldPath = localWorldPath;
		options.TestUserId = string.IsNullOrWhiteSpace(testUserId)
			? Globals.TestUserIdStart
			: testUserId;
		options.SoloWorldPath = soloWorldPath;
		options.SoloClientCount = (soloClientCountText ?? "1").ToInt();
		options.DebugSpawnPositionText = debugSpawnPositionText;
		options.CreatorToken = creatorToken;
		ClientAuthAPI.SetCreatorToken(options.CreatorToken ?? "");
#endif

		if (entryData.HasValue)
		{
			ApplyEntryDataOverrides(options, entryData.Value);
		}

		/*BV.Print(
			"Launch args: " +
			string.Join(", ", args.Select(x => $"--{x.Key}={x.Value}"))
		);

		BV.Print("Launch Options: ", FormatLaunchOptions(options));
		*/

		return options;
	}

	private async System.Threading.Tasks.Task<bool> LoadPackagedClientIfNeededAsync(
		ClientLaunchOptions options
	)
	{
		if (string.IsNullOrWhiteSpace(options.PackagePath))
			return false;

		string packagePath = ProjectSettings.GlobalizePath(options.PackagePath);
		byte[] package = await System.IO.File.ReadAllBytesAsync(packagePath);
		ClientExportManifest manifest = await ClientExportRuntime.MountPackageAsync(Root, package);
		if (options.IsClient)
		{
			Root.Cloudworks.SetDistribution(manifest);
			StoreRuntime.Start();
		}
		bool online = manifest.Mode == ClientExportMode.Online;
		if (online && (!ClientExportRuntime.HasMenu || !options.IsClient ||
			manifest.MenuWorldId <= 0 || !string.IsNullOrWhiteSpace(options.AuthToken)))
			return false;

		await DatamodelLoader.LoadWorldBytes(Root, package, options.WorldEntryPath);
		if (online) Root.Cloudworks.BeginMenu(manifest.MenuWorldId);
		else if (manifest.RealtimeEndpoint != null)
			Root.Cloudworks.ConfigureTransport(manifest.RealtimeEndpoint);
		_menuService = Root.Cloudworks;
		Root.InvokeReady();
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		Root.DispatchClientScriptRun();
		OfflineWorldReady?.Invoke();
		DisplayServer.WindowSetTitle($"{Root.UniverseName} - BrickVerse");
		BV.Print("Started packaged experience: ", packagePath);
		return true;
	}

	private static void BootstrapRuntimeIdentityFromCommandLine()
	{
		Dictionary<string, string> args = Globals.ReadCmdArgs();
		args.TryGetValue("network", out string? networkMode);
		args.TryGetValue("token", out string? token);
		bool isServer =
			string.Equals(networkMode, "server", StringComparison.OrdinalIgnoreCase)
			|| (string.IsNullOrWhiteSpace(networkMode) && Globals.IsServerBuild);

		BV.IsServer = isServer;
		if (string.IsNullOrWhiteSpace(token))
		{
			return;
		}

		ClientAuthAPI.SetAuthToken(token);
		if (isServer)
		{
			ServerAPI.SetAuthToken(token);
		}
	}

	private static void ApplyRuntimeIdentity(ClientLaunchOptions options)
	{
		BV.IsServer = options.IsServer;
		if (string.IsNullOrWhiteSpace(options.AuthToken))
		{
			return;
		}

		ClientAuthAPI.SetAuthToken(options.AuthToken);
		if (options.IsServer)
		{
			ServerAPI.SetAuthToken(options.AuthToken);
		}
	}

	private static void ApplyEntryDataOverrides(
		ClientLaunchOptions options,
		ClientEntryData entryData
	)
	{
		if (entryData.TestIsServer.HasValue)
		{
			options.IsServer = entryData.TestIsServer.Value;
			options.IsClient = !entryData.TestIsServer.Value;
		}

		options.AuthToken = entryData.Token ?? options.AuthToken;
		options.DebugId = entryData.TestDebugID ?? options.DebugId;

#if ALLOW_SELFHOST
		options.LocalWorldPath = entryData.TestWorldPath ?? options.LocalWorldPath;
		options.LocalAddress = entryData.ConnectAddress ?? options.LocalAddress;
		options.LocalPort = entryData.ConnectPort ?? options.LocalPort;
		options.TestUserId = entryData.TestUserID ?? options.TestUserId;
#endif
	}

#if ALLOW_SELFHOST
	private void ApplySelfHostedLaunchOptions(ClientLaunchOptions options)
	{
		TestUserID = string.IsNullOrWhiteSpace(options.TestUserId)
			? Globals.TestUserIdStart
			: options.TestUserId;

		if (!string.IsNullOrWhiteSpace(options.DebugSpawnPositionText))
		{
			DebugSpawnPos = ParseDebugSpawnPosition(options.DebugSpawnPositionText);
		}

		if (string.IsNullOrWhiteSpace(options.SoloWorldPath))
		{
			return;
		}

		options.IsClient = false;
		options.IsServer = true;
		options.LocalWorldPath = options.SoloWorldPath;
		IsSoloTest = true;
	}

	private static Vector3 ParseDebugSpawnPosition(string spawnPositionText)
	{
		string[] components = spawnPositionText.TrimStart('v').Split(',');
		return new Vector3(
			int.Parse(components[0]),
			int.Parse(components[1]),
			int.Parse(components[2])
		);
	}
#endif

	private async System.Threading.Tasks.Task ConnectDebugAgentAsync(
		string? debugAddress,
		string? debugId,
		Stopwatch stopwatch
	)
	{
		if (string.IsNullOrWhiteSpace(debugAddress))
		{
			return;
		}

		DebugAgent = new DebugAgent();
		stopwatch.Restart();
		BV.Print($"Connecting to debug server {debugAddress}");

		try
		{
			string[] addressParts = debugAddress.Split(':');
			_debugServerAddress = addressParts[0];
			_debugServerPort = int.Parse(addressParts[1]);

			await DebugAgent.Start(_debugServerAddress, _debugServerPort.Value, debugId);
			BV.Print($"Debug server connected in {stopwatch.ElapsedMilliseconds}ms");
		}
		catch (Exception ex)
		{
			GD.PushError(ex);
			Globals.Singleton.Quit(true);
		}
	}

	private static void ApplyMobileWindowSettings()
	{
		if (!Globals.IsMobileBuild)
		{
			return;
		}

		DisplayServer.ScreenSetOrientation(DisplayServer.ScreenOrientation.Landscape);
		DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
	}

	private void CreateCoreServices(bool isServer)
	{
		if (!isServer)
			CaptureService.CapturePublisher = new FeedCapturePublisher();
		ClientSettingsService settings = new() { Name = "ClientSettings", Entry = this };

		AddChild(settings, true, InternalMode.Front);
		settings.Init();

		AssetLoader.Singleton.MaxConcurrentRequests = ClientSettingsService.Instance.Get<int>(
			SharedSettingKeys.Advanced.AssetQueue
		);

		settings.AddChild(
			new DisplaySettingsApplier { Name = "DisplaySettingsApplier" },
			true,
			InternalMode.Front
		);
		settings.AddChild(
			new AudioSettingsApplier { Name = "AudioSettingsApplier" },
			true,
			InternalMode.Front
		);
		settings.AddChild(
			new GraphicsSettingsApplier
			{
				Name = GraphicsSettingsApplier.NodeName,
				Settings = settings,
			},
			true,
			InternalMode.Front
		);

		CreateWorldServices(isServer);
	}

	private void CreateWorldServices(bool isServer)
	{
		DatamodelBridge = new DatamodelBridge { Name = "DatamodelBridge" };
		AddChild(DatamodelBridge, true);

		NetworkService = new NetworkService
		{
			Name = "NetworkService",
			Entry = this,
			IsServer = isServer,
			NetworkParent = Root,
		};

		NetworkService.Attach(Root);
	}

	internal bool IsEmbeddedTest { get; private set; }

#if CREATOR
	internal void InitializePlaytest(bool server, string userId, Vector3? spawn)
	{
		IsContained = true;
		IsEmbeddedTest = true;
		IsSoloTest = server;
		TestUserID = userId;
#if ALLOW_SELFHOST
		DebugSpawnPos = spawn;
#endif
		Root.RootViewport = GetViewport();
		CreateWorldServices(server);
		InitializeWorld(Stopwatch.StartNew());
	}

	internal void SetPlaytestFocus(bool focused) => IsFocused = focused;
#endif

	private void InitializeWorld(Stopwatch stopwatch)
	{
		AddChild(Root.GDNode, true);

		Root.Root = Root;
		Root.Entry = this;
		Root.World3D = GetWorld3D();
		Root.InitEntry();

		DatamodelBridge.Attach(Root);
		if (!IsEmbeddedTest)
			World.Current = Root;

		IsNetEssentialsReady = true;
		NetworkEssentialsReady?.Invoke();

		stopwatch.Restart();
		Root.Setup();
		BV.Print($"World setup in {stopwatch.ElapsedMilliseconds}ms");
	}

#if CREATOR
	private static void ApplyCreatorTestToken(string? creatorToken)
	{
		if (!string.IsNullOrWhiteSpace(creatorToken))
		{
			CreatorAPI.SetToken(creatorToken);
		}
	}
#endif

#if ALLOW_SELFHOST
	private async System.Threading.Tasks.Task LoadSelfHostedWorldIfNeededAsync(
		ClientLaunchOptions options,
		Stopwatch stopwatch
	)
	{
		if (!options.IsServer)
		{
			return;
		}

		FreeLook freeLook = CreateLocalServerCamera();
		stopwatch.Restart();

		if (!string.IsNullOrWhiteSpace(options.LocalWorldPath))
		{
			await LoadLocalWorldFileAsync(options.LocalWorldPath, options.WorldEntryPath);
		}

		Root.Environment.CameraOverride = freeLook;
		BV.Print($"World loaded in {stopwatch.ElapsedMilliseconds}ms");
	}

	private FreeLook CreateLocalServerCamera()
	{
		FreeLook freeLook = new() { Name = "FreeLook" };
		Root.GDNode.AddChild(freeLook, false, @internal: Node.InternalMode.Back);

		freeLook.GlobalPosition = new Vector3(0, 2, -4);
		freeLook.RotationDegrees = new Vector3(-25, 180, 0);

		return freeLook;
	}

	private async System.Threading.Tasks.Task LoadLocalWorldFileAsync(
		string worldPath,
		string? worldEntryPath
	)
	{
		string absoluteWorldPath = ProjectSettings.GlobalizePath(worldPath);
		BV.Print("Loading world with entry: ", worldEntryPath);

		try
		{
			await DatamodelLoader.LoadWorldFile(Root, absoluteWorldPath, worldEntryPath);
			BV.Print("World loaded!");
		}
		catch (Exception ex)
		{
			BV.PrintErr(ex);
			OS.Alert("World load failed");
			Globals.Singleton.Quit();
		}
	}

	private void StartSoloTestClientsIfNeeded(ClientLaunchOptions options)
	{
		if (!IsSoloTest || options.IsSubWorld)
		{
			return;
		}

		for (int i = 1; i <= options.SoloClientCount; i++)
		{
			LocalTestStartClient(
				options.LocalPort,
				i == 1 ? options.LocalTestViewportRect : null,
				options.DebugId,
				options.CreatorToken
			);
		}

		TestModeReady = true;
		Globals.BeforeQuit += KillLocalTestClients;
	}

	private void KillLocalTestClients()
	{
		foreach (int processId in _localTestClientProcessIds)
		{
			if (OS.IsProcessRunning(processId))
			{
				OS.Kill(processId);
			}
		}
	}
#endif

	private static void ApplyFpsFlags()
	{
		if (OS.HasFeature("lowfps"))
		{
			Engine.MaxFps = 15;
			return;
		}

		if (OS.HasFeature("potatofps"))
		{
			Engine.MaxFps = 2;
		}
	}

	private async System.Threading.Tasks.Task StartServerAsync(ClientLaunchOptions options)
	{
		if (options.WarmPool && string.IsNullOrWhiteSpace(options.AuthToken))
		{
			await WaitForWarmAssignmentAsync(options);
		}

		if (!string.IsNullOrWhiteSpace(options.AuthToken))
		{
			await StartProductionServerAsync(options);
			return;
		}

#if ALLOW_SELFHOST
		await StartLocalServerAsync(options.LocalPort);
#endif
	}

	private async System.Threading.Tasks.Task WaitForWarmAssignmentAsync(
		ClientLaunchOptions options
	)
	{
		BV.Print("Warm runtime initialized; waiting for a world assignment...");
		Engine.MaxFps = 5;
		string readyFile = options.AssignmentFile + ".ready";
		System.IO.File.WriteAllText(readyFile, "ready");
		while (IsInsideTree())
		{
			if (System.IO.File.Exists(options.AssignmentFile))
			{
				System.IO.File.Delete(readyFile);
				string[] lines = await System.IO.File.ReadAllLinesAsync(options.AssignmentFile);
				Dictionary<string, string> assignment = lines
					.Select(line => line.Split('=', 2))
					.Where(parts => parts.Length == 2)
					.ToDictionary(parts => parts[0].Trim(), parts => parts[1].Trim());
				assignment.TryGetValue("TOKEN", out string? token);
				assignment.TryGetValue("PORT", out string? portText);
				if (string.IsNullOrWhiteSpace(token))
					throw new InvalidOperationException("Warm assignment did not include a host token.");
				if (!int.TryParse(portText, out int port) || port is < 1 or > 65535)
					throw new InvalidOperationException("Warm assignment included an invalid server port.");

				options.AuthToken = token;
				options.ServerPort = port;
				System.IO.File.Delete(options.AssignmentFile);
				ApplyRuntimeIdentity(options);
				BV.Print("Warm runtime received a world assignment.");
				return;
			}

			await System.Threading.Tasks.Task.Delay(50);
		}

		throw new InvalidOperationException("Warm runtime left the scene tree before assignment.");
	}

	private async System.Threading.Tasks.Task StartProductionServerAsync(
		ClientLaunchOptions options
	)
	{
		BV.Print("Starting production server...");
		if (string.IsNullOrWhiteSpace(options.AuthToken))
		{
			throw new InvalidOperationException("Production server launch requires an auth token.");
		}

		ServerAPI.SetAuthToken(options.AuthToken);
		NetworkService.IsProd = true;
		Engine.MaxFps = 30;

		try
		{
			BV.Print("Server authenticating...");
			Stopwatch stopwatch = Stopwatch.StartNew();

			APIServerListenResponse listenResponse = await ClientAuthAPI.SendServerListen();
			LogServerListenResponse(listenResponse);

			Root.ServerID = listenResponse.ServerID;
			Root.WorldID = listenResponse.WorldID;

			BV.Print("Listen sent ", stopwatch.ElapsedMilliseconds, "ms");

			// Only download world if local world path as it's already loaded
			if (string.IsNullOrWhiteSpace(options.LocalWorldPath))
			{
				BV.Print("Downloading world...");

				stopwatch.Restart();
				byte[] worldContent = await ServerAPI.DownloadWorld(listenResponse.WorldID);
				BV.Print("World downloaded in ", stopwatch.ElapsedMilliseconds, "ms");
				BV.Print("World bytes: ", worldContent.Length);

				stopwatch.Restart();
				BV.Print("Constructing...");
				await DatamodelLoader.LoadWorldBytes(Root, worldContent, listenResponse.PlacePath);
				BV.Print("Construction finished in ", stopwatch.ElapsedMilliseconds, "ms");
			}

			// Production containers receive their internal bind port explicitly. Do
			// not accidentally bind the public Docker host port returned by an older
			// backend while Docker forwards traffic to the internal port.
			int serverPort = options.ServerPort ?? listenResponse.Port;
			if (serverPort is < 1 or > 65535)
				throw new InvalidOperationException($"Invalid ENet server port: {serverPort}");
			int maxPlayers =
				listenResponse.MaxPlayers > 0 ? listenResponse.MaxPlayers : options.MaxPlayers;
			NetworkService.CreateServer(serverPort, maxPlayers);
		}
		catch (Exception ex)
		{
			BV.PrintErr(ex.ToString());
			Globals.Singleton.Quit();
		}
	}

	private static void LogServerListenResponse(APIServerListenResponse listenResponse)
	{
		BV.Print("BrickVerse Server Info ----");
		BV.Print("Server ID: ", listenResponse.ServerID);
		BV.Print("World ID: ", listenResponse.WorldID);
		BV.Print("Port: ", listenResponse.Port);
		BV.Print("Place path: ", listenResponse.PlacePath);
		BV.Print("Max players: ", listenResponse.MaxPlayers);
		BV.Print("Started at: ", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ"));
		BV.Print("--------------------------");
	}

#if ALLOW_SELFHOST
	private async System.Threading.Tasks.Task StartLocalServerAsync(int port)
	{
		try
		{
			BV.Print("Starting local server on " + port);
			NetworkService.CreateServer(port);

			if (DebugAgent != null)
			{
				await DebugAgent.SendServerReady();
			}
		}
		catch (Exception ex)
		{
			GD.PushError(ex);
			OS.Alert("Local host start failure");
			Globals.Singleton.Quit(true);
		}
	}
#endif

	private async System.Threading.Tasks.Task StartClientAsync(ClientLaunchOptions options)
	{
		if (!string.IsNullOrWhiteSpace(options.AuthToken))
		{
			await StartProductionClientAsync(options.AuthToken);
			return;
		}
#if ALLOW_SELFHOST
		NetworkService.CreateClient(options.LocalAddress, options.LocalPort);
#else
		BV.PrintErr("No auth token provided, cannot start production client.");
#endif
	}

	private async System.Threading.Tasks.Task StartProductionClientAsync(string authToken)
	{
		BV.Print("Connecting to BrickVerse...");
		ClientAuthAPI.SetAuthToken(authToken);

		try
		{
			_clientConnectionInfo = await ClientAuthAPI.SendClientConnect();
			LogClientConnectionInfo(_clientConnectionInfo);

			Root.ServerID = _clientConnectionInfo.ServerID;
			Root.WorldID = _clientConnectionInfo.WorldID;
			Root.Cloudworks.BeginHostedSession(Root.WorldID);
			NetworkService.IsProd = true;

			StartServerStatusPolling();
		}
		catch (Exception ex)
		{
			BV.PrintErr(ex);
			NetworkService.DisconnectSelf(
				ex.Message,
				NetworkService.DisconnectionCodeEnum.ConnectionFailure
			);
		}
	}

	private static void LogClientConnectionInfo(APIClientAuthResponseMessage connectionInfo)
	{
		BV.Print(" ---- BrickVerse Network Info ----");
		BV.Print("Server ID: ", connectionInfo.ServerID);
		BV.Print("World ID: ", connectionInfo.WorldID);
		BV.Print("IP: ", connectionInfo.IP);
		BV.Print("Port: ", connectionInfo.Port);
		BV.Print("Connected at: ", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ"));
		BV.Print("--------------------------");
	}

	private void StartServerStatusPolling()
	{
		_serverStatusPollTimer = new Godot.Timer { OneShot = true };
		AddChild(_serverStatusPollTimer);

		_serverStatusPollTimer.Timeout += PollServerStatus;
		_serverStatusPollTimer.Start(ServerStatusPollIntervalSeconds);
	}

	private async void PollServerStatus()
	{
		if (
			_serverStatusPollTimer == null
			|| _clientConnectionInfo == null
			|| _serverStatusPollInFlight
		)
		{
			return;
		}

		_serverStatusPollInFlight = true;
		try
		{
			APIServerStatus status = await ClientAuthAPI.CheckServerStatus();
			BV.Print(status.Status);

			if (status.Status == "STOPPED" || status.Status == "STOPPING")
			{
				NetworkService.DisconnectSelf(
					$"Server {status.Status.ToLower()} by universe developer.",
					NetworkService.DisconnectionCodeEnum.ConnectionFailure
				);
				_serverStatusPollTimer.QueueFree();
				_serverStatusPollTimer = null;
				return;
			}

			if (status.Status == "STARTED")
			{
				// Integrity authorization is deliberately short-lived. Refresh it only
				// once the server is ready so a long wake-up cannot expire the token.
				_clientConnectionInfo = await ClientAuthAPI.SendClientConnect();
				BV.Print(
					"Server is ready, connecting to ",
					_clientConnectionInfo.IP,
					":",
					_clientConnectionInfo.Port
				);
				TargetServerReady?.Invoke();
				NetworkService.CreateClient(_clientConnectionInfo.IP, _clientConnectionInfo.Port);
				_serverStatusPollTimer.QueueFree();
				_serverStatusPollTimer = null;
				return;
			}
		}
		catch (Exception ex)
		{
			GD.PushError(ex);
		}
		finally
		{
			_serverStatusPollInFlight = false;
			if (_serverStatusPollTimer != null && !NetworkService.IsDisconnected)
				_serverStatusPollTimer.Start(ServerStatusPollIntervalSeconds);
		}
	}

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		if (!IsEmbeddedTest && @event.IsActionPressed("toggle_fullscreen"))
		{
			bool fullscreen = ClientSettingsService.Instance.Get<bool>(
				SharedSettingKeys.Display.Fullscreen
			);
			ClientSettingsService.Instance.Set(SharedSettingKeys.Display.Fullscreen, !fullscreen);
		}

		base._UnhandledKeyInput(@event);
	}

	private BrickVerse.Datamodel.Services.CloudworksService? _menuService;
	public override void _Process(double delta)
	{
		_menuService?.PollTransport();
		if (IsSoloTest && TestModeReady)
		{
			RemoveClosedLocalTestClients();

			if (_localTestClientProcessIds.Count == 0)
			{
				Globals.Singleton.Quit();
			}
		}

		base._Process(delta);
	}

	private void RemoveClosedLocalTestClients()
	{
		foreach (int processId in _localTestClientProcessIds.ToArray())
		{
			if (!OS.IsProcessRunning(processId))
			{
				_localTestClientProcessIds.Remove(processId);
			}
		}
	}

	public void LeaveGame()
	{
		if (_returnToAppShell && (ClientExportRuntime.LoginGameName == null || ClientExportRuntime.HasMenu))
		{
			NetworkService?.DisconnectSelf("Left game");
			Globals.Singleton.SwitchEntry(Globals.AppEntryEnum.MobileUI);
			return;
		}

		if (!IsContained)
		{
			Globals.Singleton.Quit();
			return;
		}

		LeaveGameRequested?.Invoke();
	}

	public void LocalTestStartClient(
		int port = DefaultLocalPort,
		string? viewportRect = null,
		string? debugId = null,
		string? creatorToken = null
	)
	{
		TestClientCount++;

		int testClientId = TestClientCount;
		string executablePath = OS.GetExecutablePath();
		string logDirectory = ProjectSettings.GlobalizePath(LocalTestLogPath);

		if (!DirAccess.DirExistsAbsolute(logDirectory))
		{
			DirAccess.MakeDirRecursiveAbsolute(logDirectory);
		}

		string logFilePath = logDirectory.PathJoin($"{testClientId}.txt");

		List<string> args =
		[
			"--windowed",
			"--log-file",
			logFilePath,
			"-network",
			"client",
			"-id",
			testClientId.ToString(),
			"-ltchild",
			"-port",
			port.ToString(),
		];

		if (!string.IsNullOrWhiteSpace(viewportRect))
		{
			args.Add($"-ltrect={viewportRect}");
		}
		if (!string.IsNullOrWhiteSpace(debugId))
		{
			args.AddRange(["-debug-id", debugId]);
		}
		if (!string.IsNullOrWhiteSpace(creatorToken))
		{
			args.AddRange(["-ctoken", creatorToken]);
		}

		if (Globals.IsInGDEditor)
		{
			args.AddRange(["--remote-debug", "tcp://127.0.0.1:6007"]);
		}

		if (_debugServerAddress != null && _debugServerPort.HasValue)
		{
			args.AddRange(["-debug", $"{_debugServerAddress}:{_debugServerPort.Value}"]);
		}

		args.AddRange(["--rendering-method", RenderingDeviceSwitcher.GetCurrentDriverName()]);
		args.Add("-rmswignore");

		int processId = OS.CreateProcess(executablePath, [.. args]);
		_localTestClientProcessIds.Add(processId);

		BV.Print($"Started new client process with ID {processId}");
	}

	private static void ApplyLocalTestViewport(ClientLaunchOptions options)
	{
		if (options.IsServer)
			return;
		_localTestAttached = string.Equals(
			options.LocalTestPresentation,
			"attached",
			StringComparison.OrdinalIgnoreCase
		);
		if (
			string.Equals(
				options.LocalTestPresentation,
				"windowed",
				StringComparison.OrdinalIgnoreCase
			)
		)
		{
			DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
			DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, false);
			DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, false);
			Vector2I screenSize = DisplayServer.ScreenGetSize();
			Vector2I size = new(
				Math.Min(1280, screenSize.X - 80),
				Math.Min(720, screenSize.Y - 80)
			);
			DisplayServer.WindowSetSize(size);
			DisplayServer.WindowSetPosition((screenSize - size) / 2);
			return;
		}
		if (string.IsNullOrWhiteSpace(options.LocalTestViewportRect))
			return;

		string[] values = options.LocalTestViewportRect.Split(',');
		if (
			values.Length != 4
			|| !int.TryParse(values[0], out int x)
			|| !int.TryParse(values[1], out int y)
			|| !int.TryParse(values[2], out int width)
			|| !int.TryParse(values[3], out int height)
		)
		{
			BV.PrintErr($"Invalid local-test viewport rectangle: {options.LocalTestViewportRect}");
			return;
		}

		ApplyLocalTestViewport(
			new MessageRuntimeViewportRect
			{
				X = x,
				Y = y,
				Width = width,
				Height = height,
			}
		);
	}

	internal static void ApplyLocalTestViewport(MessageRuntimeViewportRect rect)
	{
		if (!_localTestAttached)
			return;
		if (!rect.Visible)
		{
			return;
		}

		DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
		DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, true);
		DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.AlwaysOnTop, false);
		DisplayServer.WindowSetPosition(new Vector2I(rect.X, rect.Y));
		DisplayServer.WindowSetSize(
			new Vector2I(Math.Max(320, rect.Width), Math.Max(240, rect.Height))
		);
	}

	public override void _ExitTree()
	{
		_menuService?.ShutdownTransport();
		NetworkService?.DisconnectSelf("Client closed");
		if (!Globals.IsExiting && !IsEmbeddedTest)
		{
			Root.ForceDelete();
			DatamodelBridge.Free();
		}

		base._ExitTree();
	}

	private sealed class ClientLaunchOptions
	{
		public bool IsClient { get; set; } = true;
		public bool IsServer { get; set; }
		public bool IsSubWorld { get; set; }
		public int MaxPlayers { get; set; } = 32; // Used by server only
		public int? ServerPort { get; set; }

		public string? AuthToken { get; set; } // Auth (Client) / Host (Server) token for production server
		public string? CreatorToken { get; set; }
		public string? WorldEntryPath { get; set; }
		public string? DebugAddress { get; set; }
		public string? DebugId { get; set; }
		public string? LocalTestViewportRect { get; set; }
		public string? LocalTestPresentation { get; set; }
		public string? LocalWorldPath { get; set; }
		public string? PackagePath { get; set; }
		public bool WarmPool { get; set; }
		public string AssignmentFile { get; set; } = "/run/brickverse/assignment.env";

#if ALLOW_SELFHOST
		public string LocalAddress { get; set; } = DefaultLocalAddress;
		public int LocalPort { get; set; } = DefaultLocalPort;
		public string TestUserId { get; set; } = Globals.TestUserIdStart;
		public string? SoloWorldPath { get; set; }
		public int SoloClientCount { get; set; } = 1;
		public string? DebugSpawnPositionText { get; set; }
#endif
	}

	public struct ClientEntryData
	{
		public string? ConnectAddress;
		public int? ConnectPort;
		public string? Token;
		public string? TestUserID;
		public bool? TestIsServer;
		public string? TestWorldPath;
		public string? TestDebugID;
		public bool ReturnToAppShell;
	}
}
