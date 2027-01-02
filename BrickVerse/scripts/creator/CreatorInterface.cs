// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using BrickVerse.Attributes;
using BrickVerse.Creator.Managers;
using BrickVerse.Creator.Settings;
using BrickVerse.Creator.TeamCreate;
using BrickVerse.Creator.UI;
using BrickVerse.Creator.UI.Popups;
using BrickVerse.Creator.UI.Splashes;
using BrickVerse.Creator.UI.Wizards;
using BrickVerse.Creator.Utils;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Enums;
using BrickVerse.Formats;
using BrickVerse.Schemas.API;
using BrickVerse.Scripting;
using BrickVerse.Shared;
using BrickVerse.Shared.Settings;
using BrickVerse.Utils;
using Godot;
using static BrickVerse.Datamodel.Creator.CreatorAddons;

namespace BrickVerse.Creator;

public partial class CreatorInterface : Control, IScriptObject
{
	public const string IntroRanFile = "user://creator/introran";

	private const string CreateScriptPopupPath = "res://scenes/creator/popups/create_script.tscn";
	private const string GiveNamePopupPath = "res://scenes/creator/popups/give_name.tscn";
	private const string LinkDevicePopupPath = "res://scenes/creator/popups/link_device.tscn";
	private const string SettingsPopupPath = "res://scenes/creator/popups/settings/settings.tscn";
	private const string InputManagerPopupPath =
		"res://scenes/creator/popups/input_manager/input_manager.tscn";
	private const string BindKeyPopupPath = "res://scenes/creator/popups/bind_key.tscn";
	private const string PublishPopupPath = "res://scenes/creator/popups/publish/publish.tscn";
	private const string WorldPublishAsPopupPath =
		"res://scenes/creator/popups/publish/publish_as_world.tscn";
	private const string AddonReqPermPopupPath =
		"res://scenes/creator/popups/addon_perm_request.tscn";

	private const string CreditPopupPath = "res://scenes/creator/popups/credits.tscn";
	private const string CreatorDarkThemePath = "res://resources/themes/creator/creator.tres";
	private const string CreatorLightThemePath =
		"res://resources/themes/creator/creator_light.tres";
	private string? _pendingLegacyWorld;
	private PackedScene _insertMenuPopupPacked = GD.Load<PackedScene>(
		"res://scenes/creator/popups/insert/insert_menu.tscn"
	);

	private Theme _creatorTheme = null!;
	private Theme _creatorLightTheme = null!;
	private Label? _followCursorLabel;
	private CreatorThemeModeEnum _activeThemeMode = CreatorThemeModeEnum.Dark;

	public StatusBar? StatusBar { get; internal set; }
	public LoadOverlay? LoadOverlay { get; internal set; }

	[ScriptProperty]
	public ToolModeEnum ToolMode { get; internal set; } = ToolModeEnum.Select;

	[ScriptProperty]
	public Color TargetPartColor { get; internal set; } = new(1, 1, 1);

	[ScriptProperty]
	public Part.PartMaterialEnum TargetPartMaterial { get; internal set; } =
		Part.PartMaterialEnum.SmoothPlastic;

	[ScriptProperty]
	public bool MoveSnapEnabled { get; internal set; } = true;

	[ScriptProperty]
	public float MoveSnapping
	{
		get
		{
			if (TempDisableSnap)
			{
				return MoveSnapEnabled ? 0.01f : UserMoveSnapping;
			}
			return MoveSnapEnabled ? UserMoveSnapping : 0.01f;
		}
	}

	[ScriptProperty]
	public float UserMoveSnapping { get; internal set; } = 1;

	[ScriptProperty]
	public bool RotateSnapEnabled { get; internal set; } = true;

	[ScriptProperty]
	public float RotateSnapping
	{
		get
		{
			if (TempDisableSnap)
			{
				return RotateSnapEnabled ? 0.01f : UserRotateSnapping;
			}
			return RotateSnapEnabled ? UserRotateSnapping : 0.01f;
		}
	}

	[ScriptProperty]
	public float UserRotateSnapping { get; internal set; } = 45;

	[ScriptProperty]
	public bool SnapToPartEnabled { get; internal set; } = true;

	[ScriptProperty]
	public bool DuplicateOnDragEnabled { get; internal set; } = true;

	[ScriptProperty]
	public TransformOrientationEnum TransformOrientation { get; internal set; } =
		TransformOrientationEnum.Global;

	[ScriptProperty]
	public SelectionPivotModeEnum SelectionPivotMode { get; internal set; } =
		SelectionPivotModeEnum.Center;

	[ScriptProperty]
	public MoveGizmoStyleEnum MoveGizmoStyle { get; internal set; } = MoveGizmoStyleEnum.Classic;

	[ScriptProperty]
	public bool ShowTransformTips { get; internal set; } = true;

	public static bool TempDisableSnap => Input.IsKeyPressed(Key.Alt);

	public CreatorService Service = null!;
	public Instance? PendingCreateScriptAt;

	public string LastFilePromptFolder = "";

	public InsertMenuPopup? InsertMenu { get; private set; }

	public override void _Ready()
	{
		if (TeamCreateService.Instance == null)
			AddChild(new TeamCreateService());

		_creatorTheme = ResourceLoader.Load<Theme>(
			CreatorDarkThemePath,
			cacheMode: ResourceLoader.CacheMode.IgnoreDeep
		);
		_creatorLightTheme = ResourceLoader.Exists(CreatorLightThemePath)
			? ResourceLoader.Load<Theme>(
				CreatorLightThemePath,
				cacheMode: ResourceLoader.CacheMode.IgnoreDeep
			)
			: _creatorTheme;
		LastFilePromptFolder = CreatorService.DefaultProjectsAbsolutePath;

		Theme = _creatorTheme;

		if (
			!Godot.FileAccess.FileExists(IntroRanFile)
			&& CreatorSettingsService.Instance.Get<bool>(
				CreatorSettingKeys.Creator.ShowInteractiveTutorial
			)
		)
		{
			IntroductionWizard.Singleton.Open();
		}
		else
		{
			StartupSplash.Singleton.Open();
		}

		CreatorSettingsService.Instance.Changed += OnSettingChanged;
		ApplyEditorTransformSettings();
		ApplyThemeMode();
		GetTree().NodeAdded += OnSceneTreeNodeAdded;
		ApplyUIScale();
		ApplyFullscreen();
		ApplyWindowFrame();
		ApplyVSync();
		ApplyFpsCap();
		WhatsNewPopup.CheckForUpdates();
		GetTree().CreateTimer(2.0).Timeout += CreatorUpdatePopup.CheckAndShow;

		base._Ready();
	}

