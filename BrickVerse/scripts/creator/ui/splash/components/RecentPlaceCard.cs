// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Linq;
using BrickVerse.Creator.Managers;
using BrickVerse.Creator.Settings;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Schemas.API;
using BrickVerse.Shared;
using BrickVerse.Shared.AssetLoaders;
using Godot;
using Humanizer;

namespace BrickVerse.Creator.UI.Splashes.Components;

public partial class RecentPlaceCard : Button
{
	public ProjectManager.RecentData Data { get; set; }
	public RecentPlaceList ListUI { get; set; } = null!;
	public CreatorPlaceItem? CloudWorld { get; set; }
	public string CloudOwner { get; set; } = "";
	public bool IsRecent { get; set; }
	public bool IsDownloaded { get; set; }

	[Export]
	private Label _placeTitleLabel = null!;

	[Export]
	private Label _recentOpenLabel = null!;

	[Export]
	private Label _pathLabel = null!;

	[Export]
	private TextureRect _thumbnail = null!;

	[Export]
	private MenuButton _menuLabel = null!;

	private HBoxContainer? _row;
	private TextureRect? _rowImage;
	private Label? _location;
	private Label? _date;
	private bool _rowMode;

	public static Label CreateColumn(string title, int index)
	{
		return new Label
		{
			Text = title,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsStretchRatio = new[] { 570, 390, 230, 94 }[index],
			VerticalAlignment = VerticalAlignment.Center,
			ThemeTypeVariation = "CreatorMutedLabel",
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			MouseFilter = MouseFilterEnum.Ignore,
		};
	}

	public void SetRowMode(bool row, float width)
	{
		if (_rowMode == row && !row)
			return;
		_rowMode = row;
		ToggleMode = row;
		GetNode<Control>("Card").Visible = !row;
		if (row && _row == null)
			BuildRow();
		if (_row == null)
			return;
		_row.Visible = row;
		_location!.Visible = width >= 690;
		_date!.Visible = width >= 500;
	}

