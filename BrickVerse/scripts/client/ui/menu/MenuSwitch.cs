// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using Godot;

namespace BrickVerse.Client.UI;

internal sealed partial class MenuSwitch : BaseButton
{
	public MenuSwitch()
	{
		ToggleMode = true;
		CustomMinimumSize = new(46, 26);
		MouseDefaultCursorShape = CursorShape.PointingHand;
		Toggled += _ => QueueRedraw();
		MouseEntered += QueueRedraw;
		MouseExited += QueueRedraw;
		FocusEntered += QueueRedraw;
		FocusExited += QueueRedraw;
	}

	public override void _Draw()
	{
		var track = UIGameMenu.Surface(ButtonPressed ? "F2F2F2" : "282828", 13, 0,
			HasFocus() || IsHovered() ? "AAAAAA" : "424242");
		DrawStyleBox(track, new Rect2(Vector2.Zero, Size));
		DrawCircle(new Vector2(ButtonPressed ? 33 : 13, 13), 10,
			new Color(ButtonPressed ? "181818" : "AAAAAA"));
	}
}
