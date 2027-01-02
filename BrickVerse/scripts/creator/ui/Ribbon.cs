// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using BrickVerse.Creator.Managers;
using BrickVerse.Creator.Settings;
using BrickVerse.Creator.TeamCreate;
using BrickVerse.Creator.UI.Docking;
using BrickVerse.Creator.UI.Popups;
using BrickVerse.Creator.Utils;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;

namespace BrickVerse.Creator.UI;

public sealed partial class Ribbon : Control
{
	private static readonly HashSet<string> PartInsertClasses = new(StringComparer.Ordinal)
	{
		"Part",
		"Truss",
		"Mesh",
		"EditableMeshPart",
		"Seat",
		"VehicleSeat",
	};
	private static readonly HashSet<string> GuiInsertClasses = new(StringComparer.Ordinal)
	{
		"GUI",
		"GUI3D",
		"UIView",
		"UILabel",
		"UIButton",
		"UIImage",
		"UIVideoFrame",
		"UITextInput",
		"UIHLayout",
		"UIVLayout",
		"UIHFlow",
		"UIVFlow",
		"UIGradient",
		"UIGridLayout",
		"UIScrollView",
		"UIViewport",
		"UICorner",
		"UIStroke",
		"UIShadow",
		"UIAspectRatioRestraint",
	};
	private static readonly HashSet<string> ScriptInsertClasses = new(StringComparer.Ordinal)
	{
		"ClientScript",
		"ServerScript",
		"ModuleScript",
	};

	[Export]
	private ButtonGroup _ribbonGroup = null!;

	private TabContainer _taskTabs = null!;

	private Button _selectButton = null!;
	private Button _moveButton = null!;
	private Button _rotateButton = null!;
	private Button _scaleButton = null!;
	private Button _brushButton = null!;
	private HBoxContainer _quickActions = null!;
	private HBoxContainer _codeEditorActions = null!;
	private Button _formatButton = null!;
	private Button _saveButton = null!;
	private Button _findButton = null!;
	private bool _showingCodeActions;
	private string _lastSelectionSignature = "";

