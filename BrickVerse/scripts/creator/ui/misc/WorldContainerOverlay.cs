// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Linq;
using BrickVerse.Creator.Managers;
using BrickVerse.Creator.UI.Popups;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using Godot;

namespace BrickVerse.Creator.UI;

public partial class WorldContainerOverlay : Control
{
	private const string SettingsPath = "user://creator/viewport_ui.cfg";
	private const int MenuToolbar = 10,
		MenuAxis = 11,
		MenuStats = 12,
		MenuFrame = 20,
		MenuProjection = 21,
		MenuHideSelection = 22,
		MenuIsolateSelection = 23,
		MenuShowAll = 24,
		MenuDropToSurface = 25,
		MenuSceneStatistics = 30;
	public World World = null!;
	public WorldContainer Container = null!;
	private Label _viewportStatus = null!;
	private Button _projectionButton = null!;
	private MenuButton _viewModeButton = null!;
	private SpinBox _cameraSpeed = null!;
	private Label _statsLabel = null!;
	private PanelContainer _toolbarPanel = null!;
	private PanelContainer _transformTipsPanel = null!;
	private Label _transformTips = null!;
	private Control _viewportAxis = null!;
	private MenuButton _optionsButton = null!;
	private bool _showToolbar;
	private bool _showAxis = true;
	private bool _showStats;
	private double _statusRefresh;
	private BrickVerse.Datamodel.Camera? _boundCamera;

	public override void _Ready()
	{
		Theme = CreatorService.Interface.Theme;
		LoadSettings();
		_viewportAxis = GetNode<Control>("ViewportAxis");
		_viewportAxis.OffsetLeft = -78;
		_viewportAxis.OffsetRight = -13;
		_viewportAxis.OffsetTop = 12;
		_viewportAxis.OffsetBottom = 77;
		CreateViewportToolbar();
		CreateTransformTips();
		ApplyVisibility();
		base._Ready();
	}

	private void CreateTransformTips()
	{
		_transformTips = new Label
		{
			MouseFilter = MouseFilterEnum.Ignore,
			HorizontalAlignment = HorizontalAlignment.Left,
			Modulate = new Color(0.86f, 0.89f, 0.94f),
		};
		_transformTips.AddThemeFontSizeOverride("font_size", 12);
		_transformTipsPanel = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
		_transformTipsPanel.SetAnchorsPreset(LayoutPreset.BottomRight);
		_transformTipsPanel.GrowHorizontal = GrowDirection.Begin;
		_transformTipsPanel.GrowVertical = GrowDirection.Begin;
		_transformTipsPanel.OffsetLeft = -310;
		_transformTipsPanel.OffsetTop = -96;
		_transformTipsPanel.OffsetRight = -14;
		_transformTipsPanel.OffsetBottom = -14;
		_transformTipsPanel.ThemeTypeVariation = "CreatorViewportOverlay";
		_transformTipsPanel.AddChild(_transformTips);
		AddChild(_transformTipsPanel);
	}

