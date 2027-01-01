// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BrickVerse.Creator.Managers;
using BrickVerse.Creator.Utils;
using BrickVerse.Schemas.API;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.UI.Splashes.Components;

public partial class RecentPlaceList : Control
{
	private const string CardPath = "res://scenes/creator/splash/components/recent_place_card.tscn";

	private sealed record CloudProject(
		CreatorPlaceItem World,
		string Owner,
		ProjectManager.RecentData Local,
		bool Downloaded
	);

	[Export]
	private bool _cloudOnly;

	[Export]
	private Control _loader = null!;

	[Export]
	private Control _noProjectsView = null!;

	[Export]
	private Label _summaryLabel = null!;

	[Export]
	private Button _refreshButton = null!;

	[Export]
	private LineEdit? _searchInput;

	[Export]
	private OptionButton? _ownerFilter;

	[Export]
	private OptionButton? _statusFilter;

	[Export]
	private OptionButton? _sortFilter;

	[Export]
	private Label? _emptyTitle;

	[Export]
	private Label? _emptyHint;
	private readonly List<CloudProject> _cloudProjects = [];
	private readonly Dictionary<string, RecentPlaceCard> _cards = [];
	private readonly HashSet<string> _recentPaths = [];
	private bool _loading;
	private Button _open = null!;
	private HBoxContainer _columns = null!;
	private RecentPlaceCard? _selected;
	private OptionButton? _folders;
	private bool _reloadPending;
	private bool _home = true;
	private bool _browseLocal;
	private ProjectManager.RecentData[] _recents = [];
	private ProjectManager.RecentData[] _localProjects = [];

	public override void _Ready()
	{
		CreatorAPI.UserAuthenticated += OnUserAuthenticated;
		CreatorAPI.AuthenticationCleared += Reload;
		_refreshButton.Pressed += Reload;
		_open = _summaryLabel.GetNode<Button>("../Open");
		_open.Pressed += () => _selected?.OpenProject();
		_columns = _summaryLabel.GetNode<HBoxContainer>("../../Columns");
		var background = new ColorRect { Color = new("202125"), MouseFilter = MouseFilterEnum.Ignore };
		_columns.AddChild(background, false, InternalMode.Back);
		background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
		background.ShowBehindParent = true;
		foreach (string title in new[] { "Name", "Location / owner", "Modified", "Status" })
			_columns.AddChild(RecentPlaceCard.CreateColumn(title, _columns.GetChildCount()));

		if (!_cloudOnly)
		{
			_folders = _refreshButton.GetNode<OptionButton>("../Folder");
			_folders.ItemSelected += _ => RenderLocalProjects();
			_refreshButton.GetNode<Button>("../AddFolder").Pressed += AddFolder;
		}
		Resized += ResizeCards;
		if (_searchInput != null)
			_searchInput.TextChanged += _ => RenderProjects();
		if (_ownerFilter != null)
			_ownerFilter.ItemSelected += _ => RenderProjects();
		if (_statusFilter != null)
			_statusFilter.ItemSelected += _ => RenderProjects();
		if (_sortFilter != null)
			_sortFilter.ItemSelected += _ => RenderProjects();
		_ = LoadList();
	}

	public override void _ExitTree()
	{
		CreatorAPI.UserAuthenticated -= OnUserAuthenticated;
		CreatorAPI.AuthenticationCleared -= Reload;
	}

	private void OnUserAuthenticated(OpenIdUserInfoResponse _) => Reload();

	public void Reload()
	{
		if (_loading)
			_reloadPending = true;
		else
			_ = LoadList();
	}

	private void ClearCards()
	{
		SelectCard(null);
		_cards.Clear();
		foreach (Node item in GetChildren())
		{
			RemoveChild(item);
			item.QueueFree();
		}
	}

	public async Task LoadList()
	{
		if (_loading)
			return;
		_loading = true;
		_loader.Visible = true;
		_noProjectsView.Hide();
		_refreshButton.Disabled = true;
		ClearCards();
		try
		{
			ProjectManager.RecentData[] recents = await ProjectManager.GetRecents(refreshRemote: false);
			_recents = recents;
			_recentPaths.Clear();
			foreach (var recent in recents)
				_recentPaths.Add(recent.FolderPath);
			if (_cloudOnly)
				await LoadCloudProjects(recents);
			else
			{
				_localProjects = await ProjectManager.GetLocalProjects(recents);
				ConfigureFolders();
				RenderLocalProjects();
			}
		}
		catch (Exception ex)
		{
			BV.PrintWarn($"Could not load Creator projects: {ex.Message}");
			_summaryLabel.Text = "Projects unavailable · Select refresh to retry";
			_noProjectsView.Visible = true;
			SetEmptyCopy(
				"Projects unavailable",
				"Check your connection and select Refresh to try again."
			);
		}
		finally
		{
			_loader.Visible = false;
			_refreshButton.Disabled = false;
			_loading = false;
			if (_reloadPending)
			{
				_reloadPending = false;
				Reload();
			}
		}
	}

