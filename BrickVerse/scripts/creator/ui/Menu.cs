// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using BrickVerse.Creator.Managers;
using BrickVerse.Creator.UI.Docking;
using BrickVerse.Creator.UI.Layout;
using BrickVerse.Creator.UI.Popups;
using BrickVerse.Creator.UI.Splashes;
using BrickVerse.Creator.Utils;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Datamodel.Services;
using BrickVerse.Formats;
using BrickVerse.Shared;
using Godot;
using static BrickVerse.Datamodel.Creator.CreatorAddons;

namespace BrickVerse.Creator.UI;

public sealed partial class Menu : PanelContainer
{
	private sealed class MenuAddonSlotItem : MenuButtonItem { }

	private class MenuButtonItem : MenuItem
	{
		public string Text = "Unknown";
		public string? Icon;
		public Shortcut? KeyShortcut;
		public Action? Pressed;
		public Func<bool>? Checked;
		public bool RequireGameOpen = false;
		public string? RequiredBetaFeature;
		public int Id = 0;
		public int Index = 0;
	}

	private sealed class MenuSeperatorItem : MenuItem
	{
		public string? Text = null;
	}

	private abstract class MenuItem { }

	private sealed class MenuButtonMenus
	{
		public string Title = null!;
		public MenuButton Button = null!;
		public PopupMenu Popup = null!;
		public readonly Dictionary<int, MenuItem> IdToItem = [];
		public bool RequireGameOpen = false;
		public bool DevOnly = false;
	}

	private class AddonMenuData
	{
		public bool Visible = false;
		public int Index = -1;
		public int ItemId;
		public Dictionary<int, AddonToolItem> IndexToToolItem = [];
		public AddonObject AddonObject = null!;
	}

	public static Menu Singleton { get; private set; } = null!;

	private Control _menuButtons = null!;
	private HBoxContainer _topRightLayout = null!;
	private readonly Dictionary<MenuButtonMenus, MenuItem[]> _menus = [];

	private readonly Dictionary<World, Dictionary<string, AddonMenuData>> _addonDataByRoot = [];
	private World? _currentRoot = null;
	private int _addonItemId = 0;

	private MenuButton _bvButton = null!;
	private PopupMenu _bvMenu = null!;
	private PopupMenu _addonSlotMenu = null!;

	public Menu()
	{
		Singleton = this;
	}