	public override void _ExitTree()
	{
		if (GetTree() != null)
			GetTree().NodeAdded -= OnSceneTreeNodeAdded;
		CreatorSettingsService.Instance.Changed -= OnSettingChanged;
		base._ExitTree();
	}

	private void OnSettingChanged(SettingChangedEvent e)
	{
		switch (e.Key)
		{
			case CreatorSettingKeys.Interface.UiScale:
				ApplyUIScale();
				break;
			case CreatorSettingKeys.Creator.BorderlessWindow:
				ApplyWindowFrame();
				break;
			case SharedSettingKeys.Display.Fullscreen:
				ApplyFullscreen();
				ApplyWindowFrame();
				break;
			case SharedSettingKeys.Display.VSync:
				ApplyVSync();
				break;
			case SharedSettingKeys.Display.FpsPreset:
				ApplyFpsCap();
				break;
			case SharedSettingKeys.Display.FpsCap:
				ApplyFpsCap();
				break;
			case CreatorSettingKeys.Interface.MoveSnapEnabled:
			case CreatorSettingKeys.Interface.MoveSnapStep:
			case CreatorSettingKeys.Interface.RotateSnapEnabled:
			case CreatorSettingKeys.Interface.RotateSnapStep:
			case CreatorSettingKeys.Interface.SnapToPartEnabled:
			case CreatorSettingKeys.Interface.DuplicateOnDragEnabled:
			case CreatorSettingKeys.Interface.TransformOrientation:
			case CreatorSettingKeys.Interface.SelectionPivotMode:
			case CreatorSettingKeys.Interface.MoveGizmoStyle:
			case CreatorSettingKeys.Interface.ShowTransformTips:
				ApplyEditorTransformSettings();
				break;
			case CreatorSettingKeys.Interface.ThemeMode:
				ApplyThemeMode();
				break;
			case CreatorSettingKeys.Creator.DetailedRichPresence:
				Tabs.Singleton?.RefreshCreatorPresence();
				break;
		}
	}

	private void ApplyEditorTransformSettings()
	{
		var settings = CreatorSettingsService.Instance;
		MoveSnapEnabled = settings.Get<bool>(CreatorSettingKeys.Interface.MoveSnapEnabled);
		UserMoveSnapping = settings.Get<float>(CreatorSettingKeys.Interface.MoveSnapStep);
		RotateSnapEnabled = settings.Get<bool>(CreatorSettingKeys.Interface.RotateSnapEnabled);
		UserRotateSnapping = settings.Get<float>(CreatorSettingKeys.Interface.RotateSnapStep);
		SnapToPartEnabled = settings.Get<bool>(CreatorSettingKeys.Interface.SnapToPartEnabled);
		DuplicateOnDragEnabled = settings.Get<bool>(
			CreatorSettingKeys.Interface.DuplicateOnDragEnabled
		);
		TransformOrientation = settings.Get<TransformOrientationEnum>(
			CreatorSettingKeys.Interface.TransformOrientation
		);
		SelectionPivotMode = settings.Get<SelectionPivotModeEnum>(
			CreatorSettingKeys.Interface.SelectionPivotMode
		);
		MoveGizmoStyle = settings.Get<MoveGizmoStyleEnum>(
			CreatorSettingKeys.Interface.MoveGizmoStyle
		);
		ShowTransformTips = settings.Get<bool>(CreatorSettingKeys.Interface.ShowTransformTips);
		World.EditTarget?.CreatorContext?.Gizmos?.RefreshVisuals();
	}

	private void ApplyThemeMode()
	{
		CreatorThemeModeEnum mode = CreatorSettingsService.Instance.Get<CreatorThemeModeEnum>(
			CreatorSettingKeys.Interface.ThemeMode
		);
		_activeThemeMode = mode;
		Theme = mode == CreatorThemeModeEnum.Light ? _creatorLightTheme : _creatorTheme;
		ApplyThemeRecursively(this);
	}

	private void OnSceneTreeNodeAdded(Node node)
	{
		if (node == this || IsAncestorOf(node))
			ApplyThemeRecursively(node);
	}

	private void ApplyThemeRecursively(Node root)
	{
		if (root is Control control)
		{
			control.Theme = Theme;
		}

		if (root is Window window)
		{
			window.Theme = Theme;
		}

		foreach (Node child in root.GetChildren())
		{
			ApplyThemeRecursively(child);
		}
	}