	public override void _Ready()
	{
		_taskTabs = GetNode<TabContainer>("Layout/TaskTabs");
		HBoxContainer home = _taskTabs.GetNode<HBoxContainer>("Home/Margin/Buttons");
		HBoxContainer model = _taskTabs.GetNode<HBoxContainer>("Model/Margin/Buttons");
		HBoxContainer ui = _taskTabs.GetNode<HBoxContainer>("UI/Margin/Buttons");
		_quickActions = _taskTabs.GetNode<HBoxContainer>("Tools/Margin/Buttons");
		_codeEditorActions = _taskTabs.GetNode<HBoxContainer>("Script/Margin/Buttons");
		_selectButton = home.GetNode<Button>("Select");
		_moveButton = home.GetNode<Button>("Move");
		_rotateButton = home.GetNode<Button>("Rotate");
		_scaleButton = home.GetNode<Button>("Scale");
		_brushButton = model.GetNode<Button>("Brush");
		_brushButton.GuiInput += OnBrushGuiInput;
		_formatButton = _codeEditorActions.GetNode<Button>("Format");
		_saveButton = _codeEditorActions.GetNode<Button>("Save");
		_findButton = _codeEditorActions.GetNode<Button>("Find");
		_formatButton.Pressed += FormatActiveDocument;
		_saveButton.Pressed += SaveActiveDocument;
		_findButton.Pressed += FindInActiveDocument;

		Button colorButton = model.GetNode<Button>("Color");
		Control paintColorView = model.GetNode<Control>("Paint/Color");
		Button materialButton = model.GetNode<Button>("Material");
		Button insertButton = home.GetNode<Button>("Insert");
		Button forgeButton = _quickActions.GetNode<Button>("Forge");
		Button terrainButton = model.GetNode<Button>("Terrain");
		Button animatorButton = model.GetNode<Button>("Animator");
		Button toolboxButton = _quickActions.GetNode<Button>("Toolbox");
		Button shapesButton = model.GetNode<Button>("Shapes");
		Button inputManagerButton = _taskTabs.GetNode<Button>("UI/Margin/Buttons/InputManager");
		AddTaskAction("Find in Place", "search", FindInFilesPopup.Open);
		AddTaskAction("Data Stores", "database", () => CreatorDataToolsWindow.Open(0));
		AddTaskAction("Localization", "translate", () => CreatorDataToolsWindow.Open(1));
		AddTaskAction("Instance Icons", "image-square", () => CreatorDataToolsWindow.Open(2));
		AddTaskAction("Backups", "history", () => CreatorDataToolsWindow.Open(3));
		AddTaskAction("Collisions", "brick", () => CreatorDataToolsWindow.Open(4));
		AddTaskAction("Analysis", "bug", () => CreatorDataToolsWindow.Open(5));
		AddTaskAction("Scene Stats", "chart-bar", SceneStatisticsPopup.Open);
		AddTaskMenu(
			"3D Modeling",
			"cube",
			[
				"Component Editor",
				"Modifier Stack",
				"UV Editor",
				"PBR Material Editor",
				"Texture Paint",
				"Import Editable OBJ",
				"Export Editable OBJ",
				"Upload Selected Mesh",
			],
			id =>
			{
				if (id == 0) MeshComponentEditorWindow.Open();
				else if (id == 1) ModifierStackWindow.Open();
				else if (id == 2) UVEditorWindow.Open();
				else if (id == 3) MaterialEditorWindow.Open();
				else if (id == 4) TexturePaintWindow.Open();
				else if (id == 5) EditableMeshTools.PromptImportObj();
				else if (id == 6) EditableMeshTools.PromptExportObj();
				else BlenderBridgeManager.UploadSelection();
			}
		);
		AddTaskMenu(
			"Blender",
			"computer-tower",
			["Start Live Link", "Push Creator → Blender", "Pull Blender → Creator", "Open Exchange Folder", "Stop Live Link"],
			id =>
			{
				if (id == 0) BlenderBridgeManager.StartForSelection();
				else if (id == 1) BlenderBridgeManager.PushSelection();
				else if (id == 2) BlenderBridgeManager.PullNow();
				else if (id == 3) BlenderBridgeManager.OpenExchangeFolder();
				else BlenderBridgeManager.Stop();
			}
		);
		AddTaskAction("Particles", "play-filled", ParticleEditorWindow.Open);
		AddTaskAction("Input", "keyboard", CreatorService.Interface.OpenInputManager);

		PopulateShapesMenu(shapesButton);
		AddModelTools(model);
		AddUITools(ui);


		StyleBoxFlat colorPreview = (StyleBoxFlat)
			colorButton.GetNode<Panel>("Preview").GetThemeStylebox("panel");
		colorButton.Pressed += () =>
		{
			ColorPicker.Singleton.SwitchTo(
				colorButton,
				colorPreview.BgColor,
				value =>
				{
					colorPreview.BgColor = value;
					paintColorView.Modulate = value;
					CreatorService.Interface.TargetPartColor = value;
				}
			);
		};

		TextureRect materialPreview = materialButton.GetNode<TextureRect>("Preview/Texture");

		PopupPanel materialPopup = materialButton.GetNode<PopupPanel>("Popup");
		Control materialPopupSpawn = materialButton.GetNode<Control>("PopupSpawn");
		ItemList materialContainer = materialPopup.GetNode<ItemList>("Container");

		foreach (string name in Enum.GetNames<Part.PartMaterialEnum>())
		{
			string previewPath = "res://assets/textures/parts/"
				.PathJoin(name)
				.PathJoin("albedo.jpg");
			Texture2D? previewTex = null;
			if (ResourceLoader.Exists(previewPath))
			{
				previewTex = GD.Load<Texture2D>(previewPath);
			}
			materialContainer.AddItem(name, previewTex);
		}
		materialContainer.ItemSelected += idx =>
		{
			materialPreview.Texture = materialContainer.GetItemIcon((int)idx);
			string materialName = materialContainer.GetItemText((int)idx);
			if (
				Enum.TryParse(
					typeof(Part.PartMaterialEnum),
					materialName,
					out object? PartMaterialEnum
				)
			)
			{
				CreatorService.Interface.TargetPartMaterial =
					(Part.PartMaterialEnum)PartMaterialEnum;
			}
		};

		materialButton.Pressed += () =>
		{
			Vector2 popupPosition = materialPopupSpawn.GlobalPosition;
			Rect2I rect = new() { Position = (Vector2I)popupPosition, Size = materialPopup.Size };
			materialPopup.Popup(rect);
		};
		materialContainer.Select(0);

		insertButton.Pressed += () =>
		{
			CreatorService.Interface.OpenInsertMenu();
		};
		WireHomeInsertShortcuts(home);

		// Ribbon can become ready before sibling dock hosts. Defer dynamic panel
		// insertion so DockHost has initialized its body and tab bar first.
		Callable.From(AddTeamChatPanel).CallDeferred();
		if (TeamCreateService.Instance != null)
			TeamCreateService.Instance.StateChanged += RefreshTeamChatTab;
		RefreshTeamChatTab();

		forgeButton.Pressed += () => DockManager.OpenPanel("Forge");
		terrainButton.Pressed += () =>
		{
			DockManager.ApplyWorkspace("Terrain");
			World.Current?.Container?.GrabFocus();
		};
		animatorButton.Pressed += CreatorService.Interface.OpenAnimationEditor;
		toolboxButton.Pressed += () => DockManager.OpenPanel("Toolbox");
		inputManagerButton.Pressed += CreatorService.Interface.OpenInputManager;
		Tabs.Singleton.CurrentControlChanged += OnCurrentControlChanged;
		OnCurrentControlChanged(Tabs.Singleton.CurrentControl);

		ConfigureToolbar(home, model, shapesButton, terrainButton, forgeButton, toolboxButton);
		_ribbonGroup.Pressed += OnRibbonChanged;
		_selectButton.Toggled += pressed =>
		{
			if (pressed)
				ActivateTool(ToolModeEnum.Select);
		};
		_moveButton.Toggled += pressed =>
		{
			if (pressed)
				ActivateTool(ToolModeEnum.Move);
		};
		_rotateButton.Toggled += pressed =>
		{
			if (pressed)
				ActivateTool(ToolModeEnum.Rotate);
		};
		_scaleButton.Toggled += pressed =>
		{
			if (pressed)
				ActivateTool(ToolModeEnum.Scale);
		};
	}

	private static TextEditor.TextEditorContainer? ActiveTextEditor() =>
		Tabs.Singleton?.CurrentControl as TextEditor.TextEditorContainer;

	public override void _Process(double delta)
	{
		Instance[] selected = World.EditTarget?.CreatorContext?.Selections?.GetSelected() ?? [];
		string signature = string.Join(',', selected.Select(instance => instance.ObjectID));
		if (signature == _lastSelectionSignature)
			return;
		_lastSelectionSignature = signature;
		if (selected.Length == 0)
			return;
		if (selected.Any(instance => instance is UIField))
			_taskTabs.CurrentTab = 2;
		else if (selected.Any(instance => instance is BrickVerse.Datamodel.Script))
			_taskTabs.CurrentTab = 3;
		else if (_taskTabs.CurrentTab is 2 or 3)
			_taskTabs.CurrentTab = 0;
	}

	private void FormatActiveDocument() => ActiveTextEditor()?.EditorRoot.FormatDocument();

	private void SaveActiveDocument() => ActiveTextEditor()?.EditorRoot.SaveDocument();

	private void FindInActiveDocument() => ActiveTextEditor()?.EditorRoot.OpenFind();