	public override void _Ready()
	{
		CreatorBetaFeatures.FeatureChanged += OnBetaFeatureChanged;
		_menus.Add(
			new() { Title = "File" },
			[
				new MenuButtonItem()
				{
					Text = "Command Palette...",
					Icon = "search",
					KeyShortcut = new()
					{
						Events =
						[
							new InputEventKey()
							{
								CtrlPressed = true,
								ShiftPressed = true,
								Keycode = Key.P,
							},
						],
					},
					Pressed = CommandPalettePopup.Open,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "What's New",
					Icon = "star",
					Pressed = WhatsNewPopup.ShowLatest,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "New",
					Icon = "plus",
					KeyShortcut = new()
					{
						Events = [new InputEventKey() { CtrlPressed = true, Keycode = Key.N }],
					},
					Pressed = CreatorInterface.CreateNewWorld,
				},
				new MenuButtonItem()
				{
					Text = "Open",
					Icon = "folder",
					KeyShortcut = new()
					{
						Events = [new InputEventKey() { CtrlPressed = true, Keycode = Key.O }],
					},
					Pressed = CreatorService.Interface.PromptOpenWorld,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Save",
					Icon = "save",
					RequireGameOpen = true,
					KeyShortcut = new()
					{
						Events = [new InputEventKey() { CtrlPressed = true, Keycode = Key.S }],
					},
					Pressed = () =>
					{
						CreatorService.SaveCurrentFile();
					},
				},
				new MenuButtonItem()
				{
					Text = "Save All",
					Icon = "save",
					KeyShortcut = new()
					{
						Events =
						[
							new InputEventKey()
							{
								CtrlPressed = true,
								ShiftPressed = true,
								Keycode = Key.S,
							},
						],
					},
					Pressed = () => Tabs.Singleton.SaveAll(),
				},
				new MenuButtonItem()
				{
					Text = "Save As...",
					Icon = "save",
					RequireGameOpen = true,
					KeyShortcut = new()
					{
						Events =
						[
							new InputEventKey()
							{
								CtrlPressed = true,
								ShiftPressed = true,
								Keycode = Key.S,
							},
						],
					},
					Pressed = CreatorService.SaveCurrentFileAs,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Export Client...",
					Icon = "download",
					RequireGameOpen = true,
					Pressed = ClientExportDialog.Open,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Publish",
					Icon = "publish",
					RequireGameOpen = true,
					Pressed = PublishCurrentWorld,
				},
				new MenuButtonItem()
				{
					Text = "Publish As...",
					Icon = "rocket",
					RequireGameOpen = true,
					Pressed = async () =>
					{
						if (World.Current != null)
						{
							CreatorService.Interface.OpenWorldPublish(World.Current, true);
						}
						else
						{
							CreatorService.Interface.PopupAlert(
								"No world is currently open to publish."
							);
						}
					},
				},
				new MenuButtonItem()
				{
					Text = "Edit Universe Details",
					Icon = "edit",
					RequireGameOpen = true,
					Pressed = async () =>
					{
						if (World.Current != null)
						{
							OS.ShellOpen(
								"https://brickverse.gg/creator/worlds/edit/"
									+ World.Current.UniverseID
							);
						}
						else
						{
							CreatorService.Interface.PopupAlert(
								"You must open a world before you can open it in the browser."
							);
						}
					},
				},
				new MenuButtonItem()
				{
					Text = "Open in Browser",
					Icon = "external-link",
					RequireGameOpen = true,
					Pressed = async () =>
					{
						if (World.Current != null)
						{
							OS.ShellOpen("https://brickverse.gg/worlds/" + World.Current.WorldID);
						}
						else
						{
							CreatorService.Interface.PopupAlert(
								"You must open a world before you can open it in the browser."
							);
						}
					},
				},
				new MenuButtonItem()
				{
					Text = "Close Place",
					Icon = "x",
					RequireGameOpen = true,
					KeyShortcut = new() { Events = [new InputEventKey() { Keycode = Key.F4 }] },
					Pressed = () => Tabs.Singleton.CloseCurrentPlace(),
				},
				new MenuButtonItem()
				{
					Text = "Exit",
					Icon = "door-exit",
					Pressed = () =>
					{
						Globals.Singleton.Quit();
					},
				},
			]
		);

		_menus.Add(
			new() { Title = "Edit", RequireGameOpen = true },
			[
				new MenuButtonItem()
				{
					Text = "Undo",
					Icon = "arrow-counter-clockwise",
					KeyShortcut = new()
					{
						Events = [new InputEventKey() { CtrlPressed = true, Keycode = Key.Z }],
					},
					Pressed = CreatorService.Undo,
				},
				new MenuButtonItem()
				{
					Text = "Redo",
					Icon = "arrow-clockwise",
					KeyShortcut = new()
					{
						Events =
						[
							new InputEventKey()
							{
								CtrlPressed = true,
								ShiftPressed = true,
								Keycode = Key.Z,
							},
						],
					},
					Pressed = CreatorService.Redo,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Find in Place...",
					Icon = "search",
					KeyShortcut = new()
					{
						Events =
						[
							new InputEventKey()
							{
								CtrlPressed = true,
								ShiftPressed = true,
								Keycode = Key.F,
							},
						],
					},
					Pressed = FindInFilesPopup.Open,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Delete",
					Icon = "trash",
					KeyShortcut = new()
					{
						Events =
						[
							new InputEventKey() { Keycode = Key.Delete },
							new InputEventKey() { Keycode = Key.Backspace },
						],
					},
					Pressed = () =>
					{
						World.EditTarget?.CreatorContext.Selections.DeleteSelected();
					},
				},
				new MenuButtonItem()
				{
					Text = "Duplicate",
					Icon = "duplicate",
					KeyShortcut = new()
					{
						Events = [new InputEventKey() { CtrlPressed = true, Keycode = Key.D }],
					},
					Pressed = () =>
					{
						World.EditTarget?.CreatorContext.Selections.DuplicateSelected();
					},
				},
				new MenuButtonItem()
				{
					Text = "Batch Rename...",
					Icon = "edit",
					KeyShortcut = new()
					{
						Events = [new InputEventKey() { Keycode = Key.F2, ShiftPressed = true }],
					},
					Pressed = BatchRenamePopup.Open,
				},
				new MenuButtonItem()
				{
					Text = "Toggle Locked",
					Icon = "lock",
					KeyShortcut = new()
					{
						Events =
						[
							new InputEventKey()
							{
								CtrlPressed = true,
								ShiftPressed = true,
								Keycode = Key.L,
							},
						],
					},
					Pressed = () =>
					{
						World.EditTarget?.CreatorContext.Selections.ToggleLockSelected();
					},
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Select All",
					Icon = "select-all",
					KeyShortcut = new()
					{
						Events = [new InputEventKey() { CtrlPressed = true, Keycode = Key.A }],
					},
					Pressed = () =>
					{
						World? world = World.EditTarget;
						if (world == null)
							return;
						world.CreatorContext.Selections.SelectChild(world.Environment);
					},
				},
				new MenuButtonItem()
				{
					Text = "Select Descendants",
					Icon = "select-all",
					Pressed = () => SelectionTools.SelectDescendants(),
				},
				new MenuButtonItem()
				{
					Text = "Select Siblings",
					Icon = "select-all",
					Pressed = () => SelectionTools.SelectSiblings(),
				},
				new MenuButtonItem()
				{
					Text = "Select Same Class",
					Icon = "select-all",
					Pressed = () => SelectionTools.SelectSameClass(),
				},
				new MenuSeperatorItem(),
			]
		);

		_menus.Add(
			new() { Title = "Insert", RequireGameOpen = true },
			[
				new MenuButtonItem()
				{
					Text = "New Instance",
					Icon = "plus",
					KeyShortcut = new()
					{
						Events =
						[
							new InputEventKey() { ShiftPressed = true, Keycode = Key.Space },
							new InputEventKey() { CtrlPressed = true, Keycode = Key.I },
						],
					},
					Pressed = () =>
					{
						CreatorService.Interface.OpenInsertMenu();
					},
				},
				new MenuButtonItem()
				{
					Text = "Upload Mesh",
					Icon = "cube",
					Pressed = () =>
					{
						CreatorService.Interface.OpenUploadMeshMenu();
					},
				},
				new MenuButtonItem()
				{
					Text = "Upload Texture",
					Icon = "image-square",
					Pressed = () =>
					{
						CreatorService.Interface.OpenUploadTextureMenu();
					},
				},
				new MenuButtonItem()
				{
					Text = "Upload Sound",
					Icon = "waveform",
					Pressed = () =>
					{
						CreatorService.Interface.OpenUploadSoundMenu();
					},
				},
				new MenuButtonItem()
				{
					Text = "Upload Video",
					Icon = "video",
					Pressed = () =>
					{
						CreatorService.Interface.OpenUploadVideoMenu();
					},
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Record BrickVerse Clip",
					Icon = "video",
					Pressed = () =>
					{
						CaptureService? capture = World.Current?.Capture;
						if (capture == null)
							return;
						if (capture.IsClipRecording)
							capture.StopClipRecording();
						else
							capture.StartClipRecording();
					},
				},
				new MenuButtonItem()
				{
					Text = "Edit & Publish Clip",
					Icon = "video",
					Pressed = () =>
					{
						var capture = World.Current?.Capture;
						BrickVerse.Client.UI.Capture.ClipStudioWindow.Open(this, "creator", capture?.LastClipGameId, capture?.CurrentClipPath);
					},
				},
			]
		);

		_menus.Add(
			new() { Title = "Model", RequireGameOpen = true },
			[
				new MenuButtonItem()
				{
					Text = "Group",
					Icon = "group",
					KeyShortcut = new()
					{
						Events = [new InputEventKey() { CtrlPressed = true, Keycode = Key.G }],
					},
					Pressed = () =>
					{
						World.EditTarget?.CreatorContext.Selections.GroupSelected();
					},
				},
				new MenuButtonItem()
				{
					Text = "Ungroup",
					Icon = "ungroup",
					KeyShortcut = new()
					{
						Events = [new InputEventKey() { CtrlPressed = true, Keycode = Key.U }],
					},
					Pressed = () =>
					{
						World.EditTarget?.CreatorContext.Selections.UngroupSelected();
					},
				},
				new MenuButtonItem()
				{
					Text = "Group Folder",
					Icon = "folder",
					KeyShortcut = new()
					{
						Events =
						[
							new InputEventKey()
							{
								CtrlPressed = true,
								AltPressed = true,
								Keycode = Key.G,
							},
						],
					},
					Pressed = () =>
					{
						World.EditTarget?.CreatorContext.Selections.GroupSelected(
							Datamodel.Creator.CreatorHistory.GroupAsEnum.Folder
						);
					},
				},
				new MenuButtonItem()
				{
					Text = "Group RigidBody",
					Icon = "brick",
					KeyShortcut = new()
					{
						Events =
						[
							new InputEventKey()
							{
								CtrlPressed = true,
								ShiftPressed = true,
								Keycode = Key.G,
							},
						],
					},
					Pressed = () =>
					{
						World.EditTarget?.CreatorContext.Selections.GroupSelected(
							Datamodel.Creator.CreatorHistory.GroupAsEnum.RigidBody
						);
					},
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Drop to Surface",
					Icon = "arrow-down",
					Pressed = () => SelectionTransformTools.DropSelectionToSurface(),
				},
				new MenuButtonItem()
				{
					Text = "Snap Selection to Grid",
					Icon = "grid",
					Pressed = () => SelectionTransformTools.SnapSelectionToGrid(),
				},
				new MenuButtonItem()
				{
					Text = "Reset Local Transform",
					Icon = "arrow-counter-clockwise",
					Pressed = () => SelectionTransformTools.ResetLocalTransform(),
				},
				new MenuSeperatorItem(),
				new MenuButtonItem() { Text = "Align on X", Icon = "align-horizontal-centers", Pressed = () => SelectionTransformTools.AlignToActive(SelectionTransformTools.Axis.X) },
				new MenuButtonItem() { Text = "Align on Y", Icon = "align-vertical-centers", Pressed = () => SelectionTransformTools.AlignToActive(SelectionTransformTools.Axis.Y) },
				new MenuButtonItem() { Text = "Align on Z", Icon = "align-horizontal-centers", Pressed = () => SelectionTransformTools.AlignToActive(SelectionTransformTools.Axis.Z) },
				new MenuButtonItem() { Text = "Distribute on X", Icon = "distribute-horizontal", Pressed = () => SelectionTransformTools.Distribute(SelectionTransformTools.Axis.X) },
				new MenuButtonItem() { Text = "Distribute on Y", Icon = "distribute-vertical", Pressed = () => SelectionTransformTools.Distribute(SelectionTransformTools.Axis.Y) },
				new MenuButtonItem() { Text = "Distribute on Z", Icon = "distribute-horizontal", Pressed = () => SelectionTransformTools.Distribute(SelectionTransformTools.Axis.Z) },
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Copy Transform",
					Icon = "copy",
					Pressed = () => SelectionTransformTools.CopyTransform(),
				},
				new MenuButtonItem()
				{
					Text = "Paste Transform",
					Icon = "clipboard",
					Pressed = () => SelectionTransformTools.PasteTransform(),
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Import",
					Icon = "arrow-down",
					Pressed = () =>
					{
						CreatorService.Interface.PromptImportModel();
					},
				},
				new MenuButtonItem()
				{
					Text = "Export",
					Icon = "arrow-up",
					Pressed = () =>
					{
						CreatorService.Interface.ExportSelectedModel();
					},
				},
			]
		);

