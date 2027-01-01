// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using BrickVerse.Shared;
using Godot;
using Mode = Godot.DisplayServer.WindowMode;
using Edge = Godot.DisplayServer.WindowResizeEdge;

namespace BrickVerse.Creator.UI;

internal sealed partial class CreatorWindowControls : HBoxContainer
{
	private readonly Label _title;
	private Button _maximize = null!;

	public CreatorWindowControls(Label title) => _title = title;

	public override void _Ready()
	{
		Hide();
		if (Globals.IsInGDEditor || !OS.HasFeature("desktop"))
		{
			SetProcess(false);
			SetProcessInput(false);
			return;
		}

		AddThemeConstantOverride("separation", 0);
		AddButton("−", "Minimize").Pressed += () => DisplayServer.WindowSetMode(Mode.Minimized);
		_maximize = AddButton("□", "Maximize");
		_maximize.Pressed += ToggleMaximize;
		AddButton("×", "Close").Pressed += () => Globals.Singleton.Quit();

		_title.MouseFilter = MouseFilterEnum.Pass;
		_title.GuiInput += OnTitleInput;
		TreeExiting += () => _title.GuiInput -= OnTitleInput;
	}

	private Button AddButton(string text, string tooltip)
	{
		var button = new Button
		{
			Text = text,
			TooltipText = tooltip,
			ThemeTypeVariation = "CreatorIconButton",
			CustomMinimumSize = new(32, 30),
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
		};
		button.AddThemeFontSizeOverride("font_size", 17);
		AddChild(button);
		return button;
	}

	public override void _Process(double delta)
	{
		var mode = DisplayServer.WindowGetMode();
		Visible = DisplayServer.WindowGetFlag(DisplayServer.WindowFlags.Borderless)
			&& mode is not (Mode.Fullscreen or Mode.ExclusiveFullscreen);
		_title.CustomMinimumSize = new(Visible ? 48 : 0, 0);
		_maximize.Text = mode == Mode.Maximized ? "❐" : "□";
		_maximize.TooltipText = mode == Mode.Maximized ? "Restore" : "Maximize";
	}

	private static void ToggleMaximize()
	{
		DisplayServer.WindowSetMode(
			DisplayServer.WindowGetMode() == Mode.Maximized ? Mode.Windowed : Mode.Maximized
		);
	}

	private void OnTitleInput(InputEvent input)
	{
		if (!Visible || input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mouse)
			return;

		if (mouse.DoubleClick)
			ToggleMaximize();
		else
			DisplayServer.WindowStartDrag();
		_title.AcceptEvent();
	}

	public override void _Input(InputEvent input)
	{
		if (!IsVisibleInTree() || DisplayServer.WindowGetMode() != Mode.Windowed
			|| input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mouse)
			return;

		// Restore native edge resizing when the system frame is hidden.
		Vector2 size = GetViewport().GetVisibleRect().Size;
		Vector2 point = mouse.Position;
		int x = point.X < 5 ? -1 : point.X >= size.X - 5 ? 1 : 0;
		int y = point.Y < 5 ? -1 : point.Y >= size.Y - 5 ? 1 : 0;
		if (x == 0 && y == 0)
			return;

		DisplayServer.WindowStartResize((x, y) switch
		{
			(-1, -1) => Edge.TopLeft,
			(1, -1) => Edge.TopRight,
			(-1, 1) => Edge.BottomLeft,
			(1, 1) => Edge.BottomRight,
			(-1, 0) => Edge.Left,
			(1, 0) => Edge.Right,
			(0, -1) => Edge.Top,
			_ => Edge.Bottom,
		});
		GetViewport().SetInputAsHandled();
	}
}
