// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using Godot;

namespace BrickVerse.Creator.Properties;

public sealed partial class BooleanProperty : CheckButton, IProperty<bool>
{
	private bool _value = false;

	public bool Value
	{
		get => _value;
		set
		{
			_value = value;
			Refresh();
		}
	}

	public Type PropertyType { get; set; } = null!;

	public event Action<object?>? ValueChanged;

	public object? GetValue()
	{
		return Value;
	}

	public void SetValue(object? value)
	{
		if (value == null)
			return;
		Value = (bool)value;
	}

	public void Refresh()
	{
		SetPressedNoSignal(_value);
	}

	public override void _Draw()
	{
		float y = Size.Y / 2;
		var fill = new Color(ButtonPressed ? "B8C9E2" : "41444B");
		if (IsHovered())
			fill = fill.Lightened(0.12f);
		DrawLine(new(8, y), new(24, y), fill, 16);
		DrawCircle(new(8, y), 8, fill, true, -1, true);
		DrawCircle(new(24, y), 8, fill, true, -1, true);
		DrawCircle(new(ButtonPressed ? 24 : 8, y), 5.5f, new Color(ButtonPressed ? "191A1D" : "A3A5AB"), true, -1, true);
	}

	public override void _Ready()
	{
		var blank = ImageTexture.CreateFromImage(Image.CreateEmpty(1, 1, false, Image.Format.Rgba8));
		foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled" })
			AddThemeStyleboxOverride(state, new StyleBoxEmpty());
		foreach (string state in new[] { "checked", "unchecked", "checked_disabled", "unchecked_disabled" })
			AddThemeIconOverride(state, blank);
		CustomMinimumSize = new Vector2(32, 24);
		Refresh();

		Toggled += on =>
		{
			ValueChanged?.Invoke(on);
		};
	}
}
