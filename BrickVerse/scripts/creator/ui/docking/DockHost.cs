// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;
using System.Linq;
using BrickVerse.Creator.UI.Layout;
using Godot;

namespace BrickVerse.Creator.UI.Docking;

/// <summary>
/// A dock zone. Every panel has a ID and may be owned by exactly one host.
/// </summary>
public sealed partial class DockHost : VBoxContainer
{
	private const string InternalNodeMetadata = "dock_internal";

	/// Id used for save/restore and as a drag-and-drop target key.
	[Export]
	public string HostId = "";

	public IReadOnlyList<DockPanel> Panels => _panels;
	public int ActiveIndex { get; private set; } = -1;
	public DockPanel? ActivePanel =>
		ActiveIndex >= 0 && ActiveIndex < _panels.Count ? _panels[ActiveIndex] : null;

	private readonly List<DockPanel> _panels = [];
	private DockTabBar _tabBar = null!;
	private PanelContainer _body = null!;
	private bool _syncingTabSelection;
	private bool _minimized;
	private bool IsBottom => HostId.StartsWith("bottom.", System.StringComparison.Ordinal);
	private float _expandedSplitHeight;

	public override void _Ready()
	{
		_tabBar = GetNode<DockTabBar>("Bar/TabBar");
		_body = GetNode<PanelContainer>("Body");

		_tabBar.Host = this;
		_tabBar.TabCloseDisplayPolicy = TabBar.CloseButtonDisplayPolicy.ShowNever;
		_tabBar.DragToRearrangeEnabled = false;
		_tabBar.AddThemeConstantOverride("icon_max_width", 16);
		_tabBar.AddThemeFontSizeOverride("font_size", IsBottom ? 12 : 13);
		AddThemeConstantOverride("separation", 0);
		if (IsBottom)
		{
			foreach (var state in new[] { "tab_selected", "tab_unselected", "tab_hovered" })
			{
				var style = (StyleBox)_tabBar.GetThemeStylebox(state).Duplicate();
				style.ContentMarginRight = 39;
				_tabBar.AddThemeStyleboxOverride(state, style);
			}
		}
		else
		{
			_tabBar.AddThemeFontOverride("font", GetThemeFont("font", "CreatorDockHeaderLabel"));
			_tabBar.AddThemeStyleboxOverride("tab_selected", new StyleBoxEmpty { ContentMarginLeft = 12, ContentMarginRight = 12 });
		}
		_tabBar.CustomMinimumSize = new(0, 34);
		_tabBar.TabSelected += OnTabSelected;
		_tabBar.GuiInput += input =>
		{
			if (input is InputEventMouseButton { Pressed: true, DoubleClick: true, ButtonIndex: MouseButton.Left } mouse
				&& _tabBar.GetTabIdxAtPoint(mouse.Position) >= 0)
			{
				_tabBar.AcceptEvent();
				ToggleMinimized();
			}
		};
		_tabBar.TabClosePressed += OnTabClosePressed;
		var bar = GetNode<HBoxContainer>("Bar");
		bar.AddThemeConstantOverride("separation", 0);
		var menu = new MenuButton
		{
			Name = "DockOptions", TooltipText = "Dock options",
			Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/ellipsis.svg"),
			ThemeTypeVariation = "CreatorIconButton", CustomMinimumSize = new(24, 24),
			IconAlignment = HorizontalAlignment.Center,
		};
		if (HostId.StartsWith("right.", System.StringComparison.Ordinal))
		{
			var insert = new Button
			{
				Name = "InsertObject", Visible = false, TooltipText = "Insert object",
				ThemeTypeVariation = "CreatorIconButton", CustomMinimumSize = new(24, 24),
				IconAlignment = HorizontalAlignment.Center,
				Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/plus.svg"),
			};
			insert.Pressed += () => BrickVerse.Datamodel.Creator.CreatorService.Interface.OpenInsertMenu();
			bar.AddChild(insert);
		}
		bar.AddChild(menu);
		PopupMenu options = menu.GetPopup();
		menu.AboutToPopup += () =>
		{
			options.Clear();
			for (int i = 0; i < _panels.Count; i++)
				if (DockManager.IsPanelVisible(_panels[i].Id))
					options.AddItem(_panels[i].Title, i);
			options.AddSeparator();
			options.AddItem(_minimized ? "Restore" : "Collapse", _panels.Count);
			options.AddItem("Open in separate window", _panels.Count + 1);
		};
		options.IdPressed += id =>
		{
			if (id < _panels.Count)
				ActivatePanel(_panels[(int)id].Id);
			else if (id == _panels.Count)
				ToggleMinimized();
			else if (ActivePanel != null)
				DockManager.PopOutPanel(ActivePanel.Id);
		};
		var close = new Button
		{
			Name = "CloseDock", TooltipText = IsBottom ? "Collapse or restore" : "Close panel",
			ThemeTypeVariation = "CreatorIconButton", CustomMinimumSize = new(24, 24),
			IconAlignment = HorizontalAlignment.Center,
			Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/" + (IsBottom ? "chevron-down" : "x") + ".svg"),
		};
		close.Pressed += () =>
		{
			if (IsBottom)
				ToggleMinimized();
			else
				OnTabClosePressed(ActiveIndex);
		};
		bar.AddChild(close);

		if (HostId == "bottom.single")
		{
			foreach (var (name, icon, index) in new[] { ("Problems", "triangle-alert", 1), ("Debugger", "code-xml", 2) })
			{
				var panel = new DiagnosticPanel { Name = name };
				panel.SetMeta("_dock_icon", GD.Load<Texture2D>($"res://assets/textures/creator/lucide/{icon}.svg"));
				_body.AddChild(panel);
				_body.MoveChild(panel, index);
			}
		}
		foreach (Node child in _body.GetChildren())
		{
			if (IsDockableChild(child) && child is Control control)
			{
				string id = control.HasMeta("_dock_id")
					? control.GetMeta("_dock_id").AsString()
					: control.Name;
				string title = control.HasMeta("_tab_name")
					? control.GetMeta("_tab_name").AsString()
					: control.Name;
				Texture2D? icon = control.HasMeta("_dock_icon")
					? control.GetMeta("_dock_icon").AsGodotObject() as Texture2D
					: null;
				AddPanel(new DockPanel(id, title, control, icon), suppressSave: true);
			}
		}
		if (_panels.Count > 0)
			ActivateIndex(0);

		DockManager.RegisterHost(this);
	}