		_menus.Add(
			new() { Title = "Tools" },
			[
				new MenuButtonItem()
				{
					Text = "Custom MCP Server",
					Icon = "link",
					Pressed = CustomMcpServer.Open,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Data Store Explorer",
					Icon = "database",
					RequireGameOpen = true,
					Pressed = () => CreatorDataToolsWindow.Open(0),
				},
				new MenuButtonItem()
				{
					Text = "Localization Manager",
					Icon = "translate",
					RequireGameOpen = true,
					Pressed = () => CreatorDataToolsWindow.Open(1),
				},
				new MenuButtonItem()
				{
					Text = "Instance Icon Manager",
					Icon = "image-square",
					RequireGameOpen = true,
					Pressed = () => CreatorDataToolsWindow.Open(2),
				},
				new MenuButtonItem()
				{
					Text = "World Backups & Restore",
					Icon = "history",
					RequireGameOpen = true,
					Pressed = () => CreatorDataToolsWindow.Open(3),
				},
				new MenuButtonItem()
				{
					Text = "Collision Groups Editor",
					Icon = "brick",
					RequireGameOpen = true,
					Pressed = () => CreatorDataToolsWindow.Open(4),
				},
				new MenuButtonItem()
				{
					Text = "Script Analysis & Activity",
					Icon = "bug",
					RequireGameOpen = true,
					Pressed = () => CreatorDataToolsWindow.Open(5),
				},
				new MenuButtonItem()
				{
					Text = "Scene Statistics",
					Icon = "chart-bar",
					RequireGameOpen = true,
					Pressed = SceneStatisticsPopup.Open,
				},
				new MenuButtonItem()
				{
					Text = "Particle Editor",
					Icon = "play-filled",
					RequireGameOpen = true,
					Pressed = ParticleEditorWindow.Open,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Play Test",
					Icon = "play",
					RequireGameOpen = true,
					KeyShortcut = new() { Events = [new InputEventKey() { Keycode = Key.F5 }] },
					Pressed = () =>
					{
						CreatorService.Singleton.StartLocalTest();
					},
				},
				new MenuButtonItem()
				{
					Text = "Play Test Here",
					Icon = "camera",
					RequireGameOpen = true,
					KeyShortcut = new()
					{
						Events = [new InputEventKey() { CtrlPressed = true, Keycode = Key.F5 }],
					},
					Pressed = () =>
					{
						CreatorService.Singleton.StartLocalTest(true);
					},
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Manage Addons",
					Icon = "addon",
					Pressed = CreatorInterface.PopupManageAddons,
				},
				new MenuButtonItem()
				{
					Text = "Input Manager",
					Icon = "keyboard",
					Pressed = CreatorService.Interface.OpenInputManager,
				},
				new MenuButtonItem()
				{
					Text = "Device Emulator",
					Icon = "gamepad",
					RequiredBetaFeature = CreatorBetaFeatures.DeviceEmulator,
					Pressed = DeviceEmulatorPopup.Open,
				},
				new MenuButtonItem()
				{
					Text = "Animation Editor",
					Icon = "play-filled",
					RequiredBetaFeature = CreatorBetaFeatures.AnimationEditor,
					Pressed = CreatorService.Interface.OpenAnimationEditor,
				},
				new MenuAddonSlotItem()
				{
					Text = "Addons",
					Icon = "addon",
					RequireGameOpen = true,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Migrate Coordinates",
					Icon = "route",
					RequireGameOpen = true,
					Pressed = () =>
					{
						CreatorService.MigrateCoordinates(World.Current!);
					},
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Settings",
					Icon = "settings",
					Pressed = () =>
					{
						CreatorService.Interface.OpenSettings();
					},
				},
			]
		);

