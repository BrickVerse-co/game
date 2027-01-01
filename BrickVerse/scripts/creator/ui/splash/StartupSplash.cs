// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.IO;
using System.Linq;
using BrickVerse.Creator.Managers;
using BrickVerse.Creator.Settings;
using BrickVerse.Creator.UI.Splashes.Components;
using BrickVerse.Creator.UI.Wizards;
using BrickVerse.Creator.Utils;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;

namespace BrickVerse.Creator.UI.Splashes;

public partial class StartupSplash : Control
{
	[Export]
	private Button _newButton = null!;

	[Export]
	private Button _openButton = null!;

	[Export]
	private Button _recentsButton = null!;

	[Export]
	private Button _settingsButton = null!;

	[Export]
	private Button _closeButton = null!;

	[Export]
	private Button _homeButton = null!;

	[Export]
	private Button _cloudButton = null!;

	[Export]
	private ScrollContainer _recentWorldsScroll = null!;

	[Export]
	private Label _versionNumber = null!;

	[Export]
	private Button _localButton = null!;

	[Export]
	private Control _homePage = null!;

	[Export]
	private Control _cloudPage = null!;

	public static StartupSplash Singleton { get; private set; } = null!;
	private static bool _startupRecoveryPrompted;
	private RecentPlaceList _localList = null!;
	private RecentPlaceList _cloudList = null!;
	private Button _activePage = null!;

	public StartupSplash()
	{
		Singleton = this;
	}

	public override void _Ready()
	{
		_newButton.Pressed += OnNew;
		_openButton.Pressed += CreatorService.Interface.PromptOpenWorld;
		_localButton.Pressed += () => ShowLocal(_localButton);
		_recentsButton.Pressed += () => ShowLocal(_recentsButton);
		_homePage.GetNode<Button>("RecentHeader/All").Pressed += () => ShowLocal(_recentsButton);
		_templatesButton = _homeButton.GetNode<Button>("../Templates");
		_templatesButton.Pressed += () => ShowLocal(_templatesButton);
		_localList = _recentWorldsScroll.GetNode<RecentPlaceList>("GridMargin/List");
		_cloudList = _cloudPage.GetNode<RecentPlaceList>("CloudPanel/Margin/Area/Scroll/GridMargin/List");
		BuildTemplates();
		ShowLocal(_homeButton);
		_settingsButton.Pressed += CreatorService.Interface.OpenSettings;
		_closeButton.Pressed += Close;
		_homeButton.Pressed += OnHome;
		_cloudButton.Pressed += OnCloud;
		GetNode<CreatorToolbarUserChip>("Page/TopBar/TopMargin/TopRow/AuthenticatedUser")
			.AddLauncherActions(
				("Creator guide", OnTutorial),
				("Documentation", () => OpenExternalUrl(CreatorWebLinks.Docs)),
				("Community", () => OpenExternalUrl(CreatorWebLinks.Community)),
				("Support", () => OpenExternalUrl(CreatorWebLinks.Support))
			);

		_versionNumber.Text = $"Creator {Globals.AppVersion.TrimStart('v')}";
		var status = _versionNumber.GetNode<Label>("../StatusRow/Status");
		var timer = new Timer { WaitTime = 1, Autostart = true, IgnoreTimeScale = true };
		timer.Timeout += () =>
		{
			bool online = TeamCreate.TeamCreateService.Instance?.ApiReachable == true;
			status.Text = online ? "Online" : "Offline";
			status.Modulate = new Color(online ? "8FC6A6" : "A3A5AB");
		};
		AddChild(timer);
		Resized += UpdateResponsiveLayout;
		VisibilityChanged += UpdateResponsiveLayout;
		UpdateResponsiveLayout();
		base._Ready();
		PromptStartupRecovery();
	}