	private static bool IsDockableChild(Node child)
	{
		return child is Control && !child.HasMeta(InternalNodeMetadata);
	}

	private void OnTabSelected(long idx)
	{
		if (!_syncingTabSelection && idx >= 0 && idx != ActiveIndex)
		{
			ActivateIndex((int)idx);
			if (IsNodeReady())
				DockManager.SaveLayout();
		}
	}

	public override void _ExitTree() => DockManager.UnregisterHost(this);

	public bool ContainsPanelId(string panelId) => _panels.Any(panel => panel.Id == panelId);

	public int GetDropIndex(Vector2 globalPosition)
	{
		if (!_tabBar.GetGlobalRect().HasPoint(globalPosition))
			return _panels.Count;

		int index = _tabBar.GetTabIdxAtPoint(globalPosition - _tabBar.GetGlobalRect().Position);
		return index < 0 ? _panels.Count : index;
	}

	private void OnTabClosePressed(long idx)
	{
		if (idx >= 0 && idx < _panels.Count)
			DockManager.ClosePanel(_panels[(int)idx].Id);
	}

	public bool ActivatePanel(string panelId)
	{
		int index = _panels.FindIndex(panel => panel.Id == panelId);
		if (index < 0)
			return false;
		RevealRegion();
		if (_minimized)
			ToggleMinimized();
		ActivateIndex(index);
		return true;
	}

	private void RevealRegion()
	{
		FindCollapsiblePanel()?.SetCollapsed(false);
	}

	public void RestoreHeader()
	{
		_minimized = false;
		_body.Show();
		QueueRedraw();
	}