	public override void _Process(double delta)
	{
		if (World?.CreatorContext?.Freelook is { } camera && camera != _boundCamera)
		{
			if (_boundCamera != null)
				_boundCamera.MoveSpeedChanged -= OnCameraSpeedChanged;
			_boundCamera = camera;
			_frontView = false;
			_sceneButton.Text = "Scene  •  3D";
			_projectionButton.Text = camera.Orthographic ? "Orthographic" : "Perspective";
			_cameraSpeed.SetValueNoSignal(camera.MoveSpeed);
			camera.MoveSpeedChanged += OnCameraSpeedChanged;
		}
		_statusRefresh -= delta;
		if (_statusRefresh <= 0)
		{
			_statusRefresh = 0.2;
			RefreshStatus();
		}
		base._Process(delta);
	}

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		if (
			World?.CreatorContext?.IsViewportFocused == true
			&& @event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.End }
		)
		{
			SelectionTransformTools.DropSelectionToSurface();
			GetViewport().SetInputAsHandled();
			return;
		}
		if (
			World?.CreatorContext?.IsViewportFocused == true
			&& @event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.H } key
		)
		{
			if (key.ShiftPressed)
				SceneVisibilityManager.ShowAll();
			else if (key.CtrlPressed || key.MetaPressed)
				SceneVisibilityManager.IsolateSelection();
			else
				SceneVisibilityManager.HideSelection();
			GetViewport().SetInputAsHandled();
			return;
		}
		base._UnhandledKeyInput(@event);
	}

	private void CreateViewportToolbar()
	{
		var view = new PanelContainer
		{
			Position = new Vector2(12, 11),
			CustomMinimumSize = new Vector2(224, 32),
			ThemeTypeVariation = "CreatorViewportOverlay",
		};
		Container.Chrome.AddChild(view);
		var actions = new HBoxContainer();
		actions.AddThemeConstantOverride("separation", 1);
		view.AddChild(actions);
		_projectionButton = ToolButton("Perspective", "Toggle perspective/orthographic projection");
		_projectionButton.Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/camera.svg");
		_projectionButton.AddThemeConstantOverride("icon_max_width", 15);
		_projectionButton.AddThemeFontSizeOverride("font_size", 12);
		_projectionButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		_projectionButton.Pressed += ToggleProjection;
		actions.AddChild(_projectionButton);
		_optionsButton = new MenuButton
		{
			Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/chevron-down.svg"),
			ThemeTypeVariation = "CreatorIconButton",
			CustomMinimumSize = new(18, 26),
			TooltipText = "Viewport display, camera, and scene statistics",
			Flat = true,
		};
		actions.AddChild(_optionsButton);
		void AddAction(string icon, string hint, System.Action action)
		{
			var button = new Button
			{
				ThemeTypeVariation = "CreatorIconButton", TooltipText = hint,
				IconAlignment = HorizontalAlignment.Center, CustomMinimumSize = new(25, 26),
				Icon = GD.Load<Texture2D>($"res://assets/textures/creator/lucide/{icon}.svg"),
			};
			button.Pressed += action;
			actions.AddChild(button);
		}
		AddAction("grid-2x2", "Snap selection to grid", () => SelectionTransformTools.SnapSelectionToGrid());
		AddAction("eye", "Viewport display options", () => _optionsButton.ShowPopup());
		AddAction("maximize-2", "Frame selection", () => World.CreatorContext.Freelook.MoveToSelected());
		var scene = new Button
		{
			Text = "Scene  •  3D",
			TooltipText = "Switch between front orthographic and 3D scene views",
		};
		scene.AddThemeStyleboxOverride("normal", view.GetThemeStylebox("panel"));
		scene.AddThemeFontSizeOverride("font_size", 11);
		Vector3 rotation = default;
		bool orthographic = false;
		float span = 1;
		scene.Pressed += () =>
		{
			if (_boundCamera is not { } camera)
				return;
			if (!_frontView)
			{
				rotation = camera.Rotation;
				orthographic = camera.Orthographic;
				span = camera.OrthographicSize;
				camera.Rotation = Vector3.Zero;
				camera.OrthographicSize = Mathf.Max(32, span);
				camera.Orthographic = true;
			}
			else
			{
				camera.Rotation = rotation;
				camera.OrthographicSize = span;
				camera.Orthographic = orthographic;
			}
			_frontView = !_frontView;
			scene.Text = _frontView ? "Scene  •  2D" : "Scene  •  3D";
			_projectionButton.Text = camera.Orthographic ? "Orthographic" : "Perspective";
		};
		_sceneButton = scene;
		Container.Chrome.AddChild(scene);
		scene.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft);
		scene.OffsetLeft = 12;
		scene.OffsetTop = -36;
		scene.OffsetRight = 120;
		scene.OffsetBottom = -12;
		PopupMenu options = _optionsButton.GetPopup();
		options.AddCheckItem("Show viewport toolbar", MenuToolbar);
		options.AddCheckItem("Show orientation cube", MenuAxis);
		options.AddCheckItem("Show diagnostics", MenuStats);
		options.AddSeparator();
		options.AddItem("Frame selection", MenuFrame);
		options.AddItem("Toggle perspective / orthographic", MenuProjection);
		options.AddSeparator();
		options.AddItem("Hide selection", MenuHideSelection);
		options.AddItem("Isolate selection", MenuIsolateSelection);
		options.AddItem("Show all editor-hidden objects", MenuShowAll);
		options.AddSeparator();
		options.AddItem("Drop selection to surface", MenuDropToSurface);
		options.AddSeparator();
		options.AddItem("Scene statistics…", MenuSceneStatistics);
		options.IdPressed += OnOptionsPressed;

		HBoxContainer toolbar = new()
		{
			Name = "ViewportToolbar",
			CustomMinimumSize = new Vector2(0, 36),
			MouseFilter = MouseFilterEnum.Stop,
		};
		toolbar.AddThemeConstantOverride("separation", 4);

		_toolbarPanel = new PanelContainer { MouseFilter = MouseFilterEnum.Stop, Visible = _showToolbar };
		_toolbarPanel.ThemeTypeVariation = "CreatorViewportOverlay";
		_toolbarPanel.AddChild(toolbar);
		AddChild(_toolbarPanel);
		_toolbarPanel.Position = new Vector2(12, 50);

		Button frame = ToolButton("Frame", "Frame selected objects (F)");
		frame.Pressed += () => World.CreatorContext.Freelook.MoveToSelected();
		toolbar.AddChild(frame);
		Button drop = ToolButton("Drop", "Drop selection to the surface below (End)");
		drop.Pressed += () => SelectionTransformTools.DropSelectionToSurface();
		toolbar.AddChild(drop);
		Button isolate = ToolButton("Isolate", "Show only the selected objects (Ctrl+H)");
		isolate.Pressed += SceneVisibilityManager.IsolateSelection;
		toolbar.AddChild(isolate);
		Button showAll = ToolButton("Show All", "Restore editor-hidden objects (Shift+H)");
		showAll.Pressed += SceneVisibilityManager.ShowAll;
		toolbar.AddChild(showAll);



		_viewModeButton = new MenuButton
		{
			Text = "Lit",
			TooltipText = "Viewport shading mode",
			Flat = true,
		};
		_viewModeButton.GetPopup().AddItem("Lit", 0);
		_viewModeButton.GetPopup().AddItem("Unlit", 1);
		_viewModeButton.GetPopup().AddItem("Wireframe", 2);
		_viewModeButton.GetPopup().AddItem("Overdraw", 3);
		_viewModeButton.GetPopup().IdPressed += SetViewMode;
		toolbar.AddChild(_viewModeButton);
		var shading = new PopupMenu { Name = "Shading" };
		options.AddChild(shading);
		foreach (string mode in new[] { "Lit", "Unlit", "Wireframe", "Overdraw" })
			shading.AddItem(mode);
		shading.IdPressed += SetViewMode;
		options.AddSubmenuNodeItem("Shading", shading);
		Button stats = ToolButton("Stats", "Toggle viewport diagnostics");
		stats.ToggleMode = true;
		stats.Toggled += enabled =>
		{
			_showStats = enabled;
			ApplyVisibility();
			SaveSettings();
		};
		toolbar.AddChild(stats);

		toolbar.AddChild(new VSeparator());
		Label speedLabel = new()
		{
			Text = "Camera",
			VerticalAlignment = VerticalAlignment.Center,
			Modulate = new Color(0.75f, 0.78f, 0.82f),
		};
		toolbar.AddChild(speedLabel);
		_cameraSpeed = new SpinBox
		{
			MinValue = 2,
			MaxValue = 1024,
			Value = 2,
			Step = 2,
			CustomMinimumSize = new Vector2(76, 0),
			TooltipText = "Viewport camera movement speed",
		};
		_cameraSpeed.ValueChanged += value =>
			World.CreatorContext.Freelook.SetCreatorMoveSpeed((float)value);

		toolbar.AddChild(_cameraSpeed);

		toolbar.AddChild(new VSeparator());
		_viewportStatus = new Label
		{
			VerticalAlignment = VerticalAlignment.Center,
			Modulate = new Color(0.68f, 0.72f, 0.77f),
			TooltipText = "Selection and snapping status",
		};
		toolbar.AddChild(_viewportStatus);

		_statsLabel = new Label
		{
			Visible = false,
			Position = new Vector2(16, 60),
			MouseFilter = MouseFilterEnum.Ignore,
			Modulate = new Color(0.88f, 0.9f, 0.94f),
		};
		_statsLabel.AddThemeFontSizeOverride("font_size", 12);
		_statsLabel.AddThemeColorOverride("font_shadow_color", Colors.Black);
		_statsLabel.AddThemeConstantOverride("shadow_offset_x", 1);
		_statsLabel.AddThemeConstantOverride("shadow_offset_y", 1);
		AddChild(_statsLabel);
		RefreshStatus();
	}

	private void OnOptionsPressed(long id)
	{
		switch (id)
		{
			case MenuToolbar:
				_showToolbar = !_showToolbar;
				break;
			case MenuAxis:
				_showAxis = !_showAxis;
				break;
			case MenuStats:
				_showStats = !_showStats;
				break;
			case MenuFrame:
				World.CreatorContext.Freelook.MoveToSelected();
				return;
			case MenuProjection:
				ToggleProjection();
				return;
			case MenuHideSelection:
				SceneVisibilityManager.HideSelection();
				return;
			case MenuIsolateSelection:
				SceneVisibilityManager.IsolateSelection();
				return;
			case MenuShowAll:
				SceneVisibilityManager.ShowAll();
				return;
			case MenuDropToSurface:
				SelectionTransformTools.DropSelectionToSurface();
				return;
			case MenuSceneStatistics:
				SceneStatisticsPopup.Open();
				return;
			default:
				return;
		}
		ApplyVisibility();
		SaveSettings();
	}

	private void ApplyVisibility()
	{
		if (_toolbarPanel != null)
			_toolbarPanel.Visible = _showToolbar;
		if (_viewportAxis != null)
			_viewportAxis.Visible = _showAxis;
		if (_statsLabel != null)
			_statsLabel.Visible = _showStats;
		if (_optionsButton == null)
			return;
		PopupMenu popup = _optionsButton.GetPopup();
		popup.SetItemChecked(popup.GetItemIndex(MenuToolbar), _showToolbar);
		popup.SetItemChecked(popup.GetItemIndex(MenuAxis), _showAxis);
		popup.SetItemChecked(popup.GetItemIndex(MenuStats), _showStats);
	}

	private void LoadSettings()
	{
		ConfigFile config = new();
		if (config.Load(SettingsPath) != Error.Ok)
			return;
		_showToolbar = config.GetValue("viewport", "toolbar", false).AsBool();
		_showAxis = config.GetValue("viewport", "orientation_cube", true).AsBool();
		_showStats = config.GetValue("viewport", "diagnostics", false).AsBool();
	}

	private void SaveSettings()
	{
		ConfigFile config = new();
		config.SetValue("viewport", "toolbar", _showToolbar);
		config.SetValue("viewport", "orientation_cube", _showAxis);
		config.SetValue("viewport", "diagnostics", _showStats);
		config.Save(SettingsPath);
	}

	private static Button ToolButton(string text, string tooltip) =>
		new()
		{
			Text = text,
			TooltipText = tooltip,
			Flat = true,
			FocusMode = FocusModeEnum.None,
		};

	private Button _sceneButton = null!;
	private bool _frontView;

	private void ToggleProjection()
	{
		if (_boundCamera is not { } camera)
			return;
		if (_frontView)
		{
			_sceneButton.EmitSignal(BaseButton.SignalName.Pressed);
			camera.Orthographic = false;
			_projectionButton.Text = "Perspective";
			return;
		}
		if (!camera.Orthographic && camera.OrthographicSize <= 1)
			camera.OrthographicSize = 32;
		camera.Orthographic = !camera.Orthographic;
		_projectionButton.Text = camera.Orthographic ? "Orthographic" : "Perspective";
	}

	private void SetViewMode(long id)
	{
		Container.RenderViewport.DebugDraw = id switch
		{
			1 => Viewport.DebugDrawEnum.Unshaded,
			2 => Viewport.DebugDrawEnum.Wireframe,
			3 => Viewport.DebugDrawEnum.Overdraw,
			_ => Viewport.DebugDrawEnum.Disabled,
		};
		_viewModeButton.Text = id switch
		{
			1 => "Unlit",
			2 => "Wireframe",
			3 => "Overdraw",
			_ => "Lit",
		};
	}

	private void OnCameraSpeedChanged(float speed) => _cameraSpeed.SetValueNoSignal(speed);

	private void RefreshStatus()
	{
		if (
			World == null
			|| World.IsDeleted
			|| World.GDNode == null
			|| !IsInstanceValid(World.GDNode)
			|| World.CreatorContext?.Selections == null
			|| World.CreatorContext.Freelook == null
			|| _viewportStatus == null
			|| _statsLabel == null
		)
			return;
		int selected = World.CreatorContext.Selections.SelectedInstances.Count;
		UIField? selectedUI = World
			.CreatorContext.Selections.SelectedInstances.OfType<UIField>()
			.FirstOrDefault();
		string selection = selected == 0 ? "No selection" : $"{selected} selected";
		string moveSnap = CreatorService.Interface.MoveSnapEnabled
			? $"Move {CreatorService.Interface.UserMoveSnapping:g}m"
			: "Move snap off";
		string rotateSnap = CreatorService.Interface.RotateSnapEnabled
			? $"Rotate {CreatorService.Interface.UserRotateSnapping:g}°"
			: "Rotate snap off";
		int editorHidden = SceneVisibilityManager.GetHiddenCount(World);
		string hiddenStatus = editorHidden > 0 ? $"   |   {editorHidden} editor hidden" : "";
		_viewportStatus.Text = $"{selection}   |   {moveSnap}   |   {rotateSnap}{hiddenStatus}";
		Vector3 cameraPosition = World.CreatorContext.Freelook.Position;
		_statsLabel.Text =
			$"{Engine.GetFramesPerSecond()} FPS\n{World.GetDescendants().Length:n0} instances\nCamera  {cameraPosition.X:0.0}, {cameraPosition.Y:0.0}, {cameraPosition.Z:0.0}";

		ToolModeEnum tool = CreatorService.Interface.ToolMode;
		_transformTipsPanel.Visible =
			CreatorService.Interface.ShowTransformTips
			&& selected > 0
			&& (
				selectedUI != null
				|| tool
					is ToolModeEnum.Move
						or ToolModeEnum.Rotate
						or ToolModeEnum.Scale
						or ToolModeEnum.Pivot
			);
		_transformTips.Text =
			selectedUI != null
				? $"UI LAYOUT  •  {selectedUI.AbsoluteSize.X:0} × {selectedUI.AbsoluteSize.Y:0}px\nPosition  {selectedUI.PositionRelative.X * 100:0.#}%, {selectedUI.PositionRelative.Y * 100:0.#}%  •  Size  {selectedUI.SizeRelative.X * 100:0.#}%, {selectedUI.SizeRelative.Y * 100:0.#}%\nAlt: measure edges  •  Shift: disable snapping  •  Arrow keys: nudge"
				: tool switch
				{
					ToolModeEnum.Move =>
						"MOVE  •  Drag an axis handle\nTab + click places the pivot  •  Ruler lines show distance\n1 Select   2 Move   3 Rotate   4 Scale",
					ToolModeEnum.Rotate =>
						"ROTATE  •  Drag a colored ring\nAlt temporarily reduces snapping\n1 Select   2 Move   3 Rotate   4 Scale",
					ToolModeEnum.Scale =>
						"SCALE  •  Drag an axis handle\nShift scales every axis  •  Alt scales from center\n1 Select   2 Move   3 Rotate   4 Scale",
					ToolModeEnum.Pivot =>
						"EDIT PIVOT  •  Drag arrows to move  •  Drag rings to rotate\nReset Pivot restores local position and rotation to 0, 0, 0",
					_ => "",
				};
	}

	public override void _ExitTree()
	{
		if (_boundCamera != null)
			_boundCamera.MoveSpeedChanged -= OnCameraSpeedChanged;
		_boundCamera = null;
		base._ExitTree();
	}
}
