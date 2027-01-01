// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.IO;
using BrickVerse.Creator.Managers;
using BrickVerse.Creator.UI.Splashes;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;

namespace BrickVerse.Creator.UI.Wizards;

public partial class NewProjectWizard : Control
{
	public const string TemplatesCardPath =
		"res://scenes/creator/wizard/new_project/component/template_place_card.tscn";
	public const string DefaultProjectName = "Untitled Place";
	public bool ReturnToSplash = false;

	[Export]
	private LineEdit _projectNameEdit = null!;

	[Export]
	private LineEdit _projectPathEdit = null!;

	[Export]
	private Button _pathBrowseBtn = null!;

	[Export]
	private Button _createBtn = null!;

	[Export]
	private Button _backBtn = null!;

	[Export]
	private Control _templatesContainer = null!;

	[Export]
	private BaseButton _gitCheckBtn = null!;
	private ButtonGroup _templateBtnGroup = new();
	private string _targetTemplatePath = "";
	private bool _isSanitizing = false;

	public static NewProjectWizard Singleton { get; private set; } = null!;

	public NewProjectWizard()
	{
		Singleton = this;
	}

	public override void _Ready()
	{
		Resized += ResizeDialog;
		ResizeDialog();
		_backBtn.Pressed += Back;
		_projectNameEdit.TextSubmitted += _ => CreateSubmit();
		_pathBrowseBtn.Pressed += BrowsePath;
		_createBtn.Pressed += CreateSubmit;
		_templateBtnGroup.Pressed += OnTemplateBtnPressed;
		_projectNameEdit.TextChanged += OnNameEditTextChanged;
		foreach (string path in TemplatePlaceCard.Templates())
			CreateTemplateCard(path);
		_templateBtnGroup.GetButtons()[0].ButtonPressed = true;
	}

	private void ResizeDialog()
	{
		var dialog = GetNode<Control>("Dialog");
		dialog.Size = new(Mathf.Min(920, Size.X - 32), Mathf.Min(670, Size.Y - 32));
		dialog.Position = (Size - dialog.Size) / 2;
		var fields = GetNode<VBoxContainer>("Dialog/Fields");
		var templates = fields.GetNode<Control>("Templates");
		templates.CustomMinimumSize = new(0, Size.Y >= 700 ? 134 : 76);
		templates.SizeFlagsVertical = SizeFlags.Fill;
		fields.GetNode<Control>("Info").Visible = Size.Y >= 650;
		fields.GetNode<Control>("Hint").Visible = Size.Y >= 530;
		fields.AddThemeConstantOverride("separation", Size.Y >= 700 ? 8 : 4);
	}

	private void OnNameEditTextChanged(string newText)
	{
		if (_isSanitizing)
			return;

		string cleansedName = newText.SanitizeFileName();

		if (cleansedName != newText)
		{
			_isSanitizing = true;
			int caret = _projectNameEdit.CaretColumn;
			_projectNameEdit.Text = cleansedName;
			_projectNameEdit.CaretColumn = Math.Min(caret, cleansedName.Length);
			_isSanitizing = false;
		}


	}

	private void OnTemplateBtnPressed(BaseButton button)
	{
		if (button is TemplatePlaceCard card)
		{
			_targetTemplatePath = card.TemplateFolderPath;
		}
	}

	private TemplatePlaceCard CreateTemplateCard(string p)
	{
		TemplatePlaceCard card = Globals.CreateInstanceFromScene<TemplatePlaceCard>(
			TemplatesCardPath
		);
		card.Configure(p, false);
		card.ButtonGroup = _templateBtnGroup;
		_templatesContainer.AddChild(card);

		return card;
	}

	public void Open(string? template = null)
	{
		if (template != null)
		{
			foreach (TemplatePlaceCard card in _templatesContainer.GetChildren())
			{
				if (card.TemplateFolderPath != template)
					continue;
				card.ButtonPressed = true;
				_targetTemplatePath = template;
				break;
			}
		}
		Visible = true;
		ResizeDialog();
		_projectNameEdit.GrabFocus();
		_projectNameEdit.Text = DefaultProjectName;
		_projectPathEdit.Text = CreatorService.DefaultProjectsAbsolutePath.SanitizePath();
	}