	private void BuildRow()
	{
		_row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
		AddChild(_row);
		_row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		_row.OffsetLeft = 12;
		_row.OffsetRight = -12;
		_row.AddThemeConstantOverride("separation", 0);
		var identity = new HBoxContainer
		{
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsStretchRatio = 570,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		_row.AddChild(identity);
		_rowImage = new TextureRect
		{
			Texture = _thumbnail.Texture,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
			CustomMinimumSize = new(65, 46),
			SizeFlagsVertical = SizeFlags.ShrinkCenter,
			MouseFilter = MouseFilterEnum.Ignore,
		};
		identity.AddThemeConstantOverride("separation", 13);
		identity.AddChild(_rowImage);
		var text = new VBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkCenter, SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
		identity.AddChild(text);
		var title = CreateColumn(_placeTitleLabel.Text, 0);
		title.AddThemeFontSizeOverride("font_size", 14);
		title.ThemeTypeVariation = "Label";
		text.AddChild(title);
		text.AddChild(CreateColumn(CloudWorld.HasValue ? "World • Place" : "Place file", 0));
		_location = CreateColumn(CloudWorld.HasValue ? CloudOwner : Data.FolderPath, 1);
		_date = CreateColumn(_recentOpenLabel.Text, 2);
		_row.AddChild(_location);
		_row.AddChild(_date);
		_row.AddChild(CreateColumn(CloudWorld?.Status ?? (Data.WorldId > 0 ? "Local + cloud" : "Local"), 3));
		TooltipText = _pathLabel.TooltipText;
	}

	public override void _Ready()
	{
		CreatorPlaceItem? cloud = CloudWorld;
		_placeTitleLabel.Text = cloud?.Name ?? Data.PlaceName;
		DateTime activity = cloud?.UpdatedAt ?? cloud?.CreatedAt ?? Data.LastOpened;
		_recentOpenLabel.Text = cloud.HasValue
			? activity == default ? "Cloud" : $"Updated {activity.Humanize()}"
			: Data.LastOpened == default ? "Local" : Data.LastOpened.Humanize();
		_pathLabel.Text = cloud.HasValue
			? string.Join(" · ", new[] { CloudOwner, cloud.Value.Status, IsDownloaded ? "Downloaded" : "Cloud" }
				.Where(x => !string.IsNullOrEmpty(x)))
			: Data.WorldId > 0 ? "Local + cloud" : "Local";
		_pathLabel.TooltipText =
			cloud.HasValue && !IsDownloaded
				? "This project is in BrickVerse Cloud. Select it to download and begin editing."
				: Data.FolderPath;
		_menuLabel.Visible = IsRecent;
		_placeTitleLabel.ThemeTypeVariation = "CreatorDockHeaderLabel";
		_thumbnail.Texture = GD.Load<Texture2D>(Data.WorldId > 0 || cloud.HasValue
			? "res://assets/textures/creator/lucide/globe.svg"
			: "res://assets/textures/creator/lucide/box.svg");
		_thumbnail.StretchMode = TextureRect.StretchModeEnum.KeepCentered;
		_thumbnail.SelfModulate = new Color("A3A5AB");
		if (_rowImage != null)
		{
			_rowImage.Texture = _thumbnail.Texture;
			_rowImage.StretchMode = TextureRect.StretchModeEnum.KeepCentered;
		}
		else
		{
			var titleRow = _placeTitleLabel.GetParent();
			_menuLabel.Reparent(titleRow, false);
			_menuLabel.ThemeTypeVariation = "CreatorIconButton";
			_menuLabel.CustomMinimumSize = new(20, 18);
			_menuLabel.Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/ellipsis.svg");
			_pathLabel.GetParent().MoveChild(_pathLabel, 1);
		}

		string thumbnailUrl = cloud?.IconUrl ?? Data.ThumbnailUrl;
		if (string.IsNullOrWhiteSpace(thumbnailUrl) && Data.IconID is > 0)
		{
			thumbnailUrl = Globals.ApiEndpoint.PathJoin(
				"/v3/thumbnails/asset/" + Data.IconID.Value
			);
		}
		if (!string.IsNullOrWhiteSpace(thumbnailUrl))
		{
			WebAssetLoader.Singleton.GetResource(
				new() { URL = thumbnailUrl },
				resource =>
				{
					if (IsInstanceValid(_thumbnail) && resource is Texture2D texture)
					{
						_thumbnail.Texture = texture;
						_thumbnail.SelfModulate = Colors.White;
						_thumbnail.StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered;
						if (_rowImage != null)
						{
							_rowImage.Texture = texture;
							_rowImage.StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered;
						}
					}
				}
			);
		}

		PopupMenu menu = _menuLabel.GetPopup();
		menu.IdPressed += OnMenu;

		base._Ready();
	}

	private async void OnMenu(long id)
	{
		switch (id)
		{
			case 91: // Remove from Recents
				if (
					!await CreatorService.Interface.PromptConfirmation(
						"Are you sure you want to remove this from recents? This won't delete the project from your file system"
					)
				)
					return;
				await ProjectManager.RemoveFromRecents(Data.FolderPath);
				ListUI.Reload();
				break;
		}
	}

	public override void _Pressed()
	{
		if (_rowMode)
			ListUI.SelectCard(this);
		else
			OpenProject();
	}

	public override void _GuiInput(InputEvent input)
	{
		if (IsRecent && input is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true })
		{
			var menu = _menuLabel.GetPopup();
			menu.Position = (Vector2I)GetGlobalMousePosition();
			menu.Popup();
			AcceptEvent();
		}
		if (_rowMode && input is InputEventMouseButton { ButtonIndex: MouseButton.Left, DoubleClick: true, Pressed: true })
		{
			OpenProject();
			AcceptEvent();
		}
	}

	public async void OpenProject()
	{
		if (Disabled)
			return;
		Disabled = true;
		try
		{
			if (
				CloudWorld.HasValue
				&& string.IsNullOrWhiteSpace(Data.FolderPath)
				&& CreatorSettingsService.Instance.Get<bool>(
					CreatorSettingKeys.Creator.ConfirmCloudDownload
				)
				&& !await CreatorService.Interface.PromptConfirmation(
					$"Download '{CloudWorld.Value.Name}' and create a local project?"
				)
			)
			{
				return;
			}
			StartupSplash.Singleton.Close();
			string projectName = CloudWorld?.Name ?? Data.PlaceName;
			CreatorService.Interface.LoadOverlay?.SetTitle("Opening " + projectName);
			CreatorService.Interface.LoadOverlay?.SetStatus("Preparing project...");
			CreatorService.Interface.LoadOverlay?.Show();
			await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
			if (!string.IsNullOrWhiteSpace(Data.FolderPath))
				await CreatorService.Singleton.CreateNewSession(Data.FolderPath);
			else if (CloudWorld.HasValue)
				await CreatorService.Singleton.CreateNewSessionByWorldId(
					(CloudWorld.Value.WorldId ?? CloudWorld.Value.Id).ToString()
				);
		}
		catch
		{
			// CreateNewSession reports the detailed error and restores the landing page.
			StartupSplash.Singleton.Open();
		}
		finally
		{
			if (IsInstanceValid(this))
				Disabled = false;
		}

	}
}
