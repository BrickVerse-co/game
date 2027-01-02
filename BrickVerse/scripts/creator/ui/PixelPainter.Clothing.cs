// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.UI;

// Clothing and face designer built on the painter.
internal sealed partial class PixelPainter
{
	private const string TemplateFolder = "res://assets/textures/creator/templates/";
	private static readonly string[] ClothingTypes = ["Shirt", "Pants", "Face", "FaceMakeup"];

	// Classic 585 × 559 clothing layout.
	private static readonly (string Name, Rect2I Area)[] ClothingRegions =
	[
		("Torso front", new(231, 74, 128, 128)),
		("Torso back", new(427, 74, 128, 128)),
		("Torso right", new(165, 74, 64, 128)),
		("Torso left", new(361, 74, 64, 128)),
		("Torso top", new(231, 8, 128, 64)),
		("Torso bottom", new(231, 204, 128, 64)),
		("Right limb left", new(19, 355, 64, 128)),
		("Right limb back", new(85, 355, 64, 128)),
		("Right limb right", new(151, 355, 64, 128)),
		("Right limb front", new(217, 355, 64, 128)),
		("Right limb top", new(217, 289, 64, 64)),
		("Right limb bottom", new(217, 485, 64, 64)),
		("Left limb front", new(308, 355, 64, 128)),
		("Left limb left", new(374, 355, 64, 128)),
		("Left limb back", new(440, 355, 64, 128)),
		("Left limb right", new(506, 355, 64, 128)),
		("Left limb top", new(308, 289, 64, 64)),
		("Left limb bottom", new(308, 485, 64, 64)),
	];

	private bool _clothing;
	private UgcPreview? _preview;
	private OptionButton? _typeChoice;
	private OptionButton? _regionChoice;
	private int _typeIndex;
	private bool _previewStale;
	private double _previewDelay;

	public static void OpenClothing() => Open(true);

	private string ClothingKind => ClothingTypes[_typeIndex];
	private bool IsFace => ClothingKind is "Face" or "FaceMakeup";

	private Control BuildClothingPanel()
	{
		var panel = new VBoxContainer { CustomMinimumSize = new(340, 0) };
		panel.AddThemeConstantOverride("separation", 8);

		_typeChoice = new OptionButton();
		foreach (string type in ClothingTypes)
			_typeChoice.AddItem(type);
		panel.AddChild(_typeChoice);
		_typeChoice.ItemSelected += index =>
		{
			ConfirmDiscard(() => NewClothing((int)index));
			_typeChoice.Select(_typeIndex);
		};

		var guide = new HBoxContainer();
		panel.AddChild(guide);
		guide.AddChild(new Label { Text = "Template" });
		var opacity = new HSlider
		{
			MaxValue = 1,
			Step = 0.05,
			Value = _canvas.GuideOpacity,
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
		};
		guide.AddChild(opacity);
		opacity.ValueChanged += value =>
		{
			_canvas.GuideOpacity = (float)value;
			_canvas.QueueRedraw();
		};
		var mask = new CheckButton { Text = "Paint inside template only", ButtonPressed = true };
		panel.AddChild(mask);
		mask.Toggled += _ => ApplyMask(mask.ButtonPressed);
		_typeChoice.ItemSelected += _ => ApplyMask(mask.ButtonPressed);

		var place = new HBoxContainer();
		panel.AddChild(place);
		_regionChoice = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		place.AddChild(_regionChoice);
		AddButton(place, "Place image...", () => ChooseImage(image =>
		{
			Rect2I area = IsFace || _regionChoice!.Selected == 0
				? new Rect2I(Vector2I.Zero, _canvas.Picture.GetSize())
				: ClothingRegions[_regionChoice.Selected - 1].Area;
			_canvas.Place(image, area);
		}));

		_preview = new UgcPreview();
		panel.AddChild(_preview);
		_preview.Ready += () => _previewStale = true;

		AddButton(panel, "Publish...", ShowPublish);
		_canvas.Changed += () => _previewStale = true;
		return panel;
	}

	private void NewClothing(int typeIndex)
	{
		_typeIndex = typeIndex;
		_typeChoice!.Select(typeIndex);
		string template = TemplateFolder + ClothingKind switch
		{
			"Shirt" => "Classic_Shirt.webp",
			"Pants" => "Classic_Pants.webp",
			_ => "Classic_Face.png",
		};
		Texture2D? guide = ResourceLoader.Exists(template) ? ResourceLoader.Load<Texture2D>(template) : null;
		if (guide == null)
			BV.PrintErr("Clothing template is missing: " + template);
		Vector2I size = IsFace ? new(512, 512) : new(585, 559);

		_canvas.Guide = guide;
		_canvas.MirrorSum = IsFace ? null : 589;
		_canvas.Mask = IsFace ? null : Array.ConvertAll(ClothingRegions, region => region.Area);

		_regionChoice!.Clear();
		_regionChoice.AddItem("Whole canvas");
		if (!IsFace)
			foreach ((string name, _) in ClothingRegions)
				_regionChoice.AddItem(name);
		if (!IsFace)
			_regionChoice.Select(1);

		Reset(Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8), "");
	}

	private void ApplyMask(bool enabled) =>
		_canvas.Mask = enabled && !IsFace
			? Array.ConvertAll(ClothingRegions, region => region.Area)
			: null;

	public override void _Process(double delta)
	{
		_previewDelay -= delta;
		if (!_previewStale || _previewDelay > 0 || _preview == null || !_preview.IsNodeReady())
			return;
		_previewStale = false;
		_previewDelay = 0.15;
		_preview.SetTexture(ClothingKind, _canvas.Picture);
	}

	private void ChooseImage(Action<Image> chosen)
	{
		var dialog = new FileDialog
		{
			Access = FileDialog.AccessEnum.Filesystem,
			FileMode = FileDialog.FileModeEnum.OpenFile,
			UseNativeDialog = true,
			Transient = true,
			Exclusive = true,
			Filters = ["*.png,*.jpg,*.jpeg,*.webp ; Images"],
		};
		AddChild(dialog);
		dialog.FileSelected += path =>
		{
			dialog.QueueFree();
			var image = new Image();
			if (image.Load(path) != Error.Ok || image.IsEmpty())
				_status.Text = "That image could not be read.";
			else
				chosen(image);
		};
		dialog.Canceled += dialog.QueueFree;
		dialog.PopupCenteredRatio(0.75f);
	}

	private void ShowPublish()
	{
		var dialog = new AcceptDialog
		{
			Title = "Publish " + ClothingKind,
			OkButtonText = "Close",
			Transient = true,
			Exclusive = true,
		};
		var form = new UgcPublishForm
		{
			ItemType = ClothingKind,
			Build = () =>
			{
				if (_canvas.Picture.IsInvisible())
					throw new InvalidOperationException("Paint something before publishing.");
				return new UgcUpload(_canvas.Picture.SavePngToBuffer(), null, Vector3.Zero);
			},
		};
		dialog.AddChild(form);
		AddChild(dialog);
		dialog.Confirmed += dialog.QueueFree;
		dialog.Canceled += dialog.QueueFree;
		dialog.PopupCentered(new Vector2I(380, 460));
	}
}
