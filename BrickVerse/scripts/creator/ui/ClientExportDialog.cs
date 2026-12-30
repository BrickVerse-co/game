// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.IO;
using System.Linq;
using BrickVerse.Datamodel.Creator;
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
		_active = new() { _session = session, Title = "Export Client", Exclusive = true, Transient = true };
		CreatorService.Interface.AddChild(_active);
		_active.PopupCentered(new Vector2I(860, 680));
	}

	public override void _Ready()
	{
		CloseRequested += () => { if (!_building) QueueFree(); };
		MarginContainer margin = new();
		foreach (string edge in new[] { "left", "right", "top", "bottom" })
			margin.AddThemeConstantOverride("margin_" + edge, 20);
		AddChild(margin);
		margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		VBoxContainer panel = new();
		panel.AddThemeConstantOverride("separation", 10);
		margin.AddChild(panel);
		panel.AddChild(new Label { Text = "CLIENT BUILD SETTINGS", ThemeTypeVariation = "HeaderLarge" });
		HBoxContainer body = new() { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
		panel.AddChild(body);
		ItemList targets = new() { CustomMinimumSize = new Vector2(180, 0) };
		foreach (string target in new[] { "Windows", "macOS", "Linux", "Package only (.BVXLO)" })
			targets.AddItem(target);
		body.AddChild(targets);
		ScrollContainer scroll = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		body.AddChild(scroll);
		VBoxContainer settings = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		settings.AddThemeConstantOverride("separation", 8);
		scroll.AddChild(settings);
		OptionButton mode = new();
		mode.AddItem("Offline / No account");
		mode.AddItem("Online / BrickVerse account required");
		AddField(settings, "Service mode", mode);
		Label modeHelp = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
		settings.AddChild(modeHelp);
		void UpdateMode() => modeHelp.Text = mode.Selected == 0
			? "Local gameplay with packaged assets. Server scripts are excluded."
			: "Uses BrickVerse authentication and hosted game servers.";
		mode.ItemSelected += _ => UpdateMode();
		UpdateMode();
		LineEdit name = new() { Text = string.Join("_", _session.Metadata.ProjectName.Split(Path.GetInvalidFileNameChars())) };
		AddField(settings, "Product name", name);
		LineEdit version = new() { Text = "1.0.0" };
		AddField(settings, "Build version", version);
		LineEdit output = DirectoryField(settings, "Output directory", "");
		LineEdit template = DirectoryField(settings, "Extracted BrickVerse client template", "");
		Label templateHelp = new() { Text = "Select a matching engine-version desktop client distribution, including its runtime files.", AutowrapMode = TextServer.AutowrapMode.WordSmart };
		settings.AddChild(templateHelp);
		CheckBox signing = new() { Text = "Sign build" };
		settings.AddChild(signing);
		LineEdit tool = new() { PlaceholderText = "signtool, codesign or gpg (or full path)" };
		AddField(settings, "Signing tool", tool);
		LineEdit identity = new() { PlaceholderText = "Certificate thumbprint / signing identity / GPG key" };
		AddField(settings, "Signing identity", identity);
		Label signingHelp = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
		settings.AddChild(signingHelp);
		Button discover = new() { Text = "Scan required assets" };
		settings.AddChild(discover);
		Label assetSummary = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart, Text = "Assets are discovered automatically when building." };
		settings.AddChild(assetSummary);
		PackedFormat.EnsureManualAssetsFile(_session.ProjectFolderPath);
		string manualPath = Path.Combine(_session.BVProjectFolderPath, PackedFormat.ManualAssetsFileName);
		TextEdit manual = new()
		{
			Text = File.ReadAllText(manualPath),
			CustomMinimumSize = new Vector2(0, 100),
			PlaceholderText = "[{\"type\":\"Mesh\",\"id\":\"123\"}]"
		};
		AddField(settings, "Additional assets (JSON)", manual);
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
			int selected = targets.GetSelectedItems().FirstOrDefault();
			template.Editable = selected != 3;
			signing.Disabled = selected == 3;
			signingHelp.Text = selected switch
			{
				0 => "Windows: Authenticode with SHA-256 and timestamping. Requires SignTool and a certificate in the Windows certificate store.",
				1 => "macOS: signs the completed .app using a local codesign identity on macOS.",
				2 => "Linux: creates a detached GPG signature for the distribution archive.",
				_ => "Exports the portable game payload alone."
			};
		}
		targets.ItemSelected += _ => UpdateTarget();
		targets.Select(OS.GetName() == "macOS" ? 1 : OS.GetName() == "Linux" ? 2 : 0);
		UpdateTarget();
		ProgressBar progress = new() { ShowPercentage = true };
		panel.AddChild(progress);
		Label status = new() { Text = "Ready to build", AutowrapMode = TextServer.AutowrapMode.WordSmart };
		panel.AddChild(status);
		Button build = new() { Text = "Build Client", CustomMinimumSize = new Vector2(0, 42) };
		panel.AddChild(build);
		build.Pressed += async () =>
		{
			if (_building) return;
			_building = true;
			build.Disabled = true;
			body.MouseFilter = Control.MouseFilterEnum.Stop;
			try
			{
				Tabs.Singleton.SaveAll();
				SaveManualAssets();
				int target = targets.GetSelectedItems().FirstOrDefault();
				var report = new Progress<LoadOverlayProgress>(p =>
				{
					status.Text = p.Status;
					progress.Value = p.Total > 0 ? 100.0 * p.Current / p.Total : 0;
				});
				string result = await ClientDistributionBuilder.BuildAsync(
					_session.ProjectFolderPath, output.Text, template.Text, name.Text, version.Text,
					(ClientExportMode)mode.Selected, target, signing.ButtonPressed && target != 3,
					tool.Text, identity.Text, report);
				progress.Value = 100;
				status.Text = "Build complete: " + result;
				OS.ShellOpen(output.Text);
			}
			catch (Exception ex) { status.Text = "Build failed: " + ex.Message; }
			finally { _building = false; build.Disabled = false; }
		};
	}

	private static void AddField(VBoxContainer parent, string title, Control field)
	{
		parent.AddChild(new Label { Text = title });
		parent.AddChild(field);
	}

	private LineEdit DirectoryField(VBoxContainer parent, string title, string value)
	{
		HBoxContainer row = new();
		LineEdit field = new() { Text = value, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		row.AddChild(field);
		Button browse = new() { Text = "Browse..." };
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
