// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using Godot;
using BrickVerse.Datamodel.Creator;

namespace BrickVerse.Creator.UI;

internal sealed partial class PixelPainter : Window
{
	private static PixelPainter? _active;
	private readonly PixelCanvas _canvas = new();
	private readonly Label _status = new();
	private readonly SpinBox _width = Dimension();
	private readonly SpinBox _height = Dimension();
	private readonly Button _undo = new() { Text = "Undo" };
	private readonly Button _redo = new() { Text = "Redo" };
	private string _path = "";

	public static void Open() => Open(false);

	private static void Open(bool clothing)
	{
		if (IsInstanceValid(_active))
		{
			_active!.GrabFocus();
			return;
		}

		_active = new PixelPainter { Visible = false, _clothing = clothing };
		CreatorService.Interface.AddChild(_active);
		_active.PopupCenteredClamped(clothing ? new Vector2I(1240, 780) : new Vector2I(900, 740));
	}

	public override void _Ready()
	{
		Title = "Pixel painter";
		Theme = CreatorService.Interface.Theme;
		MinSize = new(540, 420);
		Transient = true;
		Exclusive = true;
		CloseRequested += () => ConfirmDiscard(QueueFree);
		TreeExiting += () => _active = null;

		var margin = new MarginContainer();
		AddChild(margin);
		margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		foreach (string edge in new[] { "left", "top", "right", "bottom" })
			margin.AddThemeConstantOverride("margin_" + edge, 12);
		var columns = new HBoxContainer();
		columns.AddThemeConstantOverride("separation", 12);
		margin.AddChild(columns);
		var layout = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		columns.AddChild(layout);
		layout.AddThemeConstantOverride("separation", 8);
		var files = new HFlowContainer();
		layout.AddChild(files);
		if (!_clothing)
		{
			files.AddChild(new Label { Text = "Width" });
			files.AddChild(_width);
			files.AddChild(new Label { Text = "Height" });
			files.AddChild(_height);
		}
		AddButton(files, "New", () => ConfirmDiscard(() =>
		{
			if (_clothing)
				NewClothing(_typeIndex);
			else
				Reset(Image.CreateEmpty((int)_width.Value, (int)_height.Value, false, Image.Format.Rgba8), "");
		}));
		AddButton(files, "Open PNG", () => ConfirmDiscard(() => ChooseFile(false)));
		AddButton(files, "Save PNG", () => ChooseFile(true));

		var tools = new HFlowContainer();
		layout.AddChild(tools);
		var group = new ButtonGroup();
		foreach (PixelCanvas.Tool tool in Enum.GetValues<PixelCanvas.Tool>())
		{
			var button = AddButton(tools, tool.ToString(), () => _canvas.SelectedTool = tool);
			button.ToggleMode = true;
			button.ButtonGroup = group;
			if (tool == PixelCanvas.Tool.Pencil)
			{
				button.ButtonPressed = true;
				_canvas.ColorPicked += _ =>
				{
					button.ButtonPressed = true;
					_canvas.SelectedTool = PixelCanvas.Tool.Pencil;
				};
			}
		}
		var color = new ColorPickerButton
		{
			Color = _canvas.Ink,
			EditAlpha = true,
			CustomMinimumSize = new(48, 30),
			TooltipText = "Paint color and opacity",
		};
		tools.AddChild(color);
		color.ColorChanged += value => _canvas.Ink = value;
		_canvas.ColorPicked += value => color.Color = value;
		tools.AddChild(_undo);
		tools.AddChild(_redo);
		_undo.Pressed += _canvas.Undo;
		_redo.Pressed += _canvas.Redo;
		var grid = new CheckButton { Text = "Grid", ButtonPressed = true };
		tools.AddChild(grid);
		grid.Toggled += enabled => { _canvas.Grid = enabled; _canvas.QueueRedraw(); };

		var brush = new SpinBox { MinValue = 1, MaxValue = 64, Value = 1, Prefix = "Brush" };
		tools.AddChild(brush);
		brush.ValueChanged += value => _canvas.BrushSize = (int)value;
		var mirror = new CheckButton { Text = "Mirror" };
		tools.AddChild(mirror);
		mirror.Toggled += enabled => _canvas.Mirror = enabled;

		var swatches = new HFlowContainer();
		layout.AddChild(swatches);
		foreach (string hex in new[]
		{
			"000000", "FFFFFF", "9CA3AF", "4B5563", "EF4444", "F97316", "FACC15", "22C55E",
			"14B8A6", "38BDF8", "4B8CFF", "1E3A8A", "8B5CF6", "EC4899", "8B5E3C", "F2C9A0",
		})
		{
			var value = new Color(hex);
			var swatch = new Button { CustomMinimumSize = new(22, 22), TooltipText = "#" + hex };
			var style = new StyleBoxFlat { BgColor = value };
			foreach (string state in new[] { "normal", "hover", "pressed", "focus" })
				swatch.AddThemeStyleboxOverride(state, style);
			swatches.AddChild(swatch);
			swatch.Pressed += () => color.Color = _canvas.Ink = value;
		}

		var scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
		layout.AddChild(scroll);
		scroll.AddChild(_canvas);
		var footer = new HBoxContainer();
		layout.AddChild(footer);
		_status.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		_status.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
		footer.AddChild(_status);
		var zoom = new HSlider { MinValue = 1, MaxValue = 32, Step = 1, CustomMinimumSize = new(120, 0) };
		footer.AddChild(new Label { Text = "Zoom" });
		footer.AddChild(zoom);
		zoom.ValueChanged += value => _canvas.Zoom = (int)value;
		_canvas.Changed += Refresh;
		_canvas.ZoomChanged += value => zoom.SetValueNoSignal(value);
		if (_clothing)
		{
			columns.AddChild(BuildClothingPanel());
			NewClothing(0);
		}
		else
			Reset(Image.CreateEmpty(64, 64, false, Image.Format.Rgba8), "");
	}