	public override void _Process(double delta)
	{
		_followCursorLabel?.GlobalPosition = GetViewport().GetMousePosition() + new Vector2(10, 10);
		base._Process(delta);
	}

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		if (@event is not InputEventKey { Pressed: true, Echo: false } key)
		{
			base._UnhandledKeyInput(@event);
			return;
		}
		if (key.CtrlPressed && key.ShiftPressed && key.Keycode == Key.P)
		{
			CommandPalettePopup.Open();
			GetViewport().SetInputAsHandled();
		}
		else if (key.CtrlPressed && key.ShiftPressed && key.Keycode == Key.F)
		{
			FindInFilesPopup.Open();
			GetViewport().SetInputAsHandled();
		}
		else if (key.AltPressed && TryGetBookmarkSlot(key.Keycode, out int slot))
		{
			if (key.CtrlPressed)
				ViewportBookmarkManager.Save(slot);
			else
				ViewportBookmarkManager.Recall(slot);
			GetViewport().SetInputAsHandled();
		}
		else if (
			key.CtrlPressed
			&& key.AltPressed
			&& TryGetTransformAxis(key.Keycode, out SelectionTransformTools.Axis axis)
		)
		{
			if (key.ShiftPressed)
				SelectionTransformTools.Distribute(axis);
			else
				SelectionTransformTools.AlignToActive(axis);
			GetViewport().SetInputAsHandled();
		}
		base._UnhandledKeyInput(@event);
	}

	private static bool TryGetBookmarkSlot(Key key, out int slot)
	{
		slot = key switch
		{
			Key.Key1 => 1,
			Key.Key2 => 2,
			Key.Key3 => 3,
			Key.Key4 => 4,
			Key.Key5 => 5,
			Key.Key6 => 6,
			Key.Key7 => 7,
			Key.Key8 => 8,
			Key.Key9 => 9,
			_ => 0,
		};
		return slot > 0;
	}

	private static bool TryGetTransformAxis(Key key, out SelectionTransformTools.Axis axis)
	{
		axis = key switch
		{
			Key.X => SelectionTransformTools.Axis.X,
			Key.Y => SelectionTransformTools.Axis.Y,
			_ => SelectionTransformTools.Axis.Z,
		};
		return key is Key.X or Key.Y or Key.Z;
	}

	private void ApplyUIScale()
	{
		float baseUIScale = CreatorSettingsService.Instance.Get<float>(
			CreatorSettingKeys.Interface.UiScale
		);

		// Get the OS display scale factor
		int screenId = DisplayServer.WindowGetCurrentScreen();
		float osScale = DisplayServer.ScreenGetScale(screenId);
		float finalScale = baseUIScale * osScale;

		GetWindow().ContentScaleFactor = finalScale;
	}

	private static void ApplyWindowFrame()
	{
		if (!OS.HasFeature("desktop") || DisplayServer.GetName() == "headless")
			return;

		DisplayServer.WindowSetFlag(
			DisplayServer.WindowFlags.Borderless,
			CreatorSettingsService.Instance.Get<bool>(CreatorSettingKeys.Creator.BorderlessWindow)
		);
	}

	private static void ApplyFullscreen()
	{
		if (Globals.IsInGDEditor)
		{
			DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
			return;
		}

		DisplayServer.WindowSetMode(
			CreatorSettingsService.Instance.Get<bool>(SharedSettingKeys.Display.Fullscreen)
				? DisplayServer.WindowMode.Fullscreen
				: DisplayServer.WindowMode.Maximized
		);
	}

	private static void ApplyVSync()
	{
		bool useVSync = CreatorSettingsService.Instance.Get<bool>(SharedSettingKeys.Display.VSync);
		DisplayServer.WindowSetVsyncMode(
			useVSync ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled
		);
		OS.LowProcessorUsageMode = useVSync;
	}

	private static void ApplyFpsCap()
	{
		Engine.MaxFps = ResolveFpsCap(CreatorSettingsService.Instance);
	}

	public static void CreateNewWorld()
	{
		NewProjectWizard.Singleton.Open();
	}

	public async void OpenWorldFile(string filePath)
	{
		StartupSplash.Singleton.Close();
		LoadOverlay?.SetTitle("Opening project");
		LoadOverlay?.SetStatus("Inspecting project files");
		LoadOverlay?.SetMaxProgress(2);
		LoadOverlay?.Show();
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

		try
		{
			string fileName = filePath.GetFile();

			if (fileName == Globals.ProjectMetaFileName)
			{
				await CreatorService.Singleton.CreateNewSession(filePath);
			}
			else
			{
				PolyFileTypeEnum fileType = await DatamodelLoader.DetermineFileType(filePath);

				if (fileType == PolyFileTypeEnum.PolyXML)
				{
					LoadOverlay?.Hide();
					bool yes = await PromptConfirmation(
						"This file is in a legacy format. To edit it, you must convert it to a BrickVerse project. Convert now?"
					);

					if (yes)
					{
						_pendingLegacyWorld = filePath;
						PromptFileSelect(
							new()
							{
								Title = "Choose Destination",
								CurrentDirectory = filePath.GetBaseDir(),
								DialogMode = DisplayServer.FileDialogMode.OpenDir,
							},
							OnOpenConversion,
							() => StartupSplash.Singleton.Open()
						);
					}
					else if (CreatorService.Sessions.Count == 0)
					{
						StartupSplash.Singleton.Open();
					}
				}
				else if (fileType == PolyFileTypeEnum.Packed)
				{
					await CreatorService.Singleton.CreateNewSession(filePath);
				}
				else
				{
					LoadOverlay?.Hide();
					if (CreatorService.Sessions.Count == 0)
						StartupSplash.Singleton.Open();
					PopupAlert("Unknown file format");
				}
			}
		}
		catch (Exception ex)
		{
			BV.PrintErr(ex);
			LoadOverlay?.Hide();
			if (CreatorService.Sessions.Count == 0)
			{
				StartupSplash.Singleton.Open();
			}
		}
	}

	private async void OnOpenConversion(string[] paths)
	{
		string path = paths[0];

		if (string.IsNullOrWhiteSpace(path))
		{
			return;
		}

		if (_pendingLegacyWorld == null)
			return;

		string fName = _pendingLegacyWorld.GetFile().TrimExtension();
		string createAt = Path.GetFullPath(Path.Join(path, fName));

		if (!Directory.Exists(createAt))
		{
			Directory.CreateDirectory(createAt);
		}

		try
		{
			await ProjectManager.ImportLegacyWorld(
				_pendingLegacyWorld,
				createAt,
				new() { ProjectName = fName.Capitalize(), MainWorld = "main.bvxw" }
			);
		}
		catch (Exception ex)
		{
			BV.PrintErr(ex);
			PopupAlert(ex.Message);
			if (CreatorService.Sessions.Count == 0)
				StartupSplash.Singleton.Open();
		}
	}

	public void PromptImportModel()
	{
		if (World.Current == null)
			return;

		PromptFileSelect(
			new()
			{
				Title = "Import model",
				DialogMode = DisplayServer.FileDialogMode.OpenFile,
				Filters = ["*.bvxm;BrickVerse Model", "*.bvmodel;BrickVerse Model"],
			},
			OnPromptImportModelFile
		);
	}

	private async void OnPromptImportModelFile(string[] paths)
	{
		ImportModel(paths[0]);
	}

	public async void ImportModel(string modelImportPath)
	{
		if (World.Current == null || CreatorService.CurrentSession == null)
		{
			CreatorService.Singleton.PendingModelImportPath = modelImportPath;
			PopupAlert(
				"Open or create a project to import this model. It will be imported automatically after the project opens.",
				"Project Required"
			);
			return;
		}

		CreatorSession session = CreatorService.CurrentSession;

		try
		{
			World world = World.EditTarget ?? World.Current!;
			Instance? i = await DatamodelLoader.LoadModelFile(
				world,
				modelImportPath,
				world.Environment
			);
			if (i != null)
			{
				world.CreatorContext.Selections.SelectOnly(i);
				session.RescanFolder();
			}
		}
		catch (Exception ex)
		{
			BV.PrintErr(ex);
			PopupAlert(ex.Message, "Error importing model");
		}
	}

	public void ExportSelectedModel()
	{
		World? world = World.EditTarget;
		if (world == null)
			return;

		List<Instance> instances = world.CreatorContext.Selections.SelectedInstances;
		if (instances.Count == 0)
		{
			PopupAlert("Please select any instance before exporting");
			return;
		}

		Instance target = instances[0];

		if (target.GetType().IsDefined(typeof(StaticAttribute), true))
		{
			PopupAlert("Cannot export a static class");
			return;
		}

		PromptFileSelect(
			new()
			{
				Title = "Export model",
				FileName = $"{target.Name}.bvxm",
				DialogMode = DisplayServer.FileDialogMode.SaveFile,
				Filters = ["*.bvxm;BrickVerse Model", "*.bvmodel;BrickVerse Model"],
			},
			async paths =>
			{
				if (paths.Length > 0)
				{
					string path = paths[0];
					if (!path.EndsWith(".bvxm") && !path.EndsWith(".bvmodel"))
					{
						path += ".bvxm";
					}

					try
					{
						await PackedFormat.PackModelToFile(target, path);
						CreatorService.Interface.StatusBar?.SetStatus("Exported model to " + path);
					}
					catch (Exception ex)
					{
						BV.PrintErr(ex);
						PopupAlert(ex.Message, "Error exporting model");
					}
				}
			}
		);
	}

	public void PromptOpenWorld()
	{
		PromptFileSelect(
			new FileSelectPromptPayload()
			{
				Title = "Open World",
				DialogMode = DisplayServer.FileDialogMode.OpenFile,
				Filters = ["*.bvxl;BrickVerse Project", "*.bvxw,*.bvworld;BrickVerse World"],
			},
			OnWorldOpen
		);
	}

	private void OnWorldOpen(string[] paths)
	{
		string path = paths[0];

		if (string.IsNullOrWhiteSpace(path))
		{
			return;
		}

		OpenWorldFile(path);
	}

	public void PromptCreateScript(Instance? atInstance = null, string? atPath = null)
	{
		CreateScriptPopup popup = Globals.CreateInstanceFromScene<CreateScriptPopup>(
			CreateScriptPopupPath
		);
		PendingCreateScriptAt = atInstance;
		popup.CreateAt = atPath;
		PopupWindow(popup);
	}

	public void PromptCreateFolder(string atPath)
	{
		if (CreatorService.CurrentSession == null)
			return;
		CreatorSession session = CreatorService.CurrentSession;
		PromptGiveName(
			"Folder name...",
			async name =>
			{
				try
				{
					string createAt = Path.Join(atPath, name).SanitizePath();
					await session.CreateFolder(createAt);
				}
				catch (Exception ex)
				{
					BV.PrintErr(ex);
					PopupAlert(ex.Message, "Error creating folder");
				}
			},
			"Give Folder name"
		);
	}

	public void PromptCreateFile(string atPath)
	{
		if (CreatorService.CurrentSession == null)
			return;
		CreatorSession session = CreatorService.CurrentSession;
		PromptGiveName(
			"File name...",
			async name =>
			{
				try
				{
					string createAt = Path.Join(atPath, name).SanitizePath();
					await session.CreateFile(createAt);
				}
				catch (Exception ex)
				{
					BV.PrintErr(ex);
					PopupAlert(ex.Message, "Error creating file");
				}
			},
			"Give File name"
		);
	}

	public void PromptCreateWorld(string atPath)
	{
		if (CreatorService.CurrentSession == null)
			return;
		CreatorSession session = CreatorService.CurrentSession;
		PromptGiveName(
			"World file name...",
			async name =>
			{
				try
				{
					string createAt = Path.Join(atPath, name).SanitizePath();

					if (!createAt.EndsWith(".bvxw"))
					{
						createAt += ".bvxw";
					}

					await session.CreateWorld(createAt);
				}
				catch (Exception ex)
				{
					BV.PrintErr(ex);
					PopupAlert(ex.Message, "Error creating world");
				}
			},
			"Give World name"
		);
	}

	public async void PromptDeleteFiles(string[] files)
	{
		if (files.Length == 0)
			return;
		if (CreatorService.CurrentSession == null)
			return;
		CreatorSession session = CreatorService.CurrentSession;
		string wordToUse = $"these {files.Length} files/folders";

		if (files.Length == 1)
		{
			wordToUse = files[0].GetFile();

			if (wordToUse == "")
			{
				wordToUse = "this folder";
			}
		}

		if (
			!await PromptConfirmation(
				"Are you sure you want to delete "
					+ wordToUse
					+ "? You can recover this from the recycle bin."
			)
		)
			return;
		try
		{
			foreach (string item in files)
			{
				session.RemoveFile(item, toRecycleBin: true);
			}
		}
		catch (Exception ex)
		{
			BV.PrintErr(ex);
			PopupAlert(ex.Message, "Error deleting files");
		}
		session.RescanFolder();
	}

	public async Task<int> ShowPlaceDecision(
		string title,
		string hint,
		(string Name, string Detail)[] files,
		string primary,
		string secondary,
		string? alternative = null,
		string? note = null
	)
	{
		var result = new TaskCompletionSource<int>();
		var overlay = new ColorRect { Color = new("08090ACF"), ZIndex = 90 };
		var workspace = CreatorGUIRoot.Singleton;
		workspace.AddChild(overlay);
		overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		var panel = new PanelContainer();
		overlay.AddChild(panel);
		panel.SetAnchorsPreset(LayoutPreset.Center);
		void FitDecision()
		{
			panel.Size = new(Mathf.Min(720, workspace.Size.X - 32), Mathf.Min(480, workspace.Size.Y - 32));
			panel.Position = (workspace.Size - panel.Size) / 2;
		}
		overlay.Resized += FitDecision;
		FitDecision();
		var box = new VBoxContainer();
		box.AddThemeConstantOverride("separation", 8);
		var margin = new MarginContainer();
		foreach (string side in new[] { "left", "top", "right", "bottom" })
			margin.AddThemeConstantOverride("margin_" + side, 24);
		panel.AddChild(margin);
		margin.AddChild(box);
		var heading = new Label { Text = title, ThemeTypeVariation = "CreatorSection" };
		heading.AddThemeFontSizeOverride("font_size", 21);
		box.AddChild(heading);
		box.AddChild(new Label { Text = hint, ThemeTypeVariation = "CreatorMutedLabel", AutowrapMode = TextServer.AutowrapMode.WordSmart });
		var scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
		box.AddChild(scroll);
		var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		scroll.AddChild(list);
		foreach (var (name, detail) in files)
		{
			var row = new VBoxContainer { CustomMinimumSize = new(0, 56), Alignment = BoxContainer.AlignmentMode.Center };
			row.AddChild(new Label { Text = name, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis });
			row.AddChild(new Label { Text = detail, ThemeTypeVariation = "CreatorMutedLabel" });
			list.AddChild(row);
		}
		if (note != null)
			box.AddChild(new Label { Text = note, Modulate = new("E1C18C"), AutowrapMode = TextServer.AutowrapMode.WordSmart });
		var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
		box.AddChild(actions);
		void AddAction(string text, int choice, int width)
		{
			var button = new Button { Text = text, CustomMinimumSize = new(width, 31) };
			if (choice == 1)
				button.ThemeTypeVariation = "CreatorPrimaryButton";
			button.Pressed += () => result.TrySetResult(choice);
			actions.AddChild(button);
			if (choice == 0)
				button.GrabFocus();
		}
		if (alternative != null)
		{
			AddAction(alternative, 2, 180);
			actions.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
		}
		AddAction(secondary, 0, 110);
		AddAction(primary, 1, 149);
		overlay.TreeExiting += () => result.TrySetResult(0);
		int choice = await result.Task;
		if (IsInstanceValid(overlay))
			overlay.QueueFree();
		return choice;
	}

	public async Task<bool> PromptConfirmation(
		string msg,
		string title = "Please Confirm",
		string? dismissKey = null,
		string confirmText = "OK",
		string cancelText = "Cancel"
	)
	{
		if (dismissKey != null)
		{
			bool isShown = CreatorSettingsService.Instance.Get<bool>(dismissKey);
			if (!isShown)
				return true;
		}

		TaskCompletionSource<bool> tcs = new();

		ConfirmationDialog dialog = new()
		{
			WrapControls = true,
			Title = title,
			DialogCloseOnEscape = true,
			OkButtonText = confirmText,
			CancelButtonText = cancelText,
		};

		VBoxContainer v = new() { Alignment = BoxContainer.AlignmentMode.Center };
		dialog.AddChild(v);

		Label txt = new() { Text = msg, HorizontalAlignment = HorizontalAlignment.Center };
		v.AddChild(txt);

		CheckBox? dismissCheckBox = null;
		if (dismissKey != null)
		{
			dismissCheckBox = new CheckBox()
			{
				Text = "Don't show this again.",
				SizeFlagsHorizontal = SizeFlags.ShrinkCenter | SizeFlags.Expand,
			};
			v.AddChild(dismissCheckBox);
		}

		dialog.Confirmed += () =>
		{
			tcs.SetResult(true);
			if (dismissKey != null && dismissCheckBox?.ButtonPressed == true)
			{
				CreatorSettingsService.Instance.Set(dismissKey, false);
			}
			dialog.QueueFree();
		};

		dialog.Canceled += () =>
		{
			tcs.SetResult(false);
			dialog.QueueFree();
		};

		PopupWindow(dialog);

		return await tcs.Task;
	}

	public Task<string?> PromptCommitMessage(string defaultMessage = "", Window? parent = null, string? target = null)
	{
		var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
		var world = World.Current;
		var dialog = new Window
		{
			Title = "Publish world", Borderless = true, Size = new(684, 636), MinSize = new(400, 340),
			Transient = true, Exclusive = true, Visible = false, Theme = Theme,
			ForceNative = parent != null,
		};
		Control? dim = null;
		if (parent == null)
		{
			dim = new ColorRect { Color = new Color(0, 0, 0, 0.64f), ZIndex = 96 };
			CreatorGUIRoot.Singleton.AddChild(dim);
			dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
			dim.AddChild(dialog);
		}
		else parent.AddChild(dialog);
		void Finish(string? value)
		{
			if (!result.TrySetResult(value)) return;
			dialog.Hide();
			dialog.QueueFree();
			dim?.QueueFree();
		}
		dialog.CloseRequested += () => Finish(null);
		dialog.TreeExiting += () => result.TrySetResult(null);
		dialog.WindowInput += input =>
		{
			if (input is InputEventKey { Keycode: Key.Escape, Pressed: true }) Finish(null);
		};
		var surface = new PanelContainer();
		dialog.AddChild(surface);
		surface.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		var margin = new MarginContainer();
		foreach (var side in new[] { "top", "right", "bottom", "left" })
			margin.AddThemeConstantOverride("margin_" + side, 24);
		surface.AddChild(margin);
		var body = new VBoxContainer();
		body.AddThemeConstantOverride("separation", 12);
		margin.AddChild(body);
		Label Caption(string text, bool bold = false) => new()
		{
			Text = text, ThemeTypeVariation = bold ? "CreatorDockHeaderLabel" : "CreatorMutedLabel",
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
		};
		var title = Caption("Publish world", true);
		title.AddThemeFontSizeOverride("font_size", 21);
		var header = new HBoxContainer();
		body.AddChild(header);
		title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		header.AddChild(title);
		var close = new Button { ThemeTypeVariation = "CreatorIconButton", TooltipText = "Close", Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/x.svg") };
		close.Pressed += () => Finish(null);
		header.AddChild(close);
		string project = string.IsNullOrWhiteSpace(world?.WorldName)
			? CreatorService.CurrentSession?.Metadata.ProjectName ?? "this project" : world.WorldName;
		body.AddChild(Caption("Deploy a new version of " + project + "."));
		body.AddChild(new HSeparator());
		var scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
		body.AddChild(scroll);
		var fields = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		fields.AddThemeConstantOverride("separation", 10);
		scroll.AddChild(fields);
		fields.AddChild(Caption("Publishing target", true));
		var card = new PanelContainer { CustomMinimumSize = new(0, 70) };
		fields.AddChild(card);
		var cardStyle = new StyleBoxFlat { BgColor = new Color("131416"), BorderColor = new Color("303136"), ContentMarginRight = 16 };
		cardStyle.SetBorderWidthAll(1);
		cardStyle.SetCornerRadiusAll(5);
		card.AddThemeStyleboxOverride("panel", cardStyle);
		var row = new HBoxContainer();
		card.AddChild(row);
		row.AddChild(new TextureRect { Texture = GD.Load<Texture2D>("res://assets/textures/creator/lucide/globe.svg"), StretchMode = TextureRect.StretchModeEnum.KeepCentered, CustomMinimumSize = new(48, 0) });
		var info = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center };
		info.AddChild(Caption(string.IsNullOrWhiteSpace(target) ? project : target, true));
		info.AddChild(Caption("BrickVerse • " + (parent == null ? "Current world" : "Selected destination")));
		row.AddChild(info);
		var change = new Button { Text = "Change", SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
		change.Pressed += () => { Finish(null); if (parent == null) OpenWorldPublish(world, true); };
		row.AddChild(change);
		fields.AddChild(Caption("Release", true));
		fields.AddChild(Caption("Version name"));
		var version = new LineEdit { Text = defaultMessage, MaxLength = 160, CustomMinimumSize = new(0, 34) };
		fields.AddChild(version);
		fields.AddChild(Caption("Release notes"));
		var notes = new TextEdit { CustomMinimumSize = new(0, 86), WrapMode = TextEdit.LineWrappingMode.Boundary };
		fields.AddChild(notes);
		fields.AddChild(Caption("Visibility follows the destination’s access settings."));
		var status = Caption("");
		fields.AddChild(status);
		body.AddChild(new HSeparator());
		var footer = new HBoxContainer();
		body.AddChild(footer);
		var cancel = new Button { Text = "Cancel", CustomMinimumSize = new(106, 32) };
		cancel.Pressed += () => Finish(null);
		footer.AddChild(cancel);
		footer.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
		var publish = new Button { Text = "Publish version", ThemeTypeVariation = "CreatorPrimaryButton", CustomMinimumSize = new(164, 32) };
		footer.AddChild(publish);
		string Message() => (version.Text.Trim() + "\n" + notes.Text.Trim()).Trim();
		void Validate()
		{
			int length = Message().Length;
			publish.Disabled = length > 160;
			status.Text = $"Revision message • {length}/160 characters";
			status.Modulate = publish.Disabled ? new Color("E59090") : new Color("99D1B2");
		}
		notes.TextChanged += Validate;
		version.TextChanged += _ => Validate();
		Validate();
		publish.Pressed += () => Finish(Message());
		dialog.PopupCenteredClamped(new(684, 636));
		version.GrabFocus();
		return result.Task;
	}

	public void PromptRenameFile(string filePath)
	{
		if (CreatorService.CurrentSession == null)
			return;
		PromptGiveName(
			"File name...",
			s =>
			{
				CreatorService.CurrentSession.RenameFile(filePath, s);
			},
			"Rename file",
			filePath.GetFile()
		);
	}

	public void OpenLinkDevicePrompt()
	{
		LinkDevicePopup popup = Globals.CreateInstanceFromScene<LinkDevicePopup>(
			LinkDevicePopupPath
		);
		PopupWindow(popup);
	}

	public void OpenSettings()
	{
		SettingsPopup popup = Globals.CreateInstanceFromScene<SettingsPopup>(SettingsPopupPath);
		PopupWindow(popup);
	}

	public void OpenAnimationEditor()
	{
		OpenAnimationEditor(null);
	}

	public void OpenAnimationEditor(string? filePath)
	{
		AnimationEditorWindow editor = Globals.CreateInstanceFromScene<AnimationEditorWindow>(
			"res://scenes/creator/popups/animation_editor.tscn"
		);
		editor.InitialFilePath = filePath;
		PopupWindow(editor, toolWindow: true);
	}

	public void OpenUploadMeshMenu(string? initialFilePath = null)
	{
		UploadMeshPopup popup = Globals.CreateInstanceFromScene<UploadMeshPopup>(
			"res://scenes/creator/popups/upload_mesh.tscn"
		);
		popup.InitialFilePath = initialFilePath;
		PopupWindow(popup);

		popup.UploadRequested += async request =>
		{
			popup.SetBusy(true, "Uploading mesh...");
			try
			{
				CreatorPublishResponse response = await CreatorAPI.UploadAsset(
					request.SerializedMesh,
					0,
					"MESH",
					request.SourceFileName,
					request.Name,
					request.Description,
					request.OwnerId,
					request.OwnerType.ToString()
				);
				BV.Print($"Mesh uploaded successfully. Asset ID: {response.Link}");
				popup.SetBusy(false);
				popup.Close();
			}
			catch (Exception error)
			{
				BV.PrintErr("Mesh upload failed: ", error);
				popup.SetBusy(false);
				PopupAlert(error.Message, "Mesh Upload Failed");
			}
		};
		popup.Open();
	}

	public void OpenUploadTextureMenu()
	{
		OpenMediaUploadMenu(MediaUploadPopup.MediaKind.Texture);
	}

	public void OpenUploadSoundMenu()
	{
		OpenMediaUploadMenu(MediaUploadPopup.MediaKind.Sound);
	}

	public void OpenUploadVideoMenu()
	{
		OpenMediaUploadMenu(MediaUploadPopup.MediaKind.Video);
	}

	private void OpenMediaUploadMenu(MediaUploadPopup.MediaKind kind)
	{
		MediaUploadPopup popup = Globals.CreateInstanceFromScene<MediaUploadPopup>(
			"res://scenes/creator/popups/media_upload.tscn"
		);
		popup.Configure(kind);
		PopupWindow(popup);
		popup.Open();
	}

	public void OpenWorldPublish(World? world, bool publishAs = false)
	{
		BV.Print(
			$"CreatorInterface: OpenWorldPublish publishAs={publishAs}, worldName={(world?.WorldName ?? "null")}"
		);
		if (world == null)
		{
			BV.PrintErr("CreatorInterface: OpenWorldPublish called without an active world.");
			return;
		}

		if (publishAs)
		{
			PublishAsPlaceModal popup = Globals.CreateInstanceFromScene<PublishAsPlaceModal>(
				WorldPublishAsPopupPath
			);
			popup.Open(world);
			PopupWindow(popup);
			return;
		}

		_ = PublishWorldAsync(world);
	}

	private async Task PublishWorldAsync(World world)
	{
		if (world.WorldID <= 0 || world.UniverseID <= 0)
		{
			PopupAlert("This experience has not been published yet. Use Publish As first.");
			OpenWorldPublish(world, true);
			return;
		}

		string? commitMessage = await PromptCommitMessage($"Publish {world.WorldName}");
		if (commitMessage == null)
			return;

		LoadOverlay?.SetTitle("Publishing world");
		LoadOverlay?.SetStatus("Saving current changes");
		LoadOverlay?.Show();

		try
		{
			CreatorService.SaveCurrentFile();
			CreatorSession session = world.LinkedSession;
			session.Metadata.WorldId = world.WorldID;
			session.Metadata.UniverseId = world.UniverseID;
			session.SaveMetadataFile();
			byte[] packed = await PackedFormat.PackProject(
				session.ProjectFolderPath,
				LoadOverlay?.CreateProgressReporter("Publishing world")
			);

			LoadOverlay?.SetStatus("Uploading current changes");
			CreatorPublishResponse response = await CreatorAPI.UploadWorld(
				packed,
				world.UniverseID,
				world.WorldID,
				true,
				commitMessage: commitMessage
			);
			if (!response.Success || response.WorldId <= 0 || response.UniverseId <= 0)
				throw new InvalidDataException("The server returned an invalid publish response.");

			world.WorldID = response.WorldId;
			world.UniverseID = response.UniverseId;
			session.Metadata.WorldId = response.WorldId;
			session.Metadata.UniverseId = response.UniverseId;
			session.SaveMetadataFile();

			StatusBar?.SetStatus("Published current changes");
			if (
				CreatorSettingsService.Instance.Get<bool>(
					CreatorSettingKeys.Creator.OpenWebAfterPublish
				)
			)
				OS.ShellOpen(response.Link);
		}
		catch (Exception ex)
		{
			BV.PrintErr($"Failed to publish world: {ex}");
			PopupAlert("Failed to publish current changes: " + ex.Message);
		}
		finally
		{
			LoadOverlay?.Hide();
		}
	}

	public void OpenPublish(Instance target)
	{
		PublishPopup popup = Globals.CreateInstanceFromScene<PublishPopup>(PublishPopupPath);
		popup.Target = target;
		PopupWindow(popup);
	}

	public void OpenInputManager()
	{
		InputManagerPopup popup = Globals.CreateInstanceFromScene<InputManagerPopup>(
			InputManagerPopupPath
		);
		PopupWindow(popup);
	}

	public async Task<bool> PromptAddonReqPerm(
		AddonPermissionEnum[] perms,
		PackedFormat.AddonData data
	)
	{
		TaskCompletionSource<bool> tcs = new();
		AddonPermRequestPopup popup = Globals.CreateInstanceFromScene<AddonPermRequestPopup>(
			AddonReqPermPopupPath
		);
		popup.RequestedPerms = perms;
		popup.AddonData = data;
		PopupWindow(popup);

		void onRes(bool val)
		{
			popup.Responded -= onRes;
			tcs.SetResult(val);
		}

		popup.Responded += onRes;

		return await tcs.Task;
	}

	public void PromptBindKey(Action<KeyCodeEnum> callback)
	{
		BindKeyPopup popup = Globals.CreateInstanceFromScene<BindKeyPopup>(BindKeyPopupPath);
		popup.KeyBinded += callback.Invoke;
		PopupWindow(popup);
	}

	public void PopupCredits()
	{
		CreditsPopup popup = Globals.CreateInstanceFromScene<CreditsPopup>(CreditPopupPath);
		PopupWindow(popup);
	}

	public static void PopupManageAddons()
	{
		OS.ShellShowInFileManager(ProjectSettings.GlobalizePath(AddonsManager.UserAddonFolder));
	}

	public void PromptGiveName(
		string placeholder,
		Action<string> callback,
		string title = "Name...",
		string defaultValue = ""
	)
	{
		GiveNamePopup popup = Globals.CreateInstanceFromScene<GiveNamePopup>(GiveNamePopupPath);
		popup.Placeholder = placeholder;
		popup.DefaultValue = defaultValue;
		popup.Title = title;
		popup.Submitted += callback;
		PopupWindow(popup);
	}

	public void PopupAlert(string msg, string title = "Notice")
	{
		AcceptDialog dialog = new() { DialogText = msg, Title = title };

		PopupWindow(dialog);
	}

	internal void AttachModalBackdrop(Window window)
	{
		var layer = new CanvasLayer { Layer = 100, Visible = window.Visible };
		var shade = new ColorRect { Color = new Color(0.015f, 0.02f, 0.035f, 0.64f) };
		AddChild(layer);
		layer.AddChild(shade);
		shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		window.VisibilityChanged += () => layer.Visible = window.Visible;
		window.TreeExiting += layer.QueueFree;
	}

	public void PopupWindow(Window window, bool toolWindow = false)
	{
		window.Visible = false;
		window.ForceNative = true;
		window.Exclusive = !toolWindow;
		window.Transient = !toolWindow;
		window.AlwaysOnTop = !toolWindow;
		window.Theme = Theme;

		float uiScale = GetWindow().ContentScaleFactor;
		window.ContentScaleFactor = uiScale;
		window.Size = (Vector2I)((Vector2)window.Size * uiScale);

		AddChild(window);
		if (!toolWindow) AttachModalBackdrop(window);
		window.PopupCentered();
	}

	public InsertMenuPopup OpenInsertMenu(
		Instance? insertTo = null,
		IReadOnlySet<string>? allowedClasses = null
	)
	{
		if (IsInstanceValid(InsertMenu))
		{
			InsertMenu?.QueueFree();
		}
		InsertMenu = _insertMenuPopupPacked.Instantiate<InsertMenuPopup>();
		InsertMenu.InsertTo = insertTo;
		InsertMenu.AllowedClasses = allowedClasses;
		AddChild(InsertMenu);
		InsertMenu.PopupAtCursor();
		InsertMenu.GrabFocus();
		return InsertMenu;
	}

	public async Task<string> PromptFolderSelect(FileSelectPromptPayload data)
	{
		TaskCompletionSource<string> tcs = new();

		PromptFileSelect(
			new()
			{
				Title = data.Title,
				CurrentDirectory = data.CurrentDirectory,
				FileName = data.FileName,
				ShowHidden = data.ShowHidden,
				DialogMode = DisplayServer.FileDialogMode.OpenDir,
			},
			paths =>
			{
				if (paths.Length == 0 || string.IsNullOrWhiteSpace(paths[0]))
				{
					tcs.TrySetResult(string.Empty);
					return;
				}

				tcs.TrySetResult(paths[0]);
			},
			() => tcs.TrySetResult(string.Empty)
		);

		return await tcs.Task;
	}

	public void PromptFileSelect(
		FileSelectPromptPayload data,
		Action<string[]> callback,
		Action? onCancel = null
	)
	{
		bool replaceCur = string.IsNullOrEmpty(data.CurrentDirectory);
		string currentDir = replaceCur ? LastFilePromptFolder : data.CurrentDirectory;

		FileDialog dialog = new()
		{
			Title = data.Title,
			CurrentDir = currentDir,
			CurrentFile = data.FileName,
			ShowHiddenFiles = data.ShowHidden,
			FileMode = MapFileMode(data.DialogMode),
			Access = FileDialog.AccessEnum.Filesystem,
			UseNativeDialog = true,
			Transient = true,
			AlwaysOnTop = true,
		};

		if (data.Filters is { Length: > 0 })
			dialog.Filters = data.Filters;

		AddChild(dialog);

		void OnPathsSelected(string[] paths)
		{
			if (replaceCur)
				LastFilePromptFolder = paths[0].GetBaseDir();
			callback.Invoke(paths);
			dialog.QueueFree();
		}

		dialog.FileSelected += path => OnPathsSelected([path]);
		dialog.DirSelected += path => OnPathsSelected([path]);
		dialog.FilesSelected += paths => OnPathsSelected(paths);
		dialog.Canceled += () =>
		{
			onCancel?.Invoke();
			dialog.QueueFree();
		};

		dialog.PopupCentered(new Vector2I(800, 600));
	}

	private static FileDialog.FileModeEnum MapFileMode(DisplayServer.FileDialogMode mode) =>
		mode switch
		{
			DisplayServer.FileDialogMode.OpenFile => FileDialog.FileModeEnum.OpenFile,
			DisplayServer.FileDialogMode.OpenFiles => FileDialog.FileModeEnum.OpenFiles,
			DisplayServer.FileDialogMode.OpenDir => FileDialog.FileModeEnum.OpenDir,
			DisplayServer.FileDialogMode.SaveFile => FileDialog.FileModeEnum.SaveFile,
			_ => FileDialog.FileModeEnum.OpenFile,
		};

	public static void ToggleFullscreen()
	{
		var settings = CreatorSettingsService.Instance;
		settings.Set(
			SharedSettingKeys.Display.Fullscreen,
			!settings.Get<bool>(SharedSettingKeys.Display.Fullscreen)
		);
	}

	public void StartFollowCursorLabel(string text)
	{
		StopFollowCursorLabel();
		_followCursorLabel = new() { Text = text };
		AddChild(_followCursorLabel);
	}

	public void StopFollowCursorLabel()
	{
		if (_followCursorLabel != null && IsInstanceValid(_followCursorLabel))
		{
			_followCursorLabel.QueueFree();
		}
		_followCursorLabel = null;
	}

	/// <summary>
	/// Request confirmation before quit
	/// </summary>
	/// <returns>Boolean that indicates if this app should quit</returns>
	internal async Task<bool> OnQuitRequested()
	{
		return await PromptConfirmation(
			"Are you sure you want to quit? Any unsaved changes will be lost"
		);
	}

	private static int ResolveFpsCap(ISettingsContext settings)
	{
		var preset = settings.Get<FpsPreset>(SharedSettingKeys.Display.FpsPreset);

		return preset switch
		{
			FpsPreset.Custom => settings.Get<int>(SharedSettingKeys.Display.FpsCap),
			FpsPreset.Limitless => 0,
			FpsPreset.Reduced => 30,
			FpsPreset.Standard => 60,
			FpsPreset.Extended => 90,
			FpsPreset.Smooth => 120,
			FpsPreset.Slick => 144,
			FpsPreset.Fluid => 240,
			_ => 0,
		};
	}
}

public struct FileSelectPromptPayload()
{
	public string Title = "Select file...";
	public string CurrentDirectory = "";
	public string FileName = "";
	public bool ShowHidden = false;
	public DisplayServer.FileDialogMode DialogMode;
	public string[] Filters = [];
}