		_menus.Add(
			new() { Title = "View" },
			[
				new MenuButtonItem()
				{
					Text = "Frame Selection",
					Icon = "focus",
					RequireGameOpen = true,
					Pressed = () => World.EditTarget?.CreatorContext.Freelook.MoveToSelected(),
				},
				new MenuButtonItem()
				{
					Text = "Hide Selection in Editor",
					Icon = "eye-slash",
					RequireGameOpen = true,
					Pressed = SceneVisibilityManager.HideSelection,
				},
				new MenuButtonItem()
				{
					Text = "Isolate Selection",
					Icon = "focus",
					RequireGameOpen = true,
					Pressed = SceneVisibilityManager.IsolateSelection,
				},
				new MenuButtonItem()
				{
					Text = "Show All Editor-Hidden Objects",
					Icon = "eye",
					RequireGameOpen = true,
					Pressed = SceneVisibilityManager.ShowAll,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Toggle Fullscreen",
					Icon = "resize-handle",
					KeyShortcut = new() { Events = [new InputEventKey() { Keycode = Key.F11 }] },
					Pressed = () =>
					{
						CreatorInterface.ToggleFullscreen();
					},
				},
				new MenuButtonItem()
				{
					Text = "Show Runtime Debug Windows",
					Icon = "code",
					Pressed = () =>
					{
						CreatorService.Singleton.ShowRuntimeDebugWindows();
					},
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Toggle Left Dock",
					Pressed = () => ToggleSideDock("Left"),
					Checked = () => IsSideDockVisible("Left"),
				},
				new MenuButtonItem()
				{
					Text = "Toggle Right Dock",
					Pressed = () => ToggleSideDock("Right"),
					Checked = () => IsSideDockVisible("Right"),
				},
				new MenuButtonItem()
				{
					Text = "Toggle Bottom Dock",
					Pressed = () => ToggleSideDock("Bottom"),
					Checked = () => IsSideDockVisible("Bottom"),
				},
			]
		);