	internal void CollapseFromRail()
	{
		if (IsBottom || FindCollapsiblePanel() is not { } side)
		{
			if (!_minimized)
				ToggleMinimized();
		}
		else
			side.SetCollapsed(true);
	}

	private void ToggleMinimized()
	{
		VSplitContainer? split = GetParent() as VSplitContainer;
		if (!_minimized && split != null && Size.Y > 0)
			_expandedSplitHeight = Size.Y;

		_minimized = !_minimized;
		_body.Visible = !_minimized;
		DockRegion? region = FindDockRegion();
		if (region is { IsSplit: true } && split != null)
		{
			CustomMinimumSize = new Vector2(CustomMinimumSize.X, 0);
			Callable
				.From(() =>
					ResizeInSplit(
						_minimized
							? GetNode<Control>("Bar").GetCombinedMinimumSize().Y
							: Mathf.Max(_expandedSplitHeight, 80)
					)
				)
				.CallDeferred();
		}
		else
			FindCollapsiblePanel()?.SetCompact(_minimized);
		QueueRedraw();
	}

	private void ResizeInSplit(float targetHeight)
	{
		if (GetParent() is not VSplitContainer split || !IsInsideTree())
			return;

		float delta = targetHeight - Size.Y;
		if (Mathf.Abs(delta) < 1)
			return;

		int childIndex = GetIndex();
		int boundaryIndex = childIndex == 0 ? 0 : childIndex - 1;
		int[] offsets = split.SplitOffsets;
		if (boundaryIndex < 0 || boundaryIndex >= offsets.Length)
			return;

		offsets[boundaryIndex] +=
			childIndex == 0 ? Mathf.RoundToInt(delta) : -Mathf.RoundToInt(delta);
		split.SplitOffsets = offsets;
		split.QueueSort();
	}

	private DockRegion? FindDockRegion()
	{
		Node? current = this;
		while (current != null)
		{
			if (current is DockRegion region)
				return region;
			current = current.GetParent();
		}
		return null;
	}

	private CollapsiblePanel? FindCollapsiblePanel()
	{
		Node? current = this;
		while (current != null)
		{
			if (current is CollapsiblePanel collapsible)
				return collapsible;
			current = current.GetParent();
		}
		return null;
	}

	public void SetPanelVisible(string panelId, bool visible)
	{
		int index = _panels.FindIndex(panel => panel.Id == panelId);
		if (index < 0)
			return;

		_tabBar.SetTabHidden(index, !visible || (!IsBottom && ActiveIndex != index));
		if (!visible && ActiveIndex == index)
		{
			int replacement = _panels.FindIndex(panel => panel.Id != panelId && DockManager.IsPanelVisible(panel.Id));
			if (replacement >= 0)
				ActivateIndex(replacement);
		}
	}

	public bool SetPanelIcon(string panelId, Texture2D icon)
	{
		int index = _panels.FindIndex(panel => panel.Id == panelId);
		if (index < 0)
			return false;
		_panels[index].Icon = icon;
		if (IsBottom)
			_tabBar.SetTabIcon(index, icon);
		return true;
	}

	/// <summary>
	/// Adds a valid panel to this host. The manager rejects conflicting IDs,
	/// and any stale ownership in another host is removed before reparenting.
	/// </summary>
	public bool AddPanel(DockPanel requestedPanel, int index = -1, bool suppressSave = false)
	{
		if (!DockManager.TryRegisterPanel(requestedPanel, out DockPanel panel))
		{
			requestedPanel.Content.GetParent()?.RemoveChild(requestedPanel.Content);
			requestedPanel.Content.QueueFree();
			return false;
		}

		DockManager.RemovePanelFromOtherHosts(panel.Id, this);
		DockManager.RegisterDefaultHost(panel.Id, HostId);
		if (ContainsPanelId(panel.Id))
			return false;

		if (panel.Content.GetParent() != _body)
		{
			if (panel.Content.GetParent() != null)
				panel.Content.Reparent(_body);
			else
				_body.AddChild(panel.Content);
		}

		if (index < 0 || index > _panels.Count)
			index = _panels.Count;
		_panels.Insert(index, panel);

		_tabBar.AddTab(panel.Title, !IsBottom ? null : panel.Id == "Output"
			? GD.Load<Texture2D>("res://assets/textures/creator/lucide/terminal.svg") : panel.Icon);
		int addedAt = _tabBar.TabCount - 1;
		bool panelVisible = DockManager.IsPanelVisible(panel.Id);
		_tabBar.SetTabHidden(addedAt, !panelVisible);
		if (addedAt != index)
			_tabBar.MoveTab(addedAt, index);

		if (panelVisible)
			ActivateIndex(index);
		else
			panel.Content.Visible = false;
		if (!suppressSave)
			DockManager.SaveLayout();
		return true;
	}

