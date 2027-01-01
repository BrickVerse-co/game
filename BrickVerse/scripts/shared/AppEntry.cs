// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using BrickVerse.Client;
using BrickVerse.DocsGen;
using BrickVerse.Formats;
using Godot;
using static BrickVerse.Shared.Globals;
#if DEBUG
using BrickVerse.DatamodelTest;
#endif

namespace BrickVerse.Shared;

public partial class AppEntry : Node
{
	internal static bool ShouldOpenAppShell(
		bool usesMobileUI,
		bool isStandaloneClientShell,
		IReadOnlyDictionary<string, string> args
	) => (usesMobileUI || isStandaloneClientShell)
		&& !(args.TryGetValue("token", out string? token) && !string.IsNullOrWhiteSpace(token))
		&& !(args.TryGetValue("network", out string? mode)
			&& mode.Equals("server", StringComparison.OrdinalIgnoreCase));

	public override async void _Ready()
	{
		Dictionary<string, string> cmdargs = ReadCmdArgs();
		// The Android HTTP bridge must survive shell/game transitions and also
		// exist for direct token launches that never construct MobileUI.
#if MOBILE
		if (OS.HasFeature("android"))
			BrickVerse.Mobile.Utils.MobileAuthBrowser.GetOrCreate();
#endif
		bool isApiRefGen = cmdargs.ContainsKey("genapi");
		bool isCreator = cmdargs.ContainsKey("creator");
		bool isLtChild = cmdargs.ContainsKey("ltchild");
		bool isSolo = cmdargs.ContainsKey("solo");
		bool hasOnlyStartupSwitches =
			cmdargs.Count == 0
			|| cmdargs.Keys.All(static key =>
				key.Equals("console", StringComparison.OrdinalIgnoreCase)
			);
		bool isStandaloneClientShell =
			OS.HasFeature("client")
			&& !Globals.IsServerBuild
			&& !OS.HasFeature("creator")
			&& !OS.HasFeature("renderer")
			&& !isCreator
			&& hasOnlyStartupSwitches;

		if (cmdargs.TryGetValue("wait", out string? waitTime))
		{
			await Singleton.WaitAsync(float.Parse(waitTime));
		}

		if (isApiRefGen && IsInGDEditor)
		{
			BV.Print("Generating references...");
			APIReferenceGenerator.GenerateRefFile();
			BV.Print("Completed! Exiting...");
			Globals.Singleton.Quit();
			return;
		}

#if DEBUG
		// Datamodel test block
		bool isDMTest = cmdargs.ContainsKey("dmtest");
		if (isDMTest)
		{
			DatamodelTestEntry dt = new();
			AddChild(dt);
			try
			{
				await dt.Entry();
			}
			catch (Exception ex)
			{
				BV.PrintErr(ex);
				Singleton.Quit(force: true, code: 1);
			}
			return;
		}
#endif

		AppEntryEnum entry = AppEntryEnum.Client;
		if (OS.HasFeature("client"))
		{
			entry = AppEntryEnum.Client;
		}
		if (OS.HasFeature("creator") || isCreator)
		{
			entry = AppEntryEnum.Creator;
		}
		cmdargs.TryGetValue("package", out string? configuredPackage);
		string? packagedPath = ClientExportRuntime.ResolvePackagePath(configuredPackage);
		ClientExportManifest? manifest = null;
		if (!isCreator && !OS.HasFeature("creator") && packagedPath != null)
		{
			string path = ProjectSettings.GlobalizePath(packagedPath);
			try { manifest = await System.Threading.Tasks.Task.Run(() => ClientExportRuntime.ReadManifest(path)); }
			catch (Exception)
			{
				OS.Alert("This game package is unsigned, damaged, or from an older version of BrickVerse. Get an updated copy from the publisher.", "Unable to verify game");
				GetTree().Quit(1);
				return;
			}
		}
		ClientExportRuntime.LoginGameName = manifest?.Mode == ClientExportMode.Online
			? manifest.ProductName : null;
		ClientExportRuntime.LoginWorldId = manifest?.OnlineWorldId ?? 0;
		bool offlinePackage = manifest?.Mode == ClientExportMode.Offline;
		ClientExportRuntime.HasMenu = manifest is { Mode: ClientExportMode.Online, MenuWorldId: > 0 };
		if (!offlinePackage && ShouldOpenAppShell(Globals.UsesMobileUI || ClientExportRuntime.LoginGameName != null, isStandaloneClientShell, cmdargs))
		{
			entry = AppEntryEnum.MobileUI;
		}
		if (OS.HasFeature("renderer"))
		{
			entry = AppEntryEnum.Renderer;
		}

		if (isSolo)
		{
			entry = AppEntryEnum.Client;
		}

		if (isLtChild)
		{
			entry = AppEntryEnum.Client;
		}

		Callable
			.From(() =>
			{
				try
				{
					Node app = Globals.Singleton.SwitchEntry(entry);

					if (app is ClientEntry ce)
					{
						ce.Entry();
					}
				}
				catch (Exception ex)
				{
					BV.PrintErr("AppEntry: SwitchEntry/startup failed.");
					BV.PrintErr(ex.ToString());
				}
				finally
				{
					QueueFree();
				}
			})
			.CallDeferred();
	}
}