		_menus.Add(
			new() { Title = "Dock" },
			[
				DockMenuItem("Explorer", "Explorer", "cube"),
				DockMenuItem("Properties", "Properties", "settings"),
				DockMenuItem("Toolbox", "Toolbox", "tools"),
				DockMenuItem("Files", "FileBrowser", "folder"),
				DockMenuItem("Assets", "AssetManager", "database"),
				DockMenuItem("Output", "Output", "code"),
				DockMenuItem("Problems", "Problems", "code"),
				DockMenuItem("Debugger", "Debugger", "code"),
				DockMenuItem("Terrain Editor", "Terrain Editor", "mountain"),
				DockMenuItem("Forge AI", "Forge", "comments"),
				DockMenuItem("Team Chat", "Team Chat", "users"),
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Reset Dock Layout",
					Icon = "arrow-counter-clockwise",
					Pressed = DockManager.ResetLayout,
				},
			]
		);

		_menus.Add(
			new() { Title = "Help" },
			[
				new MenuButtonItem()
				{
					Text = "Copy System Info",
					Icon = "copy",
					Pressed = () =>
					{
						DisplayServer.ClipboardSet(
							$"System Name: {OS.GetName() + " " + OS.GetVersionAlias()}\nCPU: {OS.GetProcessorName()} cores: {OS.GetProcessorCount()}\nVideo Adapter: {OS.GetVideoAdapterDriverInfo().Join(", ")}"
						);
					},
				},
				new MenuButtonItem()
				{
					Text = "Documentation Home",
					Icon = "book",
					Pressed = CreatorWebLinks.OpenDocs,
				},
				new MenuButtonItem()
				{
					Text = "Documentation for Selection",
					Icon = "book",
					KeyShortcut = new() { Events = [new InputEventKey() { Keycode = Key.F1 }] },
					Pressed = CreatorWebLinks.OpenSelectionDocs,
				},
				new MenuButtonItem()
				{
					Text = "Search Documentation...",
					Icon = "search",
					KeyShortcut = new()
					{
						Events = [new InputEventKey() { Keycode = Key.F1, ShiftPressed = true }],
					},
					Pressed = CreatorWebLinks.OpenSearch,
				},
				new MenuSeperatorItem(),
				new MenuButtonItem()
				{
					Text = "Report a Bug",
					Icon = "bug",
					Pressed = BugReportPopup.Open,
				},
			]
		);

		_menus.Add(
			new() { Title = "Dev", DevOnly = true },
			[
				new MenuButtonItem()
				{
					Text = "Pack Current Project",
					Icon = "archive",
					RequireGameOpen = true,
					Pressed = CreatorService.PackCurrentProject,
				},
				new MenuButtonItem()
				{
					Text = "Link Device",
					Icon = "link",
					Pressed = () =>
					{
						CreatorService.Interface.OpenLinkDevicePrompt();
					},
				},
			]
		);

		_menus.Add(
			new() { Title = "UGC" },
			[
				new MenuButtonItem { Text = "Pixel painter...", Pressed = PixelPainter.Open },
				new MenuButtonItem { Text = "Clothing maker (2D UGC)...", Pressed = PixelPainter.OpenClothing },
				new MenuButtonItem { Text = "Publish 3D UGC...", Pressed = UgcAccessoryWindow.Open },
			]
		);

		// Keep the complete dock and development commands accessible under View and Tools.
		void MergeCommands(string group, string destination)
		{
			var source = _menus.Keys.First(item => item.Title == group);
			var target = _menus.Keys.First(item => item.Title == destination);
			if (!source.DevOnly || Globals.IsInGDEditor)
				_menus[target] = [.. _menus[target], new MenuSeperatorItem(), .. _menus[source]];
			_menus.Remove(source);
		}
		MergeCommands("Dock", "View");
		MergeCommands("Dev", "Tools");
		_menuButtons = GetNode<Control>("Row/ScrollContainer/Layout/MenuButtons");
		_topRightLayout = GetNode<HBoxContainer>("Row/ScrollContainer/Layout/Margin/Layout");
		var publish = new Button
		{
			Text = "Publish",
			Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/upload.svg"),
			ThemeTypeVariation = "CreatorPrimaryButton",
			CustomMinimumSize = new(103, 28),
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
		};
		publish.Pressed += PublishCurrentWorld;
		_topRightLayout.AddChild(publish);
		var account = new CreatorToolbarUserChip { Compact = true };
		_topRightLayout.AddChild(account);
		_topRightLayout.GetNode<Menus.PlayOptionsMenu>("PlayOptions").AddAccountActions(account);
		var title = GetNode<Label>("Row/ScrollContainer/Layout/Project");
		GetNode<HBoxContainer>("Row").AddChild(new CreatorWindowControls(title));
		void UpdateTitle(Control? current)
		{
			string project = CreatorService.CurrentSession?.Metadata.ProjectName ?? "";
			string file = World.Current?.WorldFilePath?.GetFile() ?? "";
			title.Text = current == null ? "" : string.Join("  /  ", new[] { project, file }.Where(x => x.Length > 0));
			title.TooltipText = title.Text;
			publish.Disabled = World.Current == null;
		}
		Tabs.Singleton.CurrentControlChanged += UpdateTitle;
		TreeExiting += () => Tabs.Singleton.CurrentControlChanged -= UpdateTitle;
		UpdateTitle(Tabs.Singleton.CurrentControl);
		BuildDockRail();

		_bvButton = _menuButtons.GetNode<MenuButton>("BV");
		_bvMenu = _bvButton.GetPopup();
		_bvMenu.IdPressed += OnBV;

		foreach ((MenuButtonMenus mbtn, MenuItem[] items) in _menus)
		{
			if (mbtn.DevOnly && !Globals.IsInGDEditor)
				continue;
			MenuButton btnRoot = new()
			{
				Text = mbtn.Title,
				Alignment = HorizontalAlignment.Left,
				Flat = false,
				SwitchOnHover = true,
				FocusMode = FocusModeEnum.All,
			};
			PopupMenu menu = btnRoot.GetPopup();

			mbtn.Button = btnRoot;
			mbtn.Popup = menu;

			menu.IdPressed += idx =>
			{
				if (mbtn.IdToItem[(int)idx] is MenuButtonItem btn)
				{
					btn.Pressed?.Invoke();
					RefreshCheckedItems(mbtn);
				}
			};

			int addedCount = 0;
			foreach (MenuItem item in items)
			{
				if (item is MenuButtonItem btnI)
				{
					int id = addedCount;
					mbtn.IdToItem[id] = item;
					if (btnI is MenuAddonSlotItem addonSlot)
					{
						_addonSlotMenu = new();
						menu.AddSubmenuNodeItem(btnI.Text, _addonSlotMenu, id);
					}
					else
					{
						menu.AddItem(btnI.Text, id);
					}

					int index = menu.GetItemIndex(id);

					btnI.Index = index;

					if (btnI.Checked != null)
					{
						menu.SetItemAsCheckable(index, true);
						menu.SetItemChecked(index, btnI.Checked.Invoke());
					}

					if (btnI.Icon != null)
					{
						menu.SetItemIcon(index, Globals.LoadUIIcon(btnI.Icon));
					}

					if (btnI.KeyShortcut != null)
					{
						// Setup Ctrl Auto remap for mac
						foreach (var ev in btnI.KeyShortcut.Events)
						{
							var ek = ev.As<InputEventKey>();
							if (ek.CtrlPressed)
							{
								ek.CommandOrControlAutoremap = true;
							}
						}
						menu.SetItemShortcut(index, btnI.KeyShortcut);
					}
					if (btnI.RequiredBetaFeature != null)
					{
						bool enabled = CreatorBetaFeatures.IsEnabled(btnI.RequiredBetaFeature);
						menu.SetItemDisabled(index, !enabled);
						menu.SetItemTooltip(
							index,
							enabled
								? "Experimental Creator feature"
								: $"Enable {btnI.Text} in Beta Features first"
						);
					}
					addedCount++;
				}
				else if (item is MenuSeperatorItem st)
				{
					menu.AddSeparator(st.Text ?? "", 1000);
					addedCount++;
				}
			}

			_menuButtons.AddChild(btnRoot);
			btnRoot.Flat = true;
			btnRoot.AddThemeColorOverride("font_color", new Color("A3A5AB"));
			btnRoot.AddThemeFontSizeOverride("font_size", 12);
			btnRoot.SizeFlagsVertical = SizeFlags.ShrinkCenter;
			menu.AboutToPopup += () => RefreshCheckedItems(mbtn);
		}

		foreach (Timer timer in FindChildren("*", "Timer", true, false).Cast<Timer>())
		{
			timer.IgnoreTimeScale = true;
			timer.WaitTime = 0.01;
		}

		SwitchTo(null);
	}

	public override void _ExitTree()
	{
		CreatorBetaFeatures.FeatureChanged -= OnBetaFeatureChanged;
	}

	private static void PublishCurrentWorld()
	{
		if (World.Current is World world)
			CreatorService.Interface.OpenWorldPublish(world);
		else
			CreatorService.Interface.PopupAlert("No world is currently open to publish.");
	}

	private void BuildDockRail()
	{
		var rail = GetNode<VBoxContainer>("../DockRail/Layout/Scroll/Actions");
		rail.AddChild(new Control());
		var workspace = rail.GetNode<Control>("../../../..");
		var market = new PanelContainer { Name = "Marketplace", Visible = false, ZIndex = 2 };
		workspace.CallDeferred(Node.MethodName.AddChild, market);
		var right = workspace.GetNode<Control>("Splitter/Right");
		void FitMarket()
		{
			market.Position = new(48, 121);
			market.Size = new((right.IsVisibleInTree() ? right.GlobalPosition.X - workspace.GlobalPosition.X : workspace.Size.X) - 48, workspace.Size.Y - 151);
		}
		right.ItemRectChanged += FitMarket;
		workspace.Resized += FitMarket;
		FitMarket();
		rail.AddThemeConstantOverride("separation", 6);
		var choices = new Dictionary<string, Button>();
		foreach (var (panel, icon, tooltip) in new[]
		{
			("Toolbox", "box", "Toolbox"),
			("FileBrowser", "folder", "Project files"),
			("Marketplace", "layers", "Expanded marketplace"),
			("AssetManager", "package", "Asset manager"),
			("Terrain Editor", "mountain", "Terrain"),
			("Script", "file-code", "Script editor"),
			("Forge", "sparkles", "Forge AI"),
			("Team", "users", "Collaboration"),
			("Team Chat", "messages", "Team chat"),
			("Explorer", "network", "Explorer"),
			("Properties", "settings-2", "Properties"),
			("Output", "terminal", "Output"),
			("Problems", "triangle-alert", "Problems"),
			("Debugger", "code-xml", "Debugger"),
			("Search", "search", "Find in files"),
			("History", "history", "World backups and restore"),
			("Commands", "layout-grid", "Command palette"),
			("Settings", "settings", "Editor settings"),
		})
		{
			bool dock = panel is not ("Settings" or "Team" or "Search" or "History" or "Commands");
			if (panel is "Explorer" or "Output" or "Search")
			{
				var separator = new ColorRect
				{
					Color = new Color("303236"), CustomMinimumSize = new(24, 1),
					SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
				};
				rail.AddChild(separator);
			}
			var button = new Button
			{
				Icon = GD.Load<Texture2D>(icon == "messages" ? "res://assets/textures/ui-icons/messages.svg"
					: $"res://assets/textures/creator/lucide/{icon}.svg"),
				IconAlignment = HorizontalAlignment.Center, ThemeTypeVariation = "CreatorRailButton",
				TooltipText = tooltip, ToggleMode = dock,
				CustomMinimumSize = new Vector2(34, 34),
				SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
			};
			button.Pressed += () =>
			{
				if (panel == "Marketplace")
				{
					if (market.GetChildCount() == 0)
					{
						var layout = new VBoxContainer();
						market.AddChild(layout);
						var header = new HBoxContainer { CustomMinimumSize = new(0, 34) };
						layout.AddChild(header);
						header.AddChild(new Label { Text = "  Assets", ThemeTypeVariation = "CreatorDockHeaderLabel", SizeFlagsHorizontal = SizeFlags.ExpandFill });
						var close = new Button { TooltipText = "Close marketplace", ThemeTypeVariation = "CreatorIconButton",
							Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/x.svg") };
						close.Pressed += () => { market.Hide(); SyncRail(DockManager.Workspace); };
						header.AddChild(close);
						var browser = GD.Load<PackedScene>("res://scenes/creator/docks/toolbox/toolbox.tscn").Instantiate<Control>();
						browser.GetNode<Toolbox>("Content").Expanded = true;
						layout.AddChild(browser);
					}
					market.Visible = !market.Visible;
					if (!market.Visible)
						SyncRail(DockManager.Workspace);
					return;
				}
				market.Hide();
				if (panel == "Search")
					FindInFilesPopup.Open();
				else if (panel == "Commands")
					CommandPalettePopup.Open();
				else if (panel == "History")
				{
					if (CreatorService.CurrentSession != null) CreatorDataToolsWindow.Open(3);
				}
				else if (panel == "Settings")
					CreatorService.Interface.OpenSettings();
				else if (panel == "Team")
				{
					var service = TeamCreate.TeamCreateService.Instance;
					if (service == null)
					{
						service = new TeamCreate.TeamCreateService();
						CreatorService.Interface.AddChild(service);
					}
					service.ShowSessionWindow();
				}
				else if (panel == "Forge")
					DockManager.OpenPanel("Forge");
				else if (panel == "Script")
					DockManager.ApplyWorkspace("Script");
				else if (panel == "Terrain Editor")
					DockManager.OpenPanel(panel);
				else
					DockManager.OpenPanel(panel);
			};
			if (panel == "Settings")
				rail.GetNode<VBoxContainer>("../..").AddChild(button);
			else rail.AddChild(button);
			if (panel == "History") button.Disabled = CreatorService.CurrentSession == null;
			if (dock && panel is not ("Marketplace" or "Script"))
			{
				var menu = new PopupMenu();
				button.AddChild(menu);
				menu.AddItem("Show " + tooltip, 0);
				menu.AddItem("Open in separate window", 1);
				menu.AddSeparator();
				menu.AddItem("Close panel", 2);
				menu.IdPressed += id =>
				{
					if (id == 0) DockManager.OpenPanel(panel);
					else if (id == 1)
					{
						if (DockManager.OpenPanel(panel)) DockManager.PopOutPanel(panel);
					}
					else if (id == 2) DockManager.ClosePanel(panel);
					RefreshRail();
				};
				button.GuiInput += input =>
				{
					if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true, DoubleClick: true })
					{
						button.AcceptEvent();
						button.SetPressedNoSignal(false);
						DockManager.CollapsePanel(panel);
						return;
					}
					if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }) return;
					menu.SetItemDisabled(menu.GetItemIndex(2), !DockManager.IsPanelOpen(panel));
					menu.Position = (Vector2I)button.GetScreenPosition() + new Vector2I(38, 0);
					menu.Popup();
					button.AcceptEvent();
				};
			}
			button.MouseEntered += () =>
			{
				if (workspace.GetNodeOrNull("RailHint") != null) return;
				var hint = new Label
				{
					Name = "RailHint", Text = tooltip, MouseFilter = MouseFilterEnum.Ignore,
					ZIndex = 20, ThemeTypeVariation = "CreatorViewportLabel",
					Position = new(52, button.GlobalPosition.Y - workspace.GlobalPosition.Y + 4),
				};
				workspace.AddChild(hint);
				button.TooltipText = "";
				void RemoveHint()
				{
					button.MouseExited -= RemoveHint;
					button.Pressed -= RemoveHint;
					button.TooltipText = tooltip;
					if (IsInstanceValid(hint)) hint.QueueFree();
				}
				button.MouseExited += RemoveHint;
				button.Pressed += RemoveHint;
			};
			choices[panel] = button;
			button.Pressed += RefreshRail;
			button.Draw += () =>
			{
				if (button.ButtonPressed)
					button.DrawRect(new Rect2(-6, 5, 2, 24), new Color("B8C9E2"));
			};
		}
		void RefreshRail()
		{
			foreach ((string id, Button button) in choices)
			{
				if (id == "History") button.Disabled = CreatorService.CurrentSession == null;
				if (!button.ToggleMode) continue;
				bool active = id switch
				{
					"Marketplace" => market.Visible,
					"Script" => DockManager.Workspace == "Script" && DockManager.IsPanelActive("FileBrowser"),
					"FileBrowser" => DockManager.Workspace != "Script" && DockManager.IsPanelActive(id),
					_ => DockManager.IsPanelActive(id),
				};
				button.SetPressedNoSignal(active && (!market.Visible || id is "Marketplace" or "Explorer" or "Properties"));
			}
		}
		void SyncRail(string workspace)
		{
			market.Hide();
			RefreshRail();
		}
		void OnPanelOpened(string id)
		{
			market.Hide();
			RefreshRail();
		}
		market.VisibilityChanged += RefreshRail;
		workspace.GetNode<Control>("Splitter/Right").VisibilityChanged += RefreshRail;
		workspace.GetNode<Control>("Splitter/Left").VisibilityChanged += RefreshRail;
		DockManager.PanelStateChanged += RefreshRail;
		DockManager.PanelOpened += OnPanelOpened;
		DockManager.WorkspaceChanged += SyncRail;
		TreeExiting += () =>
		{
			DockManager.PanelStateChanged -= RefreshRail;
			DockManager.PanelOpened -= OnPanelOpened;
			DockManager.WorkspaceChanged -= SyncRail;
		};
		Callable.From(() => SyncRail(DockManager.Workspace)).CallDeferred();
		SyncRail(DockManager.Workspace);
	}

	private void OnBetaFeatureChanged(string flag, bool enabled)
	{
		foreach ((MenuButtonMenus menu, MenuItem[] items) in _menus)
		{
			foreach (MenuItem item in items)
			{
				if (item is not MenuButtonItem button || button.RequiredBetaFeature != flag)
					continue;
				menu.Popup.SetItemDisabled(button.Index, !enabled);
				menu.Popup.SetItemTooltip(
					button.Index,
					enabled
						? "Experimental Creator feature"
						: $"Enable {button.Text} in Beta Features first"
				);
			}
		}
	}

	private Control? GetSideDock(string sideName)
	{
		string path =
			sideName == "Bottom" ? "../Splitter/Center/BottomTabs" : $"../Splitter/{sideName}";
		return GetNodeOrNull<Control>(path);
	}

	private static MenuButtonItem DockMenuItem(string text, string panelId, string icon)
	{
		return new MenuButtonItem
		{
			Text = text,
			Icon = icon,
			Pressed = () =>
			{
				if (DockManager.IsPanelOpen(panelId))
					DockManager.ClosePanel(panelId);
				else
					DockManager.OpenPanel(panelId);
			},
			Checked = () => DockManager.IsPanelOpen(panelId),
		};
	}

	private void ToggleSideDock(string sideName)
	{
		Control? dock = GetSideDock(sideName);
		switch (dock)
		{
			case null:
				GD.PushWarning($"View menu could not find GUI/Splitter/{sideName}.");
				return;
			case CollapsiblePanel collapsible:
				collapsible.Toggle();
				return;
			default:
				dock.Visible = !dock.Visible;
				dock.MouseFilter = dock.Visible
					? Control.MouseFilterEnum.Stop
					: Control.MouseFilterEnum.Ignore;
				break;
		}
	}

	private bool IsSideDockVisible(string sideName)
	{
		return GetSideDock(sideName) switch
		{
			CollapsiblePanel collapsible => !collapsible.Collapsed,
			Control dock => dock.Visible,
			_ => false,
		};
	}

	private static void RefreshCheckedItems(MenuButtonMenus menuDefinition)
	{
		foreach (MenuItem item in menuDefinition.IdToItem.Values)
		{
			if (item is MenuButtonItem { Checked: not null } button)
				menuDefinition.Popup.SetItemChecked(button.Index, button.Checked.Invoke());
		}
	}

	public void UpdateAddonMenu(AddonObject obj)
	{
		// Get or create the dictionary for this root
		if (!_addonDataByRoot.TryGetValue(obj.Root, out var rootAddons))
		{
			rootAddons = [];
			_addonDataByRoot[obj.Root] = rootAddons;
		}

		if (!rootAddons.TryGetValue(obj.Identifier, out AddonMenuData? data))
		{
			rootAddons[obj.Identifier] = new() { AddonObject = obj };
			data = rootAddons[obj.Identifier];
		}

		data.AddonObject = obj;

		// Update the menu if is the current root
		if (obj.Root == _currentRoot)
		{
			UpdateAddonMenuInUI(obj, data);
		}
	}

	private void UpdateAddonMenuInUI(AddonObject obj, AddonMenuData data)
	{
		if (!data.Visible)
		{
			// Create new addon item
			_addonItemId++;

			_addonSlotMenu.AddSubmenuNodeItem(obj.AddonName, new(), _addonItemId);
			int index = _addonSlotMenu.GetItemIndex(_addonItemId);
			data.Index = index;
			data.Visible = true;
			data.ItemId = _addonItemId;

			PopupMenu mMenu = _addonSlotMenu.GetItemSubmenuNode(data.Index);
			mMenu.IndexPressed += ind =>
			{
				data.IndexToToolItem[(int)ind].Pressed.Invoke();
			};
		}

		_addonSlotMenu.SetItemText(data.Index, obj.AddonName);

		PopupMenu menu = _addonSlotMenu.GetItemSubmenuNode(data.Index);
		data.IndexToToolItem.Clear();
		menu.Clear();

		// Create tool items
		int i = 0;
		foreach (AddonToolItem item in obj.ToolItems)
		{
			int myI = i++;
			menu.AddItem(item.Text);
			data.IndexToToolItem[menu.GetItemIndex(myI)] = item;
		}
	}

	public void RemoveAddonMenu(AddonObject obj)
	{
		if (
			_addonDataByRoot.TryGetValue(obj.Root, out var rootAddons)
			&& rootAddons.TryGetValue(obj.Identifier, out AddonMenuData? data)
		)
		{
			// Remove from UI if it's currently displayed
			if (obj.Root == _currentRoot && data.Visible)
			{
				_addonSlotMenu.RemoveItem(_addonSlotMenu.GetItemIndex(data.ItemId));
			}

			rootAddons.Remove(obj.Identifier);

			// Clean up empty root dictionaries
			if (rootAddons.Count == 0)
			{
				_addonDataByRoot.Remove(obj.Root);
			}
		}
	}

	public void SwitchTo(World? game)
	{
		bool disabled = game == null;

		try
		{
			foreach ((MenuButtonMenus mbtn, MenuItem[] items) in _menus)
			{
				if (mbtn.DevOnly)
					continue;
				if (mbtn.RequireGameOpen)
				{
					mbtn.Button.Disabled = disabled;
				}
				foreach (MenuItem item in items)
				{
					if (
						item is MenuButtonItem btnI
						&& (btnI.RequireGameOpen || btnI.RequiredBetaFeature != null)
					)
					{
						try
						{
							bool betaDisabled =
								btnI.RequiredBetaFeature != null
								&& !CreatorBetaFeatures.IsEnabled(btnI.RequiredBetaFeature);
							mbtn.Popup.SetItemDisabled(
								btnI.Index,
								btnI.RequireGameOpen && disabled || betaDisabled
							);
						}
						catch (Exception e)
						{
							GD.PrintErr($"Error setting menu item disabled: {e}");
						}
					}
				}
			}
		}
		catch (Exception e)
		{
			GD.PrintErr($"Error switching menu to game {game?.Name}: {e}");
		}

		// Switch addon menus to the new root
		SwitchAddonRoot(game);
	}

	private void SwitchAddonRoot(World? newRoot)
	{
		// Remove all current addon menus from UI
		if (
			_currentRoot != null
			&& _addonDataByRoot.TryGetValue(_currentRoot, out var currentAddons)
		)
		{
			foreach (var data in currentAddons.Values)
			{
				if (data.Visible)
				{
					_addonSlotMenu.RemoveItem(_addonSlotMenu.GetItemIndex(data.ItemId));
					data.Visible = false;
				}
			}
		}

		// Add addon menus for the new root to UI
		_currentRoot = newRoot;
		if (newRoot != null && _addonDataByRoot.TryGetValue(newRoot, out var newAddons))
		{
			foreach (var kvp in newAddons)
			{
				UpdateAddonMenuInUI(kvp.Value.AddonObject, kvp.Value);
			}
		}
	}

	private void OnBV(long idx)
	{
		switch (idx)
		{
			case 0: // About BrickVerse
			{
				CreatorService.Interface.PopupCredits();
				break;
			}
			case 1: // Startup splash
			{
				StartupSplash.Singleton.Show();
				break;
			}
		}
	}
}
