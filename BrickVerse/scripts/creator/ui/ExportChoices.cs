// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using Godot;

namespace BrickVerse.Creator.UI;

internal sealed partial class ExportChoices : BoxContainer
{
	private readonly List<Button> _buttons = [];
	private readonly ButtonGroup _group = new();
	internal int Selected { get; private set; }
	internal event Action? Changed;

	internal static Texture2D Icon(string name) => GD.Load<Texture2D>("res://assets/textures/creator/lucide/" + name + ".svg");
	private static StyleBoxFlat Surface(string fill, string border)
	{
		var style = new StyleBoxFlat
		{
			BgColor = new Color(fill), BorderColor = new Color(border),
			ContentMarginLeft = 10, ContentMarginRight = 10, ContentMarginTop = 9, ContentMarginBottom = 9,
		};
		style.SetBorderWidthAll(1);
		style.SetCornerRadiusAll(5);
		return style;
	}

	internal ExportChoices() { AddThemeConstantOverride("separation", 6); }

	internal void Choice(string icon, string title, string detail)
	{
		int index = _buttons.Count;
		var button = new Button
		{
			ButtonGroup = _group, ToggleMode = true, TooltipText = detail, Text = title,
			Icon = Icon(icon), Alignment = HorizontalAlignment.Left, ClipText = true,
			SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new(0, 40),
		};
		button.AddThemeConstantOverride("icon_max_width", 16);
		button.AddThemeConstantOverride("h_separation", 8);
		button.AddThemeStyleboxOverride("normal", Surface("151618", "303236"));
		button.AddThemeStyleboxOverride("hover", Surface("242629", "44474D"));
		foreach (var state in new[] { "pressed", "hover_pressed" })
			button.AddThemeStyleboxOverride(state, Surface("30353D", "B8C9E2"));
		button.AddThemeColorOverride("icon_pressed_color", new Color("B8C9E2"));
		button.Pressed += () => Select(index);
		_buttons.Add(button);
		AddChild(button);
		if (index == 0) button.ButtonPressed = true;
	}

	internal void Select(int index)
	{
		if (index < 0 || index >= _buttons.Count) return;
		_buttons[index].ButtonPressed = true;
		Selected = index;
		Changed?.Invoke();
	}
}