	private async void PromptStartupRecovery()
	{
		if (_startupRecoveryPrompted)
			return;
		_startupRecoveryPrompted = true;
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		if (World.Current != null || CreatorService.CurrentSession != null)
			return;
		try
		{
			ProjectManager.RecentData? recent = (
				await ProjectManager.GetRecents(false)
			).FirstOrDefault();
			if (
				!recent.HasValue
				|| string.IsNullOrWhiteSpace(recent.Value.FolderPath)
				|| !Directory.Exists(recent.Value.FolderPath)
			)
				return;
			string projectName = new DirectoryInfo(recent.Value.FolderPath).Name;
			string backups = Path.Combine(recent.Value.FolderPath, ".bvproject", "backups");
			string? newest = Directory.Exists(backups)
				? Directory
					.GetDirectories(backups)
					.Where(path =>
						!Path.GetFileName(path).StartsWith(".partial-", StringComparison.Ordinal)
					)
					.OrderByDescending(path => path)
					.FirstOrDefault()
				: null;
			string target = recent.Value.FolderPath;
			var snapshot = newest == null ? default : await ProjectSnapshotManager.ValidateAsync(newest);
			if (snapshot.Valid)
			{
				int choice = await CreatorService.Interface.ShowPlaceDecision(
					"Recover unsaved changes",
					$"An autosave is available for {projectName}.",
					[
						("Recovered autosave", $"{snapshot.CreatedUtc.ToLocalTime():g} • {snapshot.FileCount} files"),
						("Last saved place", "Original project on disk"),
					],
					"Recover copy",
					"Discard",
					"Open last saved",
					"Opening recovery does not overwrite the original file."
				);
				if (choice == 0 || World.Current != null)
					return;
				if (choice == 1)
					target = await ProjectSnapshotManager.RecoverCopyAsync(snapshot, target);
			}
			else if (!await CreatorService.Interface.PromptConfirmation(
				$"Reopen {projectName} where you left off?",
				"Resume your last Creator session",
				confirmText: "Reopen",
				cancelText: "Not now"
			) || World.Current != null)
				return;

			if (!string.IsNullOrWhiteSpace(recent.Value.LastWorldPath))
			{
				string world = Path.GetFullPath(
					ProjectSnapshotManager.ResolveInside(target, recent.Value.LastWorldPath)
				);
				if (File.Exists(world))
					target = world;
			}
			await CreatorService.Singleton.CreateNewSession(target);
		}
		catch (Exception ex)
		{
			BV.PrintWarn($"Could not resume the previous Creator session: {ex.Message}");
		}
	}

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		if (Visible && !NewProjectWizard.Singleton.Visible && World.Current != null && @event.IsActionPressed("ui_cancel"))
		{
			Close();
			GetViewport().SetInputAsHandled();
		}
	}

	public override void _ExitTree()
	{
		Resized -= UpdateResponsiveLayout;
		base._ExitTree();
	}

	private Button _templatesButton = null!;

	private void UpdateResponsiveLayout()
	{
		Vector2 viewport = Size;
		bool narrow = viewport.X < 850;
		GetNode<Control>("Page/Body/Sidebar").CustomMinimumSize = new(narrow ? 190 : 244, 0);
		var margin = GetNode<MarginContainer>("Page/Body/Main/MainMargin");
		margin.AddThemeConstantOverride("margin_left", narrow ? 14 : 36);
		margin.AddThemeConstantOverride("margin_right", narrow ? 14 : 36);
		_homePage.GetNode<Control>("Templates").Visible =
			_activePage == _templatesButton || (_activePage == _homeButton && viewport.Y >= 580 && viewport.X >= 600);

		bool home = _activePage == _homeButton;
		var panel = _homePage.GetNode<Control>("WorldPanel");
		panel.SizeFlagsVertical = home ? SizeFlags.Fill : SizeFlags.ExpandFill;
		panel.CustomMinimumSize = new(0, home ? Mathf.Min(223, Mathf.Max(100, viewport.Y - 375)) : 0);
		_homePage.GetNode<Control>("Info").Visible = home && viewport.Y >= 770;
		_homePage.GetNode<Control>("InfoGap").Visible = home && viewport.Y >= 770;
		var cards = _homePage.GetNode<HFlowContainer>("Templates/Cards");
		int columns = Mathf.Clamp((int)((viewport.X - (narrow ? 218 : 316) + 16) / 266), 1, 4);
		float width = Mathf.Floor((viewport.X - (narrow ? 218 : 316) + 16) / columns) - 16;
		foreach (Control card in cards.GetChildren())
			card.CustomMinimumSize = new(width, 146);
	}

	private void BuildTemplates()
	{
		var cards = _homePage.GetNode<HFlowContainer>("Templates/Cards");
		foreach (string path in TemplatePlaceCard.Templates())
		{
			var card = Globals.CreateInstanceFromScene<TemplatePlaceCard>(
				NewProjectWizard.TemplatesCardPath
			);
			card.Configure(path, true);
			card.ToggleMode = false;

			card.Pressed += () => OpenWizard(path);
			cards.AddChild(card);
		}
	}

	private static void OpenExternalUrl(string url)
	{
		Error error = OS.ShellOpen(url);
		if (error != Error.Ok)
		{
			GD.PushError($"Could not open URL '{url}': {error}");
		}
	}

	private void OnHome() => ShowLocal(_homeButton);

	private void ShowLocal(Button page)
	{
		SetPage(page);
		bool templates = page == _templatesButton;
		bool home = page == _homeButton;
		_homePage.GetNode<Control>("WorldPanel").Visible = !templates;
		_homePage.GetNode<Label>("Heading").Text = home ? "Home" : page.Text;
		_homePage.GetNode<Control>("RecentHeader").Visible = home;
		_homePage.GetNode<Control>("Footer").Visible = !home && !templates;
		_homePage.GetNode<Control>("Columns").Visible = !home && !templates;
		_homePage.GetNode<Control>("Gap").CustomMinimumSize = new(0, home ? 13 : 21);
		_homePage.GetNode<Label>("Hint").Text = templates ? "Choose a starting point for a new place." : home ? "Continue working on your places." : "Browse projects on this computer.";
		_homePage.GetNode<Control>("Filters").Visible = !home && !templates;
		if (!templates) _localList.ShowProjects(home, page == _localButton);
		_recentWorldsScroll.ScrollVertical = 0;
		UpdateResponsiveLayout();
	}

	private void OnCloud()
	{
		SetPage(_cloudButton);
		if (CreatorSettingsService.Instance.Get<bool>(
			CreatorSettingKeys.Creator.RefreshCloudProjectsOnOpen
		))
			_cloudList.Reload();
	}

	private void SetPage(Button page)
	{
		_activePage = page;
		_homePage.Visible = page != _cloudButton;
		_cloudPage.Visible = page == _cloudButton;
		foreach (Button button in new[] { _homeButton, _cloudButton, _localButton, _recentsButton, _templatesButton })
		{
			button.ToggleMode = true;
			button.SetPressedNoSignal(button == page);
		}
	}

	private void OnTutorial()
	{
		Close();
		IntroductionWizard.Singleton.Open();
	}

	private void OnNew() => OpenWizard("");

	private void OpenWizard(string template)
	{
		NewProjectWizard.Singleton.ReturnToSplash = true;
		NewProjectWizard.Singleton.ZIndex = ZIndex + 1;
		NewProjectWizard.Singleton.Open(template);
	}

	public void Open()
	{
		_closeButton.Visible = World.Current != null;
		_closeButton.Text = World.Current != null ? "Close" : "";
		_closeButton.TooltipText = World.Current != null ? "Return to the open world (Esc)" : "";
		if (Visible)
			return;
		Visible = true;
		OnHome();
		_localList.Reload();
		_newButton.GrabFocus();
	}

	public void OpenCloud()
	{
		Open();
		OnCloud();
	}

	public void Close()
	{
		Visible = false;
	}
}