	public void Back()
	{
		Close();
		if (ReturnToSplash)
		{
			ReturnToSplash = false;
			StartupSplash.Singleton.Open();
		}
	}

	public void Close()
	{
		Visible = false;
	}

	private async void CreateSubmit()
	{
		if (_createBtn.Disabled)
			return;
		_createBtn.Disabled = true;
		_backBtn.Disabled = true;
		try
		{
			string projName = _projectNameEdit.Text;
			string projPath = _projectPathEdit.Text.Trim();
			bool useGit = _gitCheckBtn.ButtonPressed;

			if (string.IsNullOrWhiteSpace(projName))
			{
				CreatorService.Interface.PopupAlert("Please name your project");
				return;
			}

			if (projName is "." or ".." || projName != projName.SanitizeFileName() || Path.GetFileName(projName) != projName)
			{
				CreatorService.Interface.PopupAlert("Project name contains invalid characters");
				return;
			}

			if (string.IsNullOrWhiteSpace(projPath))
			{
				CreatorService.Interface.PopupAlert("Please specify a folder to create project on");
				return;
			}

			projPath = Path.Join(projPath, projName);
			if (!Directory.Exists(projPath))
			{
				Directory.CreateDirectory(projPath);
			}
			else if (
				Directory.GetFiles(projPath).Length != 0
				|| Directory.GetDirectories(projPath).Length != 0
			)
			{
				bool confirm = await CreatorService.Interface.PromptConfirmation(
					"There are already files in this folder. Proceed anyway?"
				);
				if (!confirm)
					return;
			}
			try
			{
				if (!_targetTemplatePath.StartsWith("res://"))
				{
					await ProjectManager.NewProject(projPath, new() { ProjectName = projName });
					PopulateStarterWorld();
				}
				else
				{
					await ProjectManager.NewProjectFromTemplate(
						projPath,
						_targetTemplatePath,
						new() { ProjectName = projName }
					);
				}
			}
			catch (Exception ex)
			{
				BV.PrintErr(ex);
				CreatorService.Interface.PopupAlert(ex.Message, "Project create failed");
				return;
			}

			if (useGit)
			{
				// Initialize git
				try
				{
					await ProjectManager.InitializeGit(projPath);
				}
				catch (Exception ex)
				{
					BV.PrintErr(ex);
					CreatorService.Interface.PopupAlert(ex.Message, "Git initialization Failure");
				}
			}
		}
		catch (Exception ex)
		{
			BV.PrintErr(ex);
			CreatorService.Interface.PopupAlert("Failed to create new project");
			return;
		}
		finally
		{
			_createBtn.Disabled = false;
			_backBtn.Disabled = false;
		}
		if (ReturnToSplash)
		{
			ReturnToSplash = false;
			StartupSplash.Singleton.Close();
		}
		Close();
	}

	private void PopulateStarterWorld()
	{
		if (World.Current is not World world || string.IsNullOrEmpty(_targetTemplatePath))
			return;
		if (_targetTemplatePath == TemplatePlaceCard.Terrain)
		{
			world.Terrain.FillBlock(new Vector3(0, -4, 0), new Vector3(96, 8, 96));
			world.Terrain.FillBall(new Vector3(-22, 0, 14), 16);
			world.Terrain.FillBall(new Vector3(22, 0, -14), 12);
		}
		else if (_targetTemplatePath == TemplatePlaceCard.Sandbox)
		{
			var script = world.New<ServerScript>();
			script.Name = "Sandbox";
			script.Source = "print(\"Sandbox ready\")";
			script.Parent = world.ScriptService;
		}
		CreatorService.SaveCurrentFile();
	}

	private void BrowsePath()
	{
		CreatorService.Interface.PromptFileSelect(
			new()
			{
				Title = "Choose Destination",
				CurrentDirectory = _projectPathEdit.Text.GetBaseDir(),
				DialogMode = DisplayServer.FileDialogMode.OpenDir,
			},
			OnPathBrowsed
		);
	}

	private void OnPathBrowsed(string[] paths)
	{
		if (paths.Length == 0)
			return;
		string path = paths[0];

		if (string.IsNullOrWhiteSpace(path))
		{
			return;
		}

		_projectPathEdit.Text = path;
	}
}