	public void ShowProjects(bool home, bool browseLocal)
	{
		_home = home;
		if (_folders != null)
		{
			_folders.Visible = browseLocal;
			_folders.Select(0);
			_refreshButton.GetNode<Button>("../AddFolder").Visible = browseLocal;
			_refreshButton.Visible = !browseLocal;
		}
		_browseLocal = browseLocal;
		if (_searchInput != null)
			_searchInput.Text = "";
		RenderLocalProjects();
	}

	private void RenderProjects()
	{
		if (_cloudOnly)
			RenderCloudProjects();
		else
			RenderLocalProjects();
	}

	private void RenderLocalProjects()
	{
		HideCards();
		var source = _browseLocal ? _localProjects : _recents;
		string query = _searchInput?.Text.Trim() ?? "";
		IEnumerable<ProjectManager.RecentData> filtered = source;
		if (query.Length > 0)
			filtered = filtered.Where(x =>
				(x.PlaceName ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)
				|| x.FolderPath.Contains(query, StringComparison.OrdinalIgnoreCase)
			);
		if (_browseLocal && _folders is { Selected: > 0 })
		{
			string folder = _folders.GetItemTooltip(_folders.Selected);
			filtered = filtered.Where(x => System.IO.Path.GetDirectoryName(x.FolderPath) == folder);
		}
		if (!_home && _sortFilter?.Selected == 1)
			filtered = filtered.OrderBy(x => x.PlaceName, StringComparer.OrdinalIgnoreCase);
		if (_home)
			filtered = filtered.Take(4);
		var visible = filtered.ToArray();
		foreach (var recent in visible)
			AddCard(recent);
		ResizeCards();
		if ((_cloudOnly || !_home) && visible.Length > 0)
			SelectCard(GetChildren().OfType<RecentPlaceCard>().First(x => x.Visible));
		_noProjectsView.Visible = visible.Length == 0;
		_summaryLabel.Text = $"{visible.Length} places" + (_selected == null ? "" : "  •  1 selected");
		SetEmptyCopy(
			query.Length > 0 ? "No matching places" : "No places yet",
			query.Length > 0 ? "Try another search." : "Create a place or open one from disk."
		);
	}

	private async Task LoadCloudProjects(ProjectManager.RecentData[] recents)
	{
		_cloudProjects.Clear();
		if (!CreatorAPI.IsUserAuthenticated)
		{
			ConfigureOwnerFilter([]);
			_summaryLabel.Text = "Sign in to browse cloud projects";
			_noProjectsView.Visible = true;
			SetEmptyCopy(
				"Sign in to BrickVerse Cloud",
				"Sign in above to access worlds you own and guild worlds you can edit."
			);
			return;
		}
		Dictionary<long, ProjectManager.RecentData> localWorlds = recents
			.Where(x => x.WorldId is > 0)
			.GroupBy(x => x.WorldId!.Value)
			.ToDictionary(x => x.Key, x => x.First());
		string account = CreatorAPI.UserID;
		var projects = await CreatorAPI.GetEditableProjects();
		if (!CreatorAPI.IsUserAuthenticated || account != CreatorAPI.UserID)
			return;
		foreach (CreatorPlaceItem world in projects)
		{
			long id = world.WorldId ?? world.Id;
			if (id <= 0)
				continue;
			localWorlds.TryGetValue(id, out ProjectManager.RecentData local);
			_cloudProjects.Add(
				new(world, world.Owner ?? "You", local, !string.IsNullOrWhiteSpace(local.FolderPath))
			);
		}
		ConfigureOwnerFilter(_cloudProjects.Select(x => x.Owner));
		if (_statusFilter != null)
		{
			bool hasStatus = _cloudProjects.Any(x => x.World.Status != null);
			for (int i = 3; i < _statusFilter.ItemCount; i++)
				_statusFilter.SetItemDisabled(i, !hasStatus);
			if (!hasStatus && _statusFilter.Selected >= 3)
				_statusFilter.Select(0);
		}
		RenderCloudProjects();
	}

