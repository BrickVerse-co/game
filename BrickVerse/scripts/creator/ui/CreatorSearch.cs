// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using Godot;

namespace BrickVerse.Creator.UI;

internal static class CreatorSearch
{
	public static void Configure(LineEdit field)
	{
		if (field.HasNode("SearchGlyph"))
			return;
		var search = new TextureRect
		{
			Name = "SearchGlyph", Texture = GD.Load<Texture2D>("res://assets/textures/creator/lucide/search.svg"), MouseFilter = Control.MouseFilterEnum.Ignore,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			AnchorTop = 0.5f, AnchorBottom = 0.5f, OffsetLeft = 9, OffsetTop = -7, Size = new(14, 14), Modulate = new Color("71747C"),
		};
		field.AddChild(search);
		foreach (string state in new[] { "normal", "focus" })
		{
			var style = (StyleBox)field.GetThemeStylebox(state).Duplicate();
			style.ContentMarginLeft = 30;
			field.AddThemeStyleboxOverride(state, style);
		}
	}
}
