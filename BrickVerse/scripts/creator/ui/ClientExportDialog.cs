// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.IO;
using System.Linq;
using System.Threading;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Creator.Utils;
using BrickVerse.Formats;
using BrickVerse.Schemas.Progress;
using Godot;

namespace BrickVerse.Creator.UI;

public sealed partial class ClientExportDialog : Window
{
	private static ClientExportDialog? _active;
	private CreatorSession _session = null!;
	private bool _building;

	public static void Open()
	{
		if (_active != null && GodotObject.IsInstanceValid(_active))
		{
			_active.GrabFocus();
			return;
		}
		if (CreatorService.CurrentSession is not CreatorSession session)
			return;
		_active = new() { _session = session, Theme = CreatorService.Interface.Theme, Title = "Export client", MinSize = new(720, 480), Exclusive = true, Transient = true };
		CreatorService.Interface.AddChild(_active);
		_active.PopupCenteredClamped(new Vector2I(980, 700));
	}

	public override void _Ready()
	{
		CloseRequested += () => { if (!_building) QueueFree(); };
		MarginContainer margin = new();
		foreach (string edge in new[] { "left", "right", "top", "bottom" })
			margin.AddThemeConstantOverride("margin_" + edge, 20);
		var surface = new PanelContainer();
		AddChild(surface);
		surface.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		surface.AddChild(margin);
		VBoxContainer panel = new();
		panel.AddThemeConstantOverride("separation", 10);
		margin.AddChild(panel);
		panel.AddChild(new Label { Text = "Export client", ThemeTypeVariation = "CreatorSection" });
		panel.AddChild(new Label { Text = _session.Metadata.ProjectName + "  /  Desktop distribution", ThemeTypeVariation = "CreatorMutedLabel" });
		panel.AddChild(new HSeparator());
		HBoxContainer body = new() { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
		panel.AddChild(body);
		body.AddThemeConstantOverride("separation", 18);
		var sidebar = new VBoxContainer { CustomMinimumSize = new(192, 0) };
		body.AddChild(sidebar);
		sidebar.AddChild(new Label { Text = "Build target", ThemeTypeVariation = "CreatorDockHeaderLabel" });
		var targets = new ExportChoices { Vertical = true };
		targets.Choice("monitor", "Windows", "Windows desktop runtime");
		targets.Choice("monitor", "macOS", "macOS application bundle");
		targets.Choice("monitor", "Linux", "Linux desktop runtime");
		targets.Choice("package", "Package only", "Portable .bvxlo without a player");
		sidebar.AddChild(targets);
		sidebar.AddChild(new Control { SizeFlagsVertical = Control.SizeFlags.ExpandFill });
		var summary = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
		sidebar.AddChild(summary);
		var runtimeState = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, ThemeTypeVariation = "CreatorMutedLabel" };
		sidebar.AddChild(runtimeState);
		var pages = new TabContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		body.AddChild(pages);
		VBoxContainer Page(string label)
		{
			var page = new ScrollContainer { Name = label, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
			pages.AddChild(page);
			var stack = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
			stack.AddThemeConstantOverride("separation", 10);
			stack.AddChild(new Control { CustomMinimumSize = new(0, 6) });
			page.AddChild(stack);
			return stack;
		}
		var settings = Page("General");
		var runtime = Page("Runtime");
		var signingPage = Page("Signing");
		var assetsPage = Page("Assets");
		var distribution = Page("Stores");
		var rules = Page("Access");
		var heading = new Label { Text = "Exported World Policies", ThemeTypeVariation = "CreatorSection" };
		rules.AddChild(heading);
		var access = new Label { Text = "Checking your account…", AutowrapMode = TextServer.AutowrapMode.WordSmart };
		rules.AddChild(access);
		var accountActions = new HBoxContainer();
		rules.AddChild(accountActions);
		var verify = new Button { Text = "Verify identity", Visible = false };
		verify.Pressed += () => OS.ShellOpen("https://brickverse.gg/giv");
		var refresh = new Button { Text = "Check again" };
		accountActions.AddChild(verify);
		accountActions.AddChild(refresh);
		var policyText = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
		rules.AddChild(policyText);
		var agree = new CheckBox { Text = "I agree to the Exported World Policies for this build", Disabled = true };
		rules.AddChild(agree);
		string policyVersion = "";
		string account = "";
		async void LoadPolicy()
		{
			agree.ButtonPressed = false;
			agree.Disabled = refresh.Disabled = true;
			verify.Visible = false;
			policyText.Text = "";
			access.Text = "Checking your account…";
			try
			{
				account = CreatorAPI.UserID;
				using var response = await CreatorAPI.GetAuthenticatedJson("/v3/creator/exports/policy");
				if (!IsInstanceValid(this) || !IsInsideTree()) return;
				var data = response.RootElement;
				policyVersion = data.GetProperty("version").GetString()!;
				heading.Text = "Exported World Policies   ·   " + policyVersion;
				policyText.Text = data.GetProperty("policy").GetString()!;
				verify.Visible = !data.GetProperty("verified").GetBoolean();
				agree.Disabled = verify.Visible || !data.GetProperty("available").GetBoolean();
				access.Text = verify.Visible ? "An active ID-verified account with publishing access is required. Verify your ID, then check again."
					: agree.Disabled ? "Export signing is currently unavailable."
					: "ID verified   ·   " + CreatorAPI.Username + "   ·   Each build requires online authorization.";
			}
			catch (Exception)
			{
				if (IsInstanceValid(access)) access.Text = "Unable to confirm export access. Check your connection and Creator sign-in, then retry.";
			}
			finally { if (IsInstanceValid(refresh)) refresh.Disabled = false; }
		}
		refresh.Pressed += LoadPolicy;
		var mode = new ExportChoices();
		mode.Choice("box", "Offline", "Run locally without an account");
		mode.Choice("cloud", "BrickVerse", "Managed servers and account authentication");
		mode.Choice("network", "Own server", "Use secure WebSockets or UDP with DTLS");
		AddField(settings, "Networking", mode);
		var connection = new VBoxContainer();
		settings.AddChild(connection);
		var endpoint = new LineEdit { PlaceholderText = "wss://play.example.com/game   or   dtls://play.example.com:24221" };
		AddField(connection, "Game server endpoint", endpoint);
		var channel = new ExportChoices();
		channel.Choice("package", "Direct", "Distribute your build yourself");
		channel.Choice("globe", "Steam", "Generate a SteamPipe build definition");
		channel.Choice("layers", "Epic Games", "Generate an Epic BuildPatchTool upload script");
		AddField(distribution, "Distribution channel", channel);
		var storeHelp = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
		distribution.AddChild(storeHelp);
		VBoxContainer Group()
		{
			var group = new VBoxContainer();
			group.AddThemeConstantOverride("separation", 8);
			distribution.AddChild(group);
			return group;
		}
		LineEdit StoreField(VBoxContainer group, string title)
		{
			var input = new LineEdit();
			AddField(group, title, input);
			return input;
		}
		var publicPage = Group();
		var app = StoreField(publicPage, "Steam App ID");
		var appLabel = publicPage.GetChild<Label>(0);
		var epicPage = Group();
		var slug = StoreField(epicPage, "Epic store page slug  ·  optional");
		slug.PlaceholderText = "my-game";
		var upload = new CheckButton { Text = "Generate upload files" };
		distribution.AddChild(upload);
		var steam = Group();
		var depot = StoreField(steam, "Depot ID");
		var epic = Group();
		var org = StoreField(epic, "Organization ID");
		var product = StoreField(epic, "Product ID");
		var artifact = StoreField(epic, "Artifact ID");
		var native = Group();
		var integrate = new CheckButton { Text = "Include native platform SDK   ·   Windows x64" };
		native.AddChild(integrate);
		var bridgeGroup = new VBoxContainer();
		string detectedSteam = Path.GetFullPath(ProjectSettings.GlobalizePath("res://../bin/store-165/build/Release"));
		bool hasSteam = File.Exists(Path.Combine(detectedSteam, "BrickVerseStore.dll")) &&
			File.Exists(Path.Combine(detectedSteam, "steam_api64.dll"));
		native.AddChild(bridgeGroup);
		var bridge = DirectoryField(bridgeGroup, "Compiled store bridge folder", "");
		bridgeGroup.Visible = false;
		integrate.Toggled += enabled => bridgeGroup.Visible = enabled;
		var sdk = new Button { Icon = ExportChoices.Icon("globe") };
		native.AddChild(sdk);
		sdk.Pressed += () => OS.ShellOpen(channel.Selected == 1
			? "https://partner.steamgames.com/downloads/list"
			: "https://onlineservices.epicgames.com/en-US/sdk");
		var portal = new Button { Text = "Open partner dashboard", Icon = ExportChoices.Icon("globe") };
		native.AddChild(portal);
		portal.Pressed += () => OS.ShellOpen(channel.Selected == 1 ? "https://partner.steamgames.com/" : "https://dev.epicgames.com/portal/");
		void UpdateChannel()
		{
			publicPage.Visible = channel.Selected == 1;
			appLabel.Text = upload.ButtonPressed || integrate.ButtonPressed
				? "Steam App ID  ·  required" : "Steam App ID  ·  optional for local builds";
			epicPage.Visible = channel.Selected == 2;
			upload.Visible = channel.Selected != 0;
			upload.Text = channel.Selected == 1 ? "Generate SteamPipe VDF" : "Generate Epic upload script";
			steam.Visible = channel.Selected == 1 && upload.ButtonPressed;
			epic.Visible = channel.Selected == 2 && upload.ButtonPressed;
			sdk.Text = channel.Selected == 1 ? "Steamworks SDK downloads   ·   Sign in" : "Get the free Epic Online Services SDK";
			if (channel.Selected == 0) integrate.ButtonPressed = false;
			if (channel.Selected == 1 && hasSteam && bridge.Text.Length == 0) bridge.Text = detectedSteam;
			if (channel.Selected != 1 && bridge.Text == detectedSteam) bridge.Text = "";
			integrate.Text = channel.Selected == 1 && hasSteam && bridge.Text == detectedSteam
				? "Include Steamworks 1.65   ·   Windows x64   ·   Detected"
				: "Include native platform SDK   ·   Windows x64";
			native.Visible = channel.Selected != 0;
			integrate.Disabled = targets.Selected != 0;
			if (integrate.Disabled) integrate.ButtonPressed = false;
			storeHelp.Text = channel.Selected != 0 && !upload.ButtonPressed && !integrate.ButtonPressed
				? "Local build. No SDK or partner credentials required. Add a public store page to expose its link to your game."
				: channel.Selected != 0 && !upload.ButtonPressed
				? "Native integration uses your compiled SDK bridge. Publishing credentials stay outside the game."
				: channel.Selected switch
			{
				1 => "Build a SteamPipe VDF beside the game. Review it before uploading with SteamCMD.",
				2 => "Generate a BuildPatchTool upload script. Supply publishing credentials only when running it.",
				_ => "Export a playable folder and ZIP, or select Package only for a portable world."
			};
			summary.Text = new[] { "Direct", "Steam", "Epic Games" }[channel.Selected] + "  /  " +
				new[] { "Offline", "BrickVerse", "Own server" }[mode.Selected];
		}
		bridge.TextChanged += _ => integrate.Text = channel.Selected == 1 && hasSteam && bridge.Text == detectedSteam
			? "Include Steamworks 1.65   ·   Windows x64   ·   Detected"
			: "Include native platform SDK   ·   Windows x64";
		channel.Changed += UpdateChannel;
		upload.Toggled += _ => UpdateChannel();
		integrate.Toggled += _ => UpdateChannel();
		var menuFirst = new CheckButton { Text = "Cloudworks • launch menu before matchmaking", Visible = false };
		settings.AddChild(menuFirst);
		Label modeHelp = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
		settings.AddChild(modeHelp);
		void UpdateMode()
		{
			UpdateChannel();
			connection.Visible = mode.Selected == 2;
			menuFirst.Visible = mode.Selected == 1;
			modeHelp.Text = mode.Selected == 0
			? "Local gameplay with packaged assets. Server scripts are excluded."
			: mode.Selected == 2 ? "Call Cloudworks:ConnectAsync() from your menu. Use DTLS for time-sensitive inputs or WebSockets for ordered messages. Your server handles authentication and game rules."
			: menuFirst.ButtonPressed ? "Sign in, then run packaged client scripts. Call Cloudworks from your menu to join a server. The project must be published."
			: "Uses BrickVerse authentication and hosted game servers.";
		}
		menuFirst.Toggled += _ => UpdateMode();
		mode.Changed += UpdateMode;
		UpdateMode();
		LineEdit name = new() { Text = string.Join("_", _session.Metadata.ProjectName.Split(Path.GetInvalidFileNameChars())) };
		AddField(settings, "Product name", name);
		LineEdit version = new() { Text = "1.0.0" };
		AddField(settings, "Build version", version);
		LineEdit output = DirectoryField(settings, "Output directory", OS.GetSystemDir(OS.SystemDir.Documents).PathJoin("BrickVerse Builds"));
		var automatic = new CheckButton { Text = "Manage client runtime automatically", ButtonPressed = true };
		runtime.AddChild(automatic);
		var templateHelp = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
		runtime.AddChild(templateHelp);
		var install = new Button { Text = "Download or update stable runtime" };
		runtime.AddChild(install);
		var custom = new VBoxContainer { Visible = false };
		runtime.AddChild(custom);
		LineEdit template = DirectoryField(custom, "Local runtime override", "");
		automatic.Toggled += enabled => { custom.Visible = !enabled; install.Visible = enabled; };
		CheckBox signing = new() { Text = "Sign build" };
		signingPage.AddChild(signing);
		LineEdit tool = new() { PlaceholderText = "signtool, codesign or gpg (or full path)" };
		AddField(signingPage, "Signing tool", tool);
		LineEdit identity = new() { PlaceholderText = "Certificate thumbprint / signing identity / GPG key" };
		AddField(signingPage, "Signing identity", identity);
		Label signingHelp = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
		signingPage.AddChild(signingHelp);
		var detect = new Button { Text = "Detect signing tool" };
		signingPage.AddChild(detect);
		var setup = new Button { Text = "Get signing tools", TooltipText = "Open the platform provider’s download page" };
		setup.Pressed += () => OS.ShellOpen(targets.Selected switch
		{
			0 => "https://developer.microsoft.com/windows/downloads/windows-sdk/",
			1 => "https://developer.apple.com/xcode/",
			_ => "https://gnupg.org/download/",
		});
		signingPage.AddChild(setup);
		var signingDetails = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, ThemeTypeVariation = "CreatorMutedLabel" };
		signingPage.AddChild(signingDetails);
		Button discover = new() { Text = "Scan required assets" };
		assetsPage.AddChild(discover);
		Label assetSummary = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart, Text = "Assets are discovered automatically when building." };
		assetsPage.AddChild(assetSummary);
		PackedFormat.EnsureManualAssetsFile(_session.ProjectFolderPath);
		string manualPath = Path.Combine(_session.BVProjectFolderPath, PackedFormat.ManualAssetsFileName);
		TextEdit manual = new()
		{
			Text = File.ReadAllText(manualPath),
			CustomMinimumSize = new Vector2(0, 100),
			PlaceholderText = "[{\"type\":\"Mesh\",\"id\":\"123\"}]"
		};
		AddField(assetsPage, "Additional assets (JSON)", manual);
		void SaveManualAssets()
		{
			using var json = System.Text.Json.JsonDocument.Parse(manual.Text);
			if (json.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
				throw new InvalidDataException("Additional assets must be a JSON array.");
			File.WriteAllText(manualPath, manual.Text);
		}
		discover.Pressed += () =>
		{
			try
			{
				Tabs.Singleton.SaveAll();
				SaveManualAssets();
				var assets = PackedFormat.DiscoverPackagedAssets(_session.ProjectFolderPath);
				assetSummary.Text = $"{assets.Count} assets discovered\n" + string.Join(", ", assets.GroupBy(a => a.Type).Select(g => $"{g.Key}: {g.Count()}"));
			}
			catch (Exception ex) { assetSummary.Text = ex.Message; }
		};
		void UpdateTarget()
		{
			int selected = targets.Selected;
			if (selected == 3) channel.Select(0);
			UpdateChannel();
			pages.SetTabDisabled(4, selected == 3);
			pages.SetTabDisabled(1, selected == 3);
			pages.SetTabDisabled(2, selected == 3);
			if (selected == 3) pages.CurrentTab = 0;
			template.Text = "";
			identity.Text = "";
			signing.ButtonPressed = false;
			string? local = ExportRuntime.Installed(selected);
			runtimeState.Text = selected == 3 ? "Portable payload" : local == null ? "Runtime downloads on build" : "Runtime installed";
			templateHelp.Text = local ?? "Creator will fetch the stable runtime from BrickVerse on the first build. No separate template is required.";
			tool.Text = ExportRuntime.SigningTool(selected);
			signingDetails.Text = tool.Text.Length > 0 ? "Tool detected on this computer." : "No local signing tool found. Unsigned builds are available.";
			identity.PlaceholderText = selected == 0 ? "Automatic certificate selection" : selected == 1 ? "Developer ID Application identity" : "GPG key ID";
			signing.Disabled = selected == 3;
			signingHelp.Text = selected switch
			{
				0 => "Windows: Authenticode with SHA-256 and timestamping. Requires SignTool and a certificate in the Windows certificate store.",
				1 => "macOS: signs the completed .app using a local codesign identity on macOS.",
				2 => "Linux: creates a detached GPG signature for the distribution archive.",
				_ => "Exports the portable game payload alone."
			};
		}
		detect.Pressed += () =>
		{
			tool.Text = ExportRuntime.SigningTool(targets.Selected);
			signingDetails.Text = tool.Text.Length == 0 ? "Tool unavailable. Install the platform SDK or enter its path." : "Detected " + tool.Text;
		};
		targets.Changed += UpdateTarget;
		targets.Select(OS.GetName() == "macOS" ? 1 : OS.GetName() == "Linux" ? 2 : 0);
		UpdateTarget();
		ProgressBar progress = new() { ShowPercentage = true };
		panel.AddChild(progress);
		Label status = new() { Text = "Ready to build", AutowrapMode = TextServer.AutowrapMode.WordSmart };
		panel.AddChild(status);
		Button build = new() { Icon = ExportChoices.Icon("package"), Text = "Build client", CustomMinimumSize = new Vector2(0, 42) };
		var actions = new HBoxContainer();
		panel.AddChild(actions);
		var cancel = new Button { Text = "Cancel download", Visible = false };
		actions.AddChild(cancel);
		var saveProfile = new Button { Text = "Save profile", Icon = ExportChoices.Icon("folder"),
			TooltipText = "Save project export settings on this computer" };
		actions.AddChild(saveProfile);
		string configPath = "user://export-" + _session.ProjectFolderPath.Sha256Text() + ".cfg";
		var fields = new (string key, LineEdit field)[]
		{
			("name", name), ("version", version), ("output", output), ("app", app), ("slug", slug), ("depot", depot),
			("org", org), ("product", product), ("artifact", artifact), ("bridge", bridge), ("endpoint", endpoint),
			("template", template), ("tool", tool), ("identity", identity),
		};
		var config = new ConfigFile();
		if (config.Load(configPath) == Error.Ok)
		{
			targets.Select(config.GetValue("build", "target", targets.Selected).AsInt32());
			mode.Select(config.GetValue("build", "mode", 0).AsInt32());
			channel.Select(config.GetValue("build", "channel", 0).AsInt32());
			menuFirst.ButtonPressed = config.GetValue("build", "menu", false).AsBool();
			automatic.ButtonPressed = config.GetValue("build", "automatic", true).AsBool();
			signing.ButtonPressed = config.GetValue("build", "sign", false).AsBool();
			upload.ButtonPressed = config.GetValue("build", "upload", true).AsBool();
			integrate.ButtonPressed = config.GetValue("build", "sdk", false).AsBool();
			foreach (var pair in fields)
				pair.field.Text = config.GetValue("fields", pair.key, pair.field.Text).AsString();
			UpdateChannel();
			status.Text = "Loaded saved project profile";
		}
		saveProfile.Pressed += () =>
		{
			if (_building) return;
			config.SetValue("build", "target", targets.Selected);
			config.SetValue("build", "mode", mode.Selected);
			config.SetValue("build", "channel", channel.Selected);
			config.SetValue("build", "menu", menuFirst.ButtonPressed);
			config.SetValue("build", "automatic", automatic.ButtonPressed);
			config.SetValue("build", "sign", signing.ButtonPressed);
			config.SetValue("build", "sdk", integrate.ButtonPressed);
			config.SetValue("build", "upload", upload.ButtonPressed);
			foreach (var pair in fields) config.SetValue("fields", pair.key, pair.field.Text);
			status.Text = config.Save(configPath) == Error.Ok ? "Saved project profile locally" : "Could not save profile";
		};
		actions.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
		var reveal = new Button { Text = "Open output folder" };
		reveal.Pressed += () => { if (Directory.Exists(output.Text)) OS.ShellOpen(Path.GetFullPath(output.Text)); else status.Text = "Build first to create the output folder."; };
		actions.AddChild(reveal);
		build.ThemeTypeVariation = "CreatorPrimaryButton";
		build.CustomMinimumSize = new(162, 36);
		actions.AddChild(build);
		void UpdateConsent()
		{
			build.Text = agree.ButtonPressed ? "Build client" : "Review policies";
			build.Disabled = _building || (!agree.ButtonPressed && pages.CurrentTab == 5);
		}
		agree.Toggled += _ => UpdateConsent();
		pages.TabChanged += _ => UpdateConsent();
		UpdateConsent();
		LoadPolicy();
		CancellationTokenSource? downloading = null;
		cancel.Pressed += () => downloading?.Cancel();
		void Busy(bool value)
		{
			_building = saveProfile.Disabled = build.Disabled = install.Disabled = value;
			UpdateConsent();
			body.ProcessMode = value ? ProcessModeEnum.Disabled : ProcessModeEnum.Inherit;
			foreach (Button button in targets.GetChildren()) button.Disabled = value;
		}
		async System.Threading.Tasks.Task<string> Download(int target)
		{
			using var source = new CancellationTokenSource();
			downloading = source;
			cancel.Visible = true;
			try
			{
				var path = await ExportRuntime.Download(target, new Progress<string>(message => { if (!source.IsCancellationRequested && downloading == source) status.Text = message; }), source.Token);
				templateHelp.Text = path;
				runtimeState.Text = "Runtime installed";
				return path;
			}
			finally { cancel.Visible = false; downloading = null; }
		}
		install.Pressed += async () =>
		{
			if (_building) return;
			Busy(true);
			try { status.Text = "Installed " + await Download(targets.Selected); }
			catch (Exception ex) { status.Text = ex.Message; }
			finally { Busy(false); }
		};
		build.Pressed += async () =>
		{
			if (_building) return;
			if (!agree.ButtonPressed || agree.Disabled || account != CreatorAPI.UserID)
			{
				pages.CurrentTab = 5;
				if (account != CreatorAPI.UserID) LoadPolicy();
				return;
			}
			ExportAuthorization? authorization = null;
			string outcome = "FAILED";
			Busy(true);
			progress.Value = 0;
			try
			{
				Tabs.Singleton.SaveAll();
				SaveManualAssets();
				int target = targets.Selected;
				var profile = new DistributionProfile(channel.Selected, app.Text.Trim(), depot.Text.Trim(),
					org.Text.Trim(), product.Text.Trim(), artifact.Text.Trim(), integrate.ButtonPressed ? bridge.Text.Trim() : "",
					mode.Selected == 2 ? endpoint.Text.Trim() : null, upload.ButtonPressed, slug.Text.Trim());
				if (channel.Selected != 0 && integrate.ButtonPressed && profile.Bridge == "")
					throw new InvalidDataException("Choose the compiled store bridge folder.");
				profile.Validate(target, version.Text);
				long menuWorld = mode.Selected == 1 && menuFirst.ButtonPressed ? _session.Metadata.WorldId : 0;
				if (mode.Selected == 1 && menuFirst.ButtonPressed && menuWorld <= 0)
					throw new InvalidOperationException("Publish the project before building a Cloudworks menu.");
				if (string.IsNullOrWhiteSpace(output.Text)) throw new InvalidOperationException("Choose an output directory.");
				status.Text = "Authorizing export…";
				authorization = await ExportAuthorization.Begin(policyVersion, _session.Metadata.WorldId,
					target, profile.StoreName, mode.Selected, version.Text);
				Directory.CreateDirectory(output.Text);
				string path = target == 3 ? "" : automatic.ButtonPressed
					? ExportRuntime.Installed(target) ?? await Download(target)
					: template.Text;
				var report = new Progress<LoadOverlayProgress>(p =>
				{
					status.Text = p.Status;
					progress.Value = p.Total > 0 ? 100.0 * p.Current / p.Total : 0;
				});
				string result = await ClientDistributionBuilder.BuildAsync(authorization,
					_session.ProjectFolderPath, output.Text, path, name.Text, version.Text,
					mode.Selected == 1 ? ClientExportMode.Online : ClientExportMode.Offline, target, signing.ButtonPressed && target != 3,
					tool.Text, identity.Text, report, menuWorld, profile);
				progress.Value = 100;
				outcome = "COMPLETED";
				status.Text = "Build complete: " + result;

			}
			catch (OperationCanceledException) { outcome = "CANCELED"; status.Text = "Download canceled."; }
			catch (Exception ex) { status.Text = "Build failed: " + ex.Message; }
			finally
			{
				if (authorization != null && !await authorization.Finish(outcome))
					status.Text += "   ·   Outcome report pending confirmation.";
				agree.ButtonPressed = false;
				Busy(false);
				LoadPolicy();
			}
		};
	}

	private static void AddField(VBoxContainer parent, string title, Control field)
	{
		parent.AddChild(new Label { Text = title, ThemeTypeVariation = "CreatorDockHeaderLabel" });
		parent.AddChild(field);
	}

	private LineEdit DirectoryField(VBoxContainer parent, string title, string value)
	{
		HBoxContainer row = new();
		LineEdit field = new() { Text = value, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		row.AddChild(field);
		Button browse = new() { Icon = ExportChoices.Icon("folder-open"), Text = "Browse" };
		row.AddChild(browse);
		AddField(parent, title, row);
		browse.Pressed += () =>
		{
			FileDialog dialog = new() { FileMode = FileDialog.FileModeEnum.OpenDir, Access = FileDialog.AccessEnum.Filesystem, UseNativeDialog = true };
			AddChild(dialog);
			dialog.DirSelected += path => { field.Text = path; dialog.QueueFree(); };
			dialog.Canceled += dialog.QueueFree;
			dialog.PopupCenteredRatio(0.7f);
		};
		return field;
	}
}