	private void AddModelTools(HBoxContainer model)
	{
		AddModelAction(
			model,
			"Group",
			"group",
			"Group as a Model or Folder",
			button =>
			{
				PopupMenu menu = new();
				button.AddChild(menu);
				menu.AddItem("Group as Model", 0);
				menu.AddItem("Group as Folder", 1);
				menu.IdPressed += id =>
					World.EditTarget?.CreatorContext.Selections.GroupSelected(
						id == 1
							? CreatorHistory.GroupAsEnum.Folder
							: CreatorHistory.GroupAsEnum.Model
					);
				button.Pressed += () =>
				{
					menu.Position = (Vector2I)(
						button.GlobalPosition + new Vector2(0, button.Size.Y)
					);
					menu.Popup();
				};
			}
		);
		AddModelAction(
			model,
			"Pivot",
			"pivot",
			"Edit the selected object's local pivot with move and rotate handles",
			button => button.Pressed += () => ActivateTool(ToolModeEnum.Pivot)
		);
		AddModelAction(
			model,
			"Reset Pivot",
			"reset-pivot",
			"Restore selected pivots to their object origins",
			button => button.Pressed += ResetPivots
		);
		AddModelAction(
			model,
			"Anchor",
			"anchor",
			"Anchor or unanchor selected physical instances",
			button =>
			{
				PopupMenu menu = new();
				button.AddChild(menu);
				menu.AddItem("Toggle Selected", 0);
				menu.AddItem("Anchor All Descendants", 1);
				menu.AddItem("Unanchor All Descendants", 2);
				menu.IdPressed += id => SetAnchored((int)id);
				button.Pressed += () =>
				{
					menu.Position = (Vector2I)(
						button.GlobalPosition + new Vector2(0, button.Size.Y)
					);
					menu.Popup();
				};
			}
		);
		AddModelAction(
			model,
			"Lock",
			"lock",
			"Lock or unlock selected instances",
			button =>
				button.Pressed += () =>
					World.EditTarget?.CreatorContext.Selections.ToggleLockSelected()
		);
		AddModelAction(
			model,
			"Align",
			"align",
			"Set World or Local transform orientation",
			button =>
			{
				PopupMenu menu = new();
				button.AddChild(menu);
				menu.AddItem("World orientation", 0);
				menu.AddItem("Local orientation", 1);
				menu.AddItem("Align rotation to world", 2);
				menu.IdPressed += id => SetAlignment((int)id);
				button.Pressed += () =>
				{
					menu.Position = (Vector2I)(
						button.GlobalPosition + new Vector2(0, button.Size.Y)
					);
					menu.Popup();
				};
			}
		);
		AddModelAction(
			model,
			"Weld",
			"weld",
			"Create a Weld between two selected physical instances",
			button => button.Pressed += CreateWeld
		);
		AddModelAction(
			model,
			"Mesh Edit",
			"shapes/shapes",
			"Non-destructive and topology operations for EditableMeshPart selections",
			button =>
			{
				PopupMenu menu = new();
				button.AddChild(menu);
				menu.AddItem("Subdivide", 0);
				menu.AddItem("Merge by Distance", 1);
				menu.AddSeparator();
				menu.AddItem("Project UVs: XZ", 2);
				menu.AddItem("Project UVs: XY", 3);
				menu.AddItem("Project UVs: YZ", 4);
				menu.AddSeparator();
				menu.AddItem("Flip Faces", 5);
				menu.IdPressed += id =>
				{
					if (id == 0)
						EditableMeshTools.Subdivide();
					else if (id == 1)
						EditableMeshTools.MergeByDistance();
					else if (id == 2)
						EditableMeshTools.ProjectUVs(EditableMesh.MeshProjectionPlane.XZ);
					else if (id == 3)
						EditableMeshTools.ProjectUVs(EditableMesh.MeshProjectionPlane.XY);
					else if (id == 4)
						EditableMeshTools.ProjectUVs(EditableMesh.MeshProjectionPlane.YZ);
					else
						EditableMeshTools.FlipFaces();
				};
				button.Pressed += () =>
				{
					menu.Position = (Vector2I)(button.GlobalPosition + new Vector2(0, button.Size.Y));
					menu.Popup();
				};
			}
		);
		AddModelAction(
			model,
			"Effects",
			"effects",
			"Insert an effect, attachment, or light",
			AddEffectsMenu
		);
	}

	private enum UILayoutPreset
	{
		TopLeft,
		TopCenter,
		TopRight,
		Center,
		BottomLeft,
		BottomCenter,
		BottomRight,
		FullScreen,
		Header,
		Footer,
		ResponsiveCard,
		Responsive,
		Fixed,
	}

	private enum UIArrange
	{
		Left,
		CenterX,
		Right,
		Top,
		CenterY,
		Bottom,
		MatchWidth,
		MatchHeight,
		MatchSize,
	}

	private readonly record struct UILayoutState(
		Vector2 PositionOffset,
		Vector2 PositionRelative,
		Vector2 SizeOffset,
		Vector2 SizeRelative,
		Vector2 PivotPoint,
		Vector2 MinimumSize,
		Vector2 MaximumSize
	);

	private void AddUITools(HBoxContainer ui)
	{
		AddModelAction(
			ui,
			"Layout",
			"align",
			"Apply responsive anchor and layout presets",
			button =>
			{
				PopupMenu menu = new();
				button.AddChild(menu);
				string[] labels =
				[
					"Top Left",
					"Top Center",
					"Top Right",
					"Center",
					"Bottom Left",
					"Bottom Center",
					"Bottom Right",
					"Stretch Full Screen",
					"Stretch Header",
					"Stretch Footer",
					"Responsive Center Card",
				];
				for (int i = 0; i < labels.Length; i++)
					menu.AddItem(labels[i], i);
				menu.AddSeparator();
				menu.AddItem(
					"Convert Current Layout to Responsive",
					(int)UILayoutPreset.Responsive
				);
				menu.AddItem("Convert Current Layout to Fixed Pixels", (int)UILayoutPreset.Fixed);
				menu.IdPressed += id => ApplyUILayout((UILayoutPreset)id);
				button.Pressed += () =>
				{
					menu.Position = (Vector2I)(
						button.GlobalPosition + new Vector2(0, button.Size.Y)
					);
					menu.Popup();
				};
			}
		);
		AddModelAction(
			ui,
			"Responsive",
			"scale",
			"Convert the current visual rectangle to device-independent percentages",
			button => button.Pressed += () => ApplyUILayout(UILayoutPreset.Responsive)
		);
		AddModelAction(
			ui,
			"Arrange",
			"align",
			"Align UI selections or match their sizes to the first selected item",
			button =>
			{
				PopupMenu menu = new();
				button.AddChild(menu);
				string[] labels =
				[
					"Align Left",
					"Align Horizontal Centers",
					"Align Right",
					"Align Top",
					"Align Vertical Centers",
					"Align Bottom",
					"Match Width",
					"Match Height",
					"Match Size",
				];
				for (int i = 0; i < labels.Length; i++)
					menu.AddItem(labels[i], i);
				menu.IdPressed += id => ArrangeUI((UIArrange)id);
				button.Pressed += () =>
				{
					menu.Position = (Vector2I)(
						button.GlobalPosition + new Vector2(0, button.Size.Y)
					);
					menu.Popup();
				};
			}
		);
		AddModelAction(
			ui,
			"Constraints",
			"scale",
			"Set minimum and maximum responsive size constraints",
			button =>
			{
				PopupMenu menu = new();
				button.AddChild(menu);
				menu.AddItem("Use Current Size as Minimum", 0);
				menu.AddItem("Use Current Size as Maximum", 1);
				menu.AddItem("Clear Size Constraints", 2);
				menu.IdPressed += ApplyUIConstraints;
				button.Pressed += () =>
				{
					menu.Position = (Vector2I)(
						button.GlobalPosition + new Vector2(0, button.Size.Y)
					);
					menu.Popup();
				};
			}
		);
		AddModelAction(
			ui,
			"Preview",
			"insert",
			"Preview common phone, tablet, desktop, console, and safe-area sizes",
			button => button.Pressed += DeviceEmulatorPopup.Open
		);
	}