	public DockPanel? RemovePanel(DockPanel panel)
	{
		int idx = _panels.FindIndex(existing => existing.Id == panel.Id);
		if (idx < 0)
			return null;

		DockPanel canonical = _panels[idx];
		if (canonical.Content is DebugConsole console)
			console.Actions.Reparent(console.GetNode("VBoxContainer/SearchBar"), false);
		canonical.Content.Hide();
		_panels.RemoveAt(idx);
		_syncingTabSelection = true;
		_tabBar.RemoveTab(idx);
		_syncingTabSelection = false;
		ActiveIndex = _panels.Count == 0 ? -1 : Mathf.Clamp(idx, 0, _panels.Count - 1);
		if (ActiveIndex >= 0 && !DockManager.IsPanelVisible(_panels[ActiveIndex].Id))
			ActiveIndex = _panels.FindIndex(candidate => DockManager.IsPanelVisible(candidate.Id));
		if (ActiveIndex >= 0)
			ActivateIndex(ActiveIndex);

		return canonical;
	}

	public void Reorder(DockPanel panel, int newIndex, bool suppressSave = false)
	{
		int oldIndex = _panels.FindIndex(existing => existing.Id == panel.Id);
		if (oldIndex < 0)
			return;

		newIndex = Mathf.Clamp(newIndex, 0, _panels.Count - 1);
		if (oldIndex == newIndex)
			return;

		DockPanel canonical = _panels[oldIndex];
		_panels.RemoveAt(oldIndex);
		_panels.Insert(newIndex, canonical);
		_tabBar.MoveTab(oldIndex, newIndex);
		ActivateIndex(newIndex);
		if (!suppressSave)
			DockManager.SaveLayout();
	}

	public void ActivateIndex(int idx)
	{
		if (idx < 0 || idx >= _panels.Count)
			return;

		ActiveIndex = idx;
		if (IsBottom && ActivePanel?.Content is DebugConsole console)
		{
			var bar = GetNode<HBoxContainer>("Bar");
			if (console.Actions.GetParent() != bar)
			{
				console.Actions.Reparent(bar, false);
				bar.MoveChild(console.Actions, 1);
			}
		}
		if (GetNodeOrNull<Control>("Bar/OutputActions") is { } actions)
			actions.Visible = ActivePanel?.Content is DebugConsole;
		if (GetNodeOrNull<Button>("Bar/InsertObject") is { } insert)
			insert.Visible = ActivePanel?.Id == "Explorer";
		for (int i = 0; i < _panels.Count; i++)
			_panels[i].Content.Visible = i == idx;

		_syncingTabSelection = true;
		try
		{
			_tabBar.SetTabHidden(idx, false);
			_tabBar.CurrentTab = idx;
			if (!IsBottom)
				for (int i = 0; i < _panels.Count; i++)
					_tabBar.SetTabHidden(i, i != idx);
		}
		finally
		{
			_syncingTabSelection = false;
		}
		DockManager.NotifyPanelStateChanged();
	}

	public override void _Draw()
	{
		Control bar = GetNode<Control>("Bar");
		DrawRect(new Rect2(Vector2.Zero, new Vector2(Size.X, bar.Size.Y)), new Color("151619"));
	}
}
