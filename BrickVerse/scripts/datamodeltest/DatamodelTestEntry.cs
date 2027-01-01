using System;
using System.IO;
using System.Threading.Tasks;
using BrickVerse.Client;
using BrickVerse.Client.Settings;
using BrickVerse.Client.Settings.Appliers;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Services;
using BrickVerse.Formats;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.DatamodelTest;

public partial class DatamodelTestEntry : Node3D
{
	private const float TestTimeoutSec = 30;
	public World Root = null!;
	public NetworkService NetworkService { get; private set; } = null!;
	public static bool IsTesting { get; private set; } = false;

	public DatamodelTestEntry()
	{
		Root = Globals.LoadInstance<World>();
	}

	public async Task Entry()
	{
		// Fallsafe so test doesn't last forever
		BV.CallDeferred(async () =>
		{
			await Globals.Singleton.WaitAsync(TestTimeoutSec);
			Globals.Singleton.Quit(true, 1);
		});

		var cmdargs = Globals.ReadCmdArgs();

		// Setup essentials
		ClientSettingsService settings = new() { Name = "ClientSettings" };
		AddChild(settings, true, InternalMode.Front);

		// Use init flow in case it can be stopped by Rendering device switcher
		settings.Init();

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

		DatamodelBridge bridge = new() { Name = "DatamodelBridge" };
		AddChild(bridge, true);

		NetworkService networkService = new() { Name = "NetworkService" };
		NetworkService = networkService;

		networkService.Attach(Root);
		networkService.IsServer = true;
		networkService.NetworkParent = Root;

		AddChild(Root.GDNode, true);
		Root.Root = Root;
		Root.World3D = GetWorld3D();
		Root.InitEntry();

		bridge.Attach(Root);
		World.Current = Root;

		Root.Setup();

		IsTesting = true;
#if CREATOR
		string placeFilePath = Path.Combine(Path.GetTempPath(), $"bv_test_{Guid.NewGuid():N}.zip");
		try
		{
			await PackedFormat.PackProjectToFile(cmdargs["proj"], placeFilePath);
			PackedFormat.LoadPackedWorldFile(Root, placeFilePath);
		}
		finally { File.Delete(placeFilePath); }
#else
		// Standalone clients can load packed worlds but do not ship the project packer.
		if (!File.Exists(cmdargs["proj"]))
			throw new FileNotFoundException("Standalone tests require a packed world.", cmdargs["proj"]);
		await Task.CompletedTask;
		PackedFormat.LoadPackedWorldFile(Root, cmdargs["proj"]);
#endif

		networkService.CreateServer();
	}
}