	private static void ArrangeUI(UIArrange operation)
	{
		World? world = World.EditTarget;
		if (world == null)
			return;
		UIField[] fields = world
			.CreatorContext.Selections.GetSelected()
			.OfType<UIField>()
			.ToArray();
		if (fields.Length < 2)
		{
			CreatorService.Interface.PopupAlert(
				"Select at least two UI instances. The first selected instance is the reference.",
				"Arrange UI"
			);
			return;
		}
		UILayoutState[] before = fields.Select(CaptureUILayout).ToArray();
		UIField reference = fields[0];
		Rect2 referenceRect = new(reference.AbsolutePosition, reference.AbsoluteSize);
		for (int i = 1; i < fields.Length; i++)
		{
			UIField field = fields[i];
			Rect2 rect = new(field.AbsolutePosition, field.AbsoluteSize);
			Vector2 positionDelta = operation switch
			{
				UIArrange.Left => new(referenceRect.Position.X - rect.Position.X, 0),
				UIArrange.CenterX => new(referenceRect.GetCenter().X - rect.GetCenter().X, 0),
				UIArrange.Right => new(referenceRect.End.X - rect.End.X, 0),
				UIArrange.Top => new(0, referenceRect.Position.Y - rect.Position.Y),
				UIArrange.CenterY => new(0, referenceRect.GetCenter().Y - rect.GetCenter().Y),
				UIArrange.Bottom => new(0, referenceRect.End.Y - rect.End.Y),
				_ => Vector2.Zero,
			};
			field.PositionOffset += positionDelta;
			Vector2 sizeDelta = operation switch
			{
				UIArrange.MatchWidth => new(referenceRect.Size.X - rect.Size.X, 0),
				UIArrange.MatchHeight => new(0, referenceRect.Size.Y - rect.Size.Y),
				UIArrange.MatchSize => referenceRect.Size - rect.Size,
				_ => Vector2.Zero,
			};
			field.SizeOffset += sizeDelta;
		}
		UILayoutState[] after = fields.Select(CaptureUILayout).ToArray();
		world.CreatorContext.History.RecordAppliedAction(
			"Arrange UI",
			new(
				(_) =>
				{
					for (int i = 0; i < fields.Length; i++)
						RestoreUILayout(fields[i], after[i]);
				}
			),
			new(
				(_) =>
				{
					for (int i = 0; i < fields.Length; i++)
						RestoreUILayout(fields[i], before[i]);
				}
			)
		);
	}

	private static UILayoutState CaptureUILayout(UIField field) =>
		new(
			field.PositionOffset,
			field.PositionRelative,
			field.SizeOffset,
			field.SizeRelative,
			field.PivotPoint,
			field.MinimumSize,
			field.MaximumSize
		);

	private static void RestoreUILayout(UIField field, UILayoutState state)
	{
		field.PositionOffset = state.PositionOffset;
		field.PositionRelative = state.PositionRelative;
		field.SizeOffset = state.SizeOffset;
		field.SizeRelative = state.SizeRelative;
		field.PivotPoint = state.PivotPoint;
		field.MinimumSize = state.MinimumSize;
		field.MaximumSize = state.MaximumSize;
	}

	private static void ApplyUIConstraints(long command)
	{
		World? world = World.EditTarget;
		if (world == null)
			return;
		UIField[] fields = world
			.CreatorContext.Selections.GetSelected()
			.OfType<UIField>()
			.ToArray();
		if (fields.Length == 0)
		{
			CreatorService.Interface.PopupAlert(
				"Select one or more UI instances first.",
				"UI Constraints"
			);
			return;
		}
		UILayoutState[] before = fields.Select(CaptureUILayout).ToArray();
		foreach (UIField field in fields)
		{
			if (command == 0)
				field.MinimumSize = field.AbsoluteSize;
			else if (command == 1)
				field.MaximumSize = field.AbsoluteSize;
			else
			{
				field.MinimumSize = Vector2.Zero;
				field.MaximumSize = Vector2.Zero;
			}
		}
		UILayoutState[] after = fields.Select(CaptureUILayout).ToArray();
		world.CreatorContext.History.RecordAppliedAction(
			"Set UI constraints",
			new(
				(_) =>
				{
					for (int i = 0; i < fields.Length; i++)
						RestoreUILayout(fields[i], after[i]);
				}
			),
			new(
				(_) =>
				{
					for (int i = 0; i < fields.Length; i++)
						RestoreUILayout(fields[i], before[i]);
				}
			)
		);
	}