	private void RenderCloudProjects()
	{
		if (!_cloudOnly || !CreatorAPI.IsUserAuthenticated)
			return;
		HideCards();
		IEnumerable<CloudProject> filtered = _cloudProjects;
		string query = _searchInput?.Text.Trim() ?? "";
		if (query.Length > 0)
			filtered = filtered.Where(x =>
				(x.World.Name ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)
				|| (x.World.Description ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)
				|| x.Owner.Contains(query, StringComparison.OrdinalIgnoreCase)
			);
		if (_ownerFilter is { Selected: > 0 })
		{
			string owner = _ownerFilter.GetItemText(_ownerFilter.Selected);
			filtered = filtered.Where(x => x.Owner == owner);
		}
		if (_statusFilter?.Selected == 1)
			filtered = filtered.Where(x => x.Downloaded);
		if (_statusFilter?.Selected == 2)
			filtered = filtered.Where(x => !x.Downloaded);
		if (_statusFilter is { Selected: >= 3 })
		{
			string status = _statusFilter.GetItemText(_statusFilter.Selected);
			filtered = filtered.Where(x => x.World.Status == status);
		}
		filtered = _sortFilter?.Selected switch
		{
			1 => filtered.OrderBy(x => x.World.Name, StringComparer.OrdinalIgnoreCase),
			2 => filtered.OrderByDescending(x => x.World.CreatedAt),
			_ => filtered.OrderByDescending(x => x.World.UpdatedAt ?? x.World.CreatedAt),
		};
		CloudProject[] visible = filtered.ToArray();
		foreach (CloudProject project in visible)
			AddCard(project.Local, project.World, project.Owner, project.Downloaded);
		ResizeCards();
		if ((_cloudOnly || !_home) && visible.Length > 0)
			SelectCard(GetChildren().OfType<RecentPlaceCard>().First(x => x.Visible));
		_noProjectsView.Visible = visible.Length == 0;
		_summaryLabel.Text = $"{visible.Length} places" + (_selected == null ? "" : "  •  1 selected");
		SetEmptyCopy(
			_cloudProjects.Count == 0 ? "No cloud projects" : "No matching projects",
			_cloudProjects.Count == 0
				? "Published and unpublished editable worlds will appear here."
				: "Try changing your search or filters."
		);
	}

	private void ConfigureOwnerFilter(IEnumerable<string> owners)
	{
		if (_ownerFilter == null)
			return;
		string selected =
			_ownerFilter.Selected >= 0
				? _ownerFilter.GetItemText(_ownerFilter.Selected)
				: "All owners";
		_ownerFilter.Clear();
		_ownerFilter.AddItem("All owners");
		foreach (string owner in owners.Distinct().OrderBy(x => x == "You" ? "" : x))
			_ownerFilter.AddItem(owner);
		for (int i = 0; i < _ownerFilter.ItemCount; i++)
			if (_ownerFilter.GetItemText(i) == selected)
				_ownerFilter.Select(i);
	}

	private void SetEmptyCopy(string title, string hint)
	{
		if (_emptyTitle != null)
			_emptyTitle.Text = title;
		if (_emptyHint != null)
			_emptyHint.Text = hint;
	}

	private void ConfigureFolders()
	{
		if (_folders == null)
			return;
		_folders.Clear();
		_folders.AddItem("All folders");
		foreach (string folder in _localProjects.Select(x => System.IO.Path.GetDirectoryName(x.FolderPath))
			.OfType<string>().Distinct().OrderBy(x => x))
		{
			_folders.AddItem(System.IO.Path.GetFileName(folder));
			_folders.SetItemTooltip(_folders.ItemCount - 1, folder);
		}
		_folders.Select(0);
	}

	private void AddFolder()
	{
		Datamodel.Creator.CreatorService.Interface.PromptFileSelect(
			new()
			{
				Title = "Add folder",
				DialogMode = DisplayServer.FileDialogMode.OpenDir,
			},
			paths =>
			{
				if (paths.Length == 0)
					return;
				ProjectManager.AddProjectFolder(paths[0]);
				Reload();
			}
		);
	}

	public void SelectCard(RecentPlaceCard? card)
	{
		_selected?.SetPressedNoSignal(false);
		_selected = card;
		_selected?.SetPressedNoSignal(true);
		_open.Disabled = card == null;
	}

	private void HideCards()
	{
		SelectCard(null);
		foreach (RecentPlaceCard card in _cards.Values)
			card.Hide();
	}

	private void ResizeCards()
	{
		float width = Size.X;
		bool rows = _cloudOnly || !_home;
		if (_columns == null || _columns.GetChildCount() < 4)
			return;
		_columns.GetChild<Control>(1).Visible = width >= 690;
		_columns.GetChild<Control>(2).Visible = width >= 500;
		int columns = Mathf.Clamp((int)((width + 16) / 266), 1, 4);
		float cardWidth = Mathf.Floor((width + 16) / columns) - 16;
		foreach (RecentPlaceCard card in _cards.Values)
		{
			card.SetRowMode(rows, width);
			card.CustomMinimumSize = rows ? new(width, 64) : new(Mathf.Max(160, cardWidth), 223);
		}
	}

	private void AddCard(
		ProjectManager.RecentData recent,
		CreatorPlaceItem? cloud = null,
		string owner = "",
		bool downloaded = false
	)
	{
		string key = cloud.HasValue ? $"cloud:{cloud.Value.Id}" : recent.FolderPath;
		if (_cards.TryGetValue(key, out var existing))
		{
			existing.Show();
			MoveChild(existing, -1);
			return;
		}
		RecentPlaceCard card = Globals.CreateInstanceFromScene<RecentPlaceCard>(CardPath);
		card.Data = recent;
		card.CloudWorld = cloud;
		card.CloudOwner = owner;
		card.IsDownloaded = downloaded;
		card.ListUI = this;
		card.IsRecent = _recentPaths.Contains(recent.FolderPath);
		_cards.Add(key, card);
		AddChild(card);
	}
}
