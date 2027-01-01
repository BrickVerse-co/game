// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using BrickVerse.Creator.Managers;
using Godot;
using static BrickVerse.Creator.Managers.ProjectManager;

namespace BrickVerse.Creator.UI.Wizards;

public partial class TemplatePlaceCard : Button
{
	[Export]
	private TextureRect _thumbnailRect = null!;

	[Export]
	private Label _nameLabel = null!;

	[Export]
	private Label _descLabel = null!;
	public string TemplateFolderPath = "";
	public const string Terrain = "terrain";
	public const string Sandbox = "sandbox";

	public static string[] Templates() =>
		["", .. ProjectManager.GetProjectTemplatePaths(), Terrain, Sandbox];

	public void Configure(string path, bool home)
	{
		TemplateFolderPath = path;
		CustomMinimumSize = new(208, home ? 146 : 110);
		var layout = GetNode<VBoxContainer>("Layout");
		layout.OffsetLeft = home ? 16 : 14;
		layout.OffsetTop = home ? 21 : 16;
		layout.OffsetRight = -12;
		layout.MouseFilter = MouseFilterEnum.Ignore;
		layout.AddThemeConstantOverride("separation", home ? 10 : 6);
		layout.GetNode<MarginContainer>("Margin").AddThemeConstantOverride("margin_left", 0);
		_thumbnailRect.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
		_thumbnailRect.CustomMinimumSize = new(24, 24);
		_thumbnailRect.Modulate = new Color("B8C9E2");
		_nameLabel.ThemeTypeVariation = "CreatorDockHeaderLabel";
		if (home)
		{
			var next = new TextureRect
			{
				Texture = GD.Load<Texture2D>("res://assets/textures/creator/lucide/chevron-down.svg"),
				MouseFilter = MouseFilterEnum.Ignore, Modulate = new Color("A3A5AB"),
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				AnchorLeft = 1, AnchorRight = 1, AnchorTop = 1, AnchorBottom = 1,
				OffsetLeft = -34, OffsetRight = -18, OffsetTop = -45, OffsetBottom = -29,
				PivotOffset = new(8, 8), RotationDegrees = -90,
			};
			AddChild(next);
		}
		_thumbnailRect.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
		_nameLabel.AddThemeFontSizeOverride("font_size", home ? 15 : 14);
		_descLabel.AddThemeFontSizeOverride("font_size", home ? 12 : 11);
		(_nameLabel.Text, _descLabel.Text, string icon) = path switch
		{
			"" => (home ? "Empty world" : "Empty", home ? "A clean starting point" : "No default objects", "box"),
			Terrain => ("Terrain", home ? "Landscape and lighting" : "Hills and material", "mountain"),
			Sandbox => (home ? "Script sandbox" : "Sandbox", home ? "Minimal test world" : "Script-ready", "code-xml"),
			_ => ("Baseplate", home ? "Flat grid and spawn" : "Ground and spawn", "layout-grid"),
		};
		_thumbnailRect.Texture = GD.Load<Texture2D>($"res://assets/textures/creator/lucide/{icon}.svg");
	}

	public override void _Ready()
	{
		if (TemplateFolderPath.StartsWith("res://") && !TemplateFolderPath.TrimEnd('/').EndsWith("/baseplate"))
		{
			string f = FileAccess.GetFileAsString(TemplateFolderPath.PathJoin("template.json"));
			TemplateProjectJSON templateData = JsonSerializer.Deserialize(
				f,
				TemplateProjectJSONGenerationContext.Default.TemplateProjectJSON
			);
			_nameLabel.Text = templateData.Name;
			_descLabel.Text = templateData.Description;
			_thumbnailRect.Texture = GD.Load<Texture2D>(
				TemplateFolderPath.PathJoin("thumbnail.png")
			);
		}
	}
}