	private static void ApplyUILayout(UILayoutPreset preset)
	{
		World? world = World.EditTarget;
		if (world == null)
			return;
		UIField[] fields = world
			.CreatorContext.Selections.GetSelected()
			.OfType<UIField>()
			.ToArray();
		if (fields.Length == 0)
		{
			CreatorService.Interface.PopupAlert(
				"Select one or more UI instances first.",
				"UI Layout"
			);
			return;
		}
		UILayoutState[] before = fields.Select(CaptureUILayout).ToArray();
		void Apply()
		{
			foreach (UIField field in fields)
				ApplyUILayoutPreset(field, preset);
		}
		Apply();
		UILayoutState[] after = fields.Select(CaptureUILayout).ToArray();
		world.CreatorContext.History.RecordAppliedAction(
			"Apply UI layout",
			new(
				(_) =>
				{
					for (int i = 0; i < fields.Length; i++)
						RestoreUILayout(fields[i], after[i]);
				}
			),
			new(
				(_) =>
				{
					for (int i = 0; i < fields.Length; i++)
						RestoreUILayout(fields[i], before[i]);
				}
			)
		);
		CreatorService.Interface.StatusBar?.SetStatus(
			$"Applied {preset} layout to {fields.Length} UI instance{(fields.Length == 1 ? "" : "s")}"
		);
	}

	private static void ApplyUILayoutPreset(UIField field, UILayoutPreset preset)
	{
		if (preset is UILayoutPreset.Responsive or UILayoutPreset.Fixed)
		{
			Vector2 parentSize = field.NodeControl.GetParentOrNull<Control>()?.Size ?? Vector2.Zero;
			if (parentSize.X <= 0 || parentSize.Y <= 0)
				return;
			Vector2 size = field.AbsoluteSize;
			Vector2 anchorPoint = field.NodeControl.Position + field.PivotPoint * size;
			if (preset == UILayoutPreset.Responsive)
			{
				field.PositionRelative = new(
					anchorPoint.X / parentSize.X,
					anchorPoint.Y / parentSize.Y
				);
				field.PositionOffset = Vector2.Zero;
				field.SizeRelative = new(size.X / parentSize.X, size.Y / parentSize.Y);
				field.SizeOffset = Vector2.Zero;
			}
			else
			{
				field.PositionRelative = Vector2.Zero;
				field.PositionOffset = anchorPoint;
				field.SizeRelative = Vector2.Zero;
				field.SizeOffset = size;
			}
			return;
		}

		(Vector2 anchor, Vector2 pivot) = preset switch
		{
			UILayoutPreset.TopCenter => (new(.5f, 0), new(.5f, 0)),
			UILayoutPreset.TopRight => (new(1, 0), new(1, 0)),
			UILayoutPreset.Center => (new(.5f, .5f), new(.5f, .5f)),
			UILayoutPreset.BottomLeft => (new(0, 1), new(0, 1)),
			UILayoutPreset.BottomCenter => (new(.5f, 1), new(.5f, 1)),
			UILayoutPreset.BottomRight => (Vector2.One, Vector2.One),
			_ => (Vector2.Zero, Vector2.Zero),
		};
		field.PositionRelative = anchor;
		field.PositionOffset = Vector2.Zero;
		field.PivotPoint = pivot;
		switch (preset)
		{
			case UILayoutPreset.FullScreen:
				field.SizeRelative = Vector2.One;
				field.SizeOffset = Vector2.Zero;
				break;
			case UILayoutPreset.Header:
				field.SizeRelative = new(1, 0);
				field.SizeOffset = new(0, 64);
				break;
			case UILayoutPreset.Footer:
				field.PositionRelative = new(0, 1);
				field.PivotPoint = new(0, 1);
				field.SizeRelative = new(1, 0);
				field.SizeOffset = new(0, 64);
				break;
			case UILayoutPreset.ResponsiveCard:
				field.PositionRelative = new(.5f, .5f);
				field.PivotPoint = new(.5f, .5f);
				field.SizeRelative = new(.8f, .7f);
				field.SizeOffset = Vector2.Zero;
				break;
		}
	}

	private static void AddModelAction(
		Container parent,
		string text,
		string icon,
		string tooltip,
		Action<Button> configure
	)
	{
		string iconPath = $"res://assets/textures/creator/ribbon/{icon}.svg";
		if (!ResourceLoader.Exists(iconPath))
			iconPath = "res://assets/textures/creator/ribbon/effects.svg";
		Button button = CreateAction(text, GD.Load<Texture2D>(iconPath));
		button.TooltipText = tooltip;
		parent.AddChild(button);
		configure(button);
	}

	private static void ResetPivots()
	{
		World? world = World.EditTarget;
		if (world == null)
			return;
		Dynamic[] targets = world
			.CreatorContext.Selections.GetSelected()
			.OfType<Dynamic>()
			.ToArray();
		if (targets.Length == 0)
			return;
		Vector3[] beforeOffsets = targets.Select(target => target.PivotOffset).ToArray();
		Vector3[] beforeRotations = targets.Select(target => target.PivotRotation).ToArray();
		world.CreatorContext.History.RecordAppliedAction(
			"Reset pivots",
			new(
				(_) =>
				{
					foreach (Dynamic target in targets)
					{
						target.PivotOffset = Vector3.Zero;
						target.PivotRotation = Vector3.Zero;
					}
				}
			),
			new(
				(_) =>
				{
					for (int i = 0; i < targets.Length; i++)
					{
						targets[i].PivotOffset = beforeOffsets[i];
						targets[i].PivotRotation = beforeRotations[i];
					}
				}
			)
		);
		foreach (Dynamic target in targets)
		{
			target.PivotOffset = Vector3.Zero;
			target.PivotRotation = Vector3.Zero;
		}
		world.CreatorContext.Gizmos.RefreshVisuals();
	}

	private static void SetAnchored(int command)
	{
		World? world = World.EditTarget;
		if (world == null)
			return;
		IEnumerable<Physical> source = world
			.CreatorContext.Selections.GetSelected()
			.OfType<Physical>();
		if (command > 0)
			source = world
				.CreatorContext.Selections.GetSelected()
				.SelectMany(item => item.GetDescendants().Prepend(item))
				.OfType<Physical>();
		Physical[] items = source.Distinct().ToArray();
		if (items.Length == 0)
			return;
		bool[] before = items.Select(item => item.Anchored).ToArray();
		bool value = command == 0 ? !items.All(item => item.Anchored) : command == 1;
		world.CreatorContext.History.RecordAppliedAction(
			value ? "Anchor instances" : "Unanchor instances",
			new(
				(_) =>
				{
					foreach (Physical item in items)
						item.Anchored = value;
				}
			),
			new(
				(_) =>
				{
					for (int i = 0; i < items.Length; i++)
						items[i].Anchored = before[i];
				}
			)
		);
		foreach (Physical item in items)
			item.Anchored = value;
	}