	private static SpinBox Dimension() => new() { MinValue = 1, MaxValue = PixelCanvas.Limit, Value = 64 };

	private static Button AddButton(Container parent, string text, Action action)
	{
		var button = new Button { Text = text };
		parent.AddChild(button);
		button.Pressed += action;
		return button;
	}

	private void Reset(Image image, string path)
	{
		_width.Value = image.GetWidth();
		_height.Value = image.GetHeight();
		_path = path;
		_canvas.Reset(image);
	}

	private void Refresh()
	{
		_undo.Disabled = !_canvas.CanUndo;
		_redo.Disabled = !_canvas.CanRedo;
		Title = (_canvas.Dirty ? "* " : "") + (_clothing ? "Clothing maker" : "Pixel painter") +
			(_path.Length == 0 ? "" : " — " + System.IO.Path.GetFileName(_path));
		_status.Text = $"{_canvas.Picture.GetWidth()} × {_canvas.Picture.GetHeight()} px   ·   Right-click to erase";
	}

	private void ConfirmDiscard(Action proceed)
	{
		if (!_canvas.Dirty)
		{
			proceed();
			return;
		}

		var confirmation = new ConfirmationDialog
		{
			Title = "Unsaved painting",
			Transient = true,
			Exclusive = true,
			DialogText = "Discard unsaved changes to this painting?",
			OkButtonText = "Discard",
		};
		AddChild(confirmation);
		confirmation.Confirmed += proceed;
		confirmation.Confirmed += confirmation.QueueFree;
		confirmation.Canceled += confirmation.QueueFree;
		confirmation.PopupCentered();
	}

	private void ChooseFile(bool save)
	{
		var dialog = new FileDialog
		{
			Access = FileDialog.AccessEnum.Filesystem,
			FileMode = save ? FileDialog.FileModeEnum.SaveFile : FileDialog.FileModeEnum.OpenFile,
			UseNativeDialog = true,
			Transient = true,
			Exclusive = true,
			Filters = ["*.png ; PNG images"],
		};
		AddChild(dialog);
		if (save)
			dialog.CurrentPath = _path.Length == 0 ? "painting.png" : _path;
		dialog.FileSelected += path =>
		{
			if (save)
			{
				if (_canvas.Picture.SavePng(path) != Error.Ok)
				{
					_status.Text = "Could not save PNG.";
					return;
				}
				_path = path;
				_canvas.MarkSaved();
				_status.Text = "Saved " + System.IO.Path.GetFileName(path);
			}
			else
			{
				var image = new Image();
				if (image.Load(path) != Error.Ok || image.IsEmpty()
					|| image.GetWidth() > PixelCanvas.Limit || image.GetHeight() > PixelCanvas.Limit)
				{
					_status.Text = $"Choose a PNG up to {PixelCanvas.Limit} × {PixelCanvas.Limit} pixels.";
					return;
				}
				image.Convert(Image.Format.Rgba8);
				Reset(image, path);
			}
		};
		dialog.FileSelected += _ => dialog.QueueFree();
		dialog.Canceled += dialog.QueueFree;
		dialog.PopupCenteredRatio(0.75f);
	}

	public override void _UnhandledKeyInput(InputEvent input)
	{
		if (input is not InputEventKey { Pressed: true, Echo: false } key || !(key.CtrlPressed || key.MetaPressed))
			return;
		switch (key.Keycode)
		{
			case Key.Z when !key.ShiftPressed: _canvas.Undo(); break;
			case Key.Y:
			case Key.Z: _canvas.Redo(); break;
			case Key.S: ChooseFile(true); break;
			default: return;
		}
		SetInputAsHandled();
	}
}