	private static void CreateWeld()
	{
		World? world = World.EditTarget;
		if (world == null)
			return;
		Physical[] parts = world
			.CreatorContext.Selections.GetSelected()
			.OfType<Physical>()
			.Take(2)
			.ToArray();
		if (parts.Length != 2)
		{
			CreatorService.Interface.PopupAlert(
				"Select exactly two physical instances to create a Weld.",
				"Weld"
			);
			return;
		}
		Weld weld = Globals.LoadInstance<Weld>(world);
		weld.Part0 = parts[0];
		weld.Part1 = parts[1];
		world.CreatorContext.History.CreateInstances([weld], parts[0]);
		world.CreatorContext.Selections.SelectOnly(weld);
	}

	private static void SetAlignment(int command)
	{
		if (command < 2)
		{
			CreatorSettingsService.Instance.Set(
				CreatorSettingKeys.Interface.TransformOrientation,
				command == 0 ? TransformOrientationEnum.Global : TransformOrientationEnum.Local
			);
			CreatorService.Interface.StatusBar?.SetStatus(
				command == 0 ? "Gizmos aligned to World" : "Gizmos aligned to Local"
			);
			return;
		}
		World? world = World.EditTarget;
		if (world == null)
			return;
		Dynamic[] items = world.CreatorContext.Selections.GetSelected().OfType<Dynamic>().ToArray();
		if (items.Length == 0)
			return;
		Transform3D[] before = items.Select(item => item.GetGlobalTransform()).ToArray();
		Action apply = () =>
		{
			foreach (Dynamic item in items)
				item.Rotation = Vector3.Zero;
		};
		apply();
		world.CreatorContext.History.RecordAppliedAction(
			"Align rotation to world",
			new((_) => apply()),
			new(
				(_) =>
				{
					for (int i = 0; i < items.Length; i++)
						items[i].SetGlobalTransform(before[i]);
				}
			)
		);
	}

	private static void AddEffectsMenu(Button button)
	{
		(string Label, string ClassName)[] effects =
		[
			("Beam", "Beam"),
			("Explosion", "Explosion"),
			("Fire", "Particles"),
			("Particle Emitter", "Particles"),
			("Smoke", "Particles"),
			("Sparkles", "Particles"),
			("Trail", "Trail"),
			("Attachment", "Attachment"),
			("Point Light", "PointLight"),
			("Spot Light", "SpotLight"),
			("Surface Light", "SurfaceLight"),
		];
		PopupMenu menu = new();
		button.AddChild(menu);
		for (int i = 0; i < effects.Length; i++)
			menu.AddItem(effects[i].Label, i);
		menu.IdPressed += id =>
		{
			World? world = World.EditTarget;
			if (world == null)
				return;
			Instance parent =
				world.CreatorContext.Selections.GetSelected().FirstOrDefault() ?? world.Environment;
			Instance? effect = Globals.LoadInstance<Instance>(effects[(int)id].ClassName, world);
			if (effect == null)
			{
				CreatorService.Interface.StatusBar?.SetStatus(
					$"{effects[(int)id].Label} is not available in this build."
				);
				return;
			}
			if (effects[(int)id].ClassName == "Particles")
				effect.Name = effects[(int)id].Label;
			world.CreatorContext.History.CreateInstances([effect], parent);
			world.CreatorContext.Selections.SelectOnly(effect);
		};
		button.Pressed += () =>
		{
			menu.Position = (Vector2I)(button.GlobalPosition + new Vector2(0, button.Size.Y));
			menu.Popup();
		};
	}

	private void AddTaskMenu(string label, string icon, string[] items, Action<long> selected)
	{
		Button button = AddTaskAction(label, icon, () => { });
		PopupMenu menu = new();
		button.AddChild(menu);
		for (int index = 0; index < items.Length; index++)
			menu.AddItem(items[index], index);
		menu.IdPressed += id => selected(id);
		button.Pressed += () =>
		{
			menu.Position = (Vector2I)(button.GlobalPosition + new Vector2(0, button.Size.Y));
			menu.Popup();
		};
	}

	private Button AddTaskAction(string label, string icon, Action action)
	{
		string iconPath = $"res://assets/textures/ui-icons/{icon}.svg";
		if (!ResourceLoader.Exists(iconPath))
			iconPath = "res://assets/textures/ui-icons/tools.svg";
		Button button = CreateAction(label, GD.Load<Texture2D>(iconPath));
		button.Name = label.Replace(" ", "");
		button.Pressed += action;
		_quickActions.AddChild(button);
		return button;
	}

	private static Button CreateAction(string text, Texture2D icon) => new()
	{
		Text = text,
		Icon = icon,
		TooltipText = text,
		CustomMinimumSize = new Vector2(0, 34),
		SizeFlagsVertical = SizeFlags.ShrinkCenter,
	};

	private void ConfigureToolbar(
		HBoxContainer home, HBoxContainer model, Button shapes, Button terrain, Button forge, Button toolbox
	)
	{
		// Keep the original buttons, including their groups, popup anchors and signal handlers.
		var paint = model.GetNode<Button>("Paint");
		var script = home.GetNode<Button>("Script");
		foreach (Button button in new[] { shapes, paint, terrain, forge, toolbox })
			button.Reparent(home, false);
		foreach (string name in new[] { "Part", "GUI", "Import" })
			home.GetNode<Button>(name).Reparent(_quickActions, false);
		toolbox.Reparent(_quickActions, false);
		home.MoveChild(script, forge.GetIndex() - 1);

		_taskTabs.TabsVisible = false;
		_taskTabs.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		var actions = new HBoxContainer { Name = "WorkspaceActions" };
		actions.AddThemeConstantOverride("separation", 6);
		GetNode<BoxContainer>("Layout").AddChild(actions);
		void ActionButton(string icon, string hint, Action pressed)
		{
			var button = new Button
			{
				TooltipText = hint, ThemeTypeVariation = "CreatorIconButton",
				Icon = GD.Load<Texture2D>($"res://assets/textures/creator/lucide/{icon}.svg"),
				IconAlignment = HorizontalAlignment.Center, CustomMinimumSize = new(30, 30),
				SizeFlagsVertical = SizeFlags.ShrinkCenter,
			};
			button.Pressed += pressed;
			actions.AddChild(button);
		}
		ActionButton("undo-2", "Undo", CreatorService.Undo);
		ActionButton("redo-2", "Redo", CreatorService.Redo);
		actions.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
		foreach (var side in new[] { "left", "bottom", "right" })
			ActionButton("panel-" + side, $"Toggle {side} dock", () =>
			{
				if (BrickVerse.Creator.UI.Layout.CollapsiblePanel.Registry.TryGetValue(side + "_dock", out var panel))
					panel.Toggle();
			});
		ActionButton("settings", "Editor settings", () => CreatorService.Interface.OpenSettings());
		home.AddThemeConstantOverride("separation", 5);
		foreach (var divider in new[] { home.GetNode<VSeparator>("Separator"), home.GetNode<VSeparator>("Separator3") })
		{
			divider.Show();
			divider.CustomMinimumSize = new(8, 30);
			divider.SizeFlagsVertical = SizeFlags.ShrinkCenter;
			divider.AddThemeStyleboxOverride("separator", new StyleBoxLine { Vertical = true, Color = new Color("303136"), Thickness = 1 });
		}

		home.GetNode<Control>("Snapping").SizeFlagsVertical = SizeFlags.ShrinkCenter;

		foreach (Button button in _taskTabs.FindChildren("*", nameof(Button), true, false).OfType<Button>())
		{
			if (button.GetNodeOrNull<Label>("Label") is not Label label)
				continue;
			button.Text = label.Text;
			label.Hide();
			if (button.GetNodeOrNull<TextureRect>("Icon") is TextureRect icon)
			{
				button.Icon = icon.Texture;
				icon.Hide();
			}
			button.CustomMinimumSize = new Vector2(0, 34);
			if (button.GetParent() == home)
			{
				button.AddThemeConstantOverride("icon_max_width", 16);
				button.AddThemeConstantOverride("h_separation", 5);
				button.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
				button.AddThemeStyleboxOverride("pressed", GetThemeStylebox("pressed", "Button"));
				button.Flat = false;
				button.AddThemeColorOverride("font_color", new Color("A3A5AB"));
				button.CustomMinimumSize = new Vector2(
					button is RibbonToolButton && button != paint ? 68 : 79, 34
				);
				button.AddThemeFontSizeOverride("font_size", button is RibbonToolButton ? 11 : 12);
			}
			button.SizeFlagsVertical = SizeFlags.ShrinkCenter;
		}
	}

	private static void WireHomeInsertShortcuts(HBoxContainer home)
	{
		Button part = home.GetNode<Button>("Part");
		Button gui = home.GetNode<Button>("GUI");
		Button script = home.GetNode<Button>("Script");
		Button import = home.GetNode<Button>("Import");

		part.Pressed += () =>
			CreatorService.Interface.OpenInsertMenu(allowedClasses: PartInsertClasses);
		gui.Pressed += () =>
			CreatorService.Interface.OpenInsertMenu(allowedClasses: GuiInsertClasses);
		script.Pressed += () =>
			CreatorService.Interface.OpenInsertMenu(allowedClasses: ScriptInsertClasses);
		PopulateImportMenu(import);
	}

	private static void PopulateImportMenu(Button button)
	{
		PopupMenu popup = new() { Name = "ImportPopup" };
		button.AddChild(popup);
		popup.AddIconItem(
			GD.Load<Texture2D>("res://assets/textures/datamodel/Mesh.svg"),
			"Mesh",
			0
		);
		popup.AddIconItem(
			GD.Load<Texture2D>("res://assets/textures/ui-icons/image-square.svg"),
			"Texture",
			1
		);
		popup.AddIconItem(
			GD.Load<Texture2D>("res://assets/textures/datamodel/Sound.svg"),
			"Sound",
			2
		);
		popup.AddIconItem(
			GD.Load<Texture2D>("res://assets/textures/ui-icons/video.svg"),
			"Video",
			3
		);
		popup.IdPressed += id =>
		{
			switch (id)
			{
				case 0:
					CreatorService.Interface.OpenUploadMeshMenu();
					break;
				case 1:
					CreatorService.Interface.OpenUploadTextureMenu();
					break;
				case 2:
					CreatorService.Interface.OpenUploadSoundMenu();
					break;
				case 3:
					CreatorService.Interface.OpenUploadVideoMenu();
					break;
			}
		};
		button.Pressed += () =>
		{
			popup.Position = (Vector2I)(button.GlobalPosition + new Vector2(0, button.Size.Y));
			popup.Popup();
		};
	}

	private void OnCurrentControlChanged(Control? control)
	{
		_showingCodeActions = control is TextEditor.TextEditorContainer;
		if (_showingCodeActions)
			_taskTabs.CurrentTab = 3;
		else if (_taskTabs.CurrentTab == 3)
			_taskTabs.CurrentTab = 0;
	}

	private void PopulateShapesMenu(Button button)
	{
		PopupMenu popup = new() { Name = "ShapesPopup" };
		button.AddChild(popup);
		(string Label, string Icon, Part.ShapeEnum? Shape, bool Icosphere)[] shapes =
		[
			("Block", "block", Part.ShapeEnum.Brick, false),
			("Sphere", "sphere", Part.ShapeEnum.Sphere, false),
			("Cylinder", "cylinder", Part.ShapeEnum.Cylinder, false),
			("Cone", "cone", Part.ShapeEnum.Cone, false),
			("Wedge", "wedge", Part.ShapeEnum.Wedge, false),
			("Corner Wedge", "corner-wedge", Part.ShapeEnum.Corner, false),
			("Torus", "torus", Part.ShapeEnum.Torus, false),
			("Truss", "truss", Part.ShapeEnum.Truss, false),
			("Frame", "frame", Part.ShapeEnum.Frame, false),
			("Icosphere", "icosphere", null, true),
		];
		Dictionary<int, (Part.ShapeEnum? Shape, bool Icosphere, string Name)> entries = [];
		for (int i = 0; i < shapes.Length; i++)
		{
			var item = shapes[i];
			popup.AddIconItem(
				GD.Load<Texture2D>($"res://assets/textures/creator/ribbon/shapes/{item.Icon}.svg"),
				item.Label,
				i
			);
			entries[i] = (item.Shape, item.Icosphere, item.Label);
		}
		popup.IdPressed += id =>
		{
			if (entries.TryGetValue((int)id, out var entry))
				InsertShape(entry.Shape, entry.Icosphere, entry.Name);
		};
		button.Pressed += () =>
		{
			Control anchor = button;
			popup.Position = (Vector2I)(anchor.GlobalPosition + new Vector2(0, anchor.Size.Y));
			popup.Popup();
		};
	}

	private static void InsertShape(Part.ShapeEnum? shape, bool isIcosphere, string displayName)
	{
		World? world = World.EditTarget;
		if (world == null)
			return;
		Entity entity;
		Part? insertedPart = null;
		if (isIcosphere)
			entity = Globals.LoadInstance<Icosphere>(world);
		else
		{
			insertedPart = Globals.LoadInstance<Part>(world);
			entity = insertedPart;
		}
		entity.Name = displayName;
		entity.CreatorInserted();
		world.CreatorContext.History.CreateInstances([entity], world.Environment);
		// Part.Ready() applies its default shape when the instance enters the tree,
		// so apply the requested primitive after parenting has completed.
		if (insertedPart != null)
			insertedPart.Shape = shape ?? Part.ShapeEnum.Brick;
		Datamodel.Environment.RayResult? hit = world.CreatorContext.Freelook.GetPlacementRay();
		entity.Position =
			hit != null
				? hit.Value.Position + hit.Value.Normal * (entity.CalculateBounds().Size.Y / 2f)
				: world.CreatorContext.Freelook.GetPlacementPosition();
		if (CreatorService.Interface.MoveSnapEnabled)
			entity.Position = entity.Position.Snap(CreatorService.Interface.MoveSnapping);
		CreatorBuildEffects.Emit(entity as Dynamic);
		world.CreatorContext.Selections.SelectOnly(entity);
		CreatorSoundEffects.PlayPlace();
		world.Container?.GrabFocus();
	}

	public override void _ExitTree()
	{
		if (IsInstanceValid(_brushButton))
			_brushButton.GuiInput -= OnBrushGuiInput;

		if (Tabs.Singleton != null)
			Tabs.Singleton.CurrentControlChanged -= OnCurrentControlChanged;
		if (TeamCreateService.Instance != null)
			TeamCreateService.Instance.StateChanged -= RefreshTeamChatTab;
		base._ExitTree();
	}

	private void AddTeamChatPanel()
	{
		DockHost rightDock = GetNode<DockHost>("../Splitter/Right/Region/Split/Primary");
		if (rightDock.ContainsPanelId("Team Chat"))
			return;

		Control teamChat = GD.Load<PackedScene>("res://scenes/creator/docks/team_chat_dock.tscn")
			.Instantiate<Control>();
		rightDock.AddPanel(
			new DockPanel(
				"Team Chat",
				"Team Chat",
				teamChat,
				GD.Load<Texture2D>("res://assets/textures/ui-icons/team-create.svg")
			),
			suppressSave: true
		);
		RefreshTeamChatTab();
	}

	private void RefreshTeamChatTab()
	{
		bool visible = TeamCreateService.Instance?.TeamCreateEnabled == true;
		DockManager.SetPanelVisible("Team Chat", visible);
	}

	private void OnBrushGuiInput(InputEvent inputEvent)
	{
		if (
			inputEvent is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }
		)
			return;
		if (!_brushButton.ButtonPressed || CreatorService.Interface.ToolMode != ToolModeEnum.Brush)
			return;

		_selectButton.ButtonPressed = true;
		CreatorService.Interface.ToolMode = ToolModeEnum.Select;
		_brushButton.AcceptEvent();
	}

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		// Input can arrive while the node is entering or leaving the tree. The
		// cached controls are initialized in _Ready(), so ignore input until then.
		if (!IsNodeReady())
		{
			base._UnhandledKeyInput(@event);
			return;
		}

		if (
			CreatorKeybindResolver.IsPressed(
				@event,
				CreatorSettingKeys.Keybinds.ToolSelect,
				Key.Key1
			)
		)
		{
			_selectButton.ButtonPressed = true;
			ActivateTool(ToolModeEnum.Select);
		}
		else if (
			CreatorKeybindResolver.IsPressed(@event, CreatorSettingKeys.Keybinds.ToolMove, Key.Key2)
		)
		{
			_moveButton.ButtonPressed = true;
			ActivateTool(ToolModeEnum.Move);
		}
		else if (
			CreatorKeybindResolver.IsPressed(
				@event,
				CreatorSettingKeys.Keybinds.ToolRotate,
				Key.Key3
			)
		)
		{
			_rotateButton.ButtonPressed = true;
			ActivateTool(ToolModeEnum.Rotate);
		}
		else if (
			CreatorKeybindResolver.IsPressed(
				@event,
				CreatorSettingKeys.Keybinds.ToolScale,
				Key.Key4
			)
		)
		{
			_scaleButton.ButtonPressed = true;
			ActivateTool(ToolModeEnum.Scale);
		}

		base._UnhandledKeyInput(@event);
	}

	private void OnRibbonChanged(BaseButton rawBtn)
	{
		RibbonToolButton btn = (RibbonToolButton)rawBtn;
		ActivateTool(btn.ToolMode);
	}

	private static void ActivateTool(ToolModeEnum toolMode)
	{
		CreatorService.Interface.ToolMode = toolMode;
		World.EditTarget?.CreatorContext?.Gizmos?.RefreshVisuals();
		switch (toolMode)
		{
			case ToolModeEnum.Paint:
			case ToolModeEnum.Brush:
				World.Current?.Container?.GrabFocus();
				break;
		}
	}
}
