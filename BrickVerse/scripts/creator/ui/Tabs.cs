// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BrickVerse.Creator.Settings;
using BrickVerse.Creator.UI.Popups;
using BrickVerse.Creator.UI.Splashes;
using BrickVerse.Creator.UI.TextEditor;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Datamodel.Services;
using BrickVerse.Formats;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.UI;

public sealed partial class Tabs : Control
{
	public event Action<Control?>? CurrentControlChanged;
	private Control? _currentControl;

	[Export]
	public Control? CurrentControl
	{
		get => _currentControl;
		private set
		{
			if (_currentControl == value)
				return;
			_currentControl?.Visible = false;

			_currentControl = value;
			if (value == null)
			{
				CurrentControlChanged?.Invoke(null);
				return;
			}

			if (!_controlToIdx.TryGetValue(value, out var idx))
			{
				_tabsContainer.AddChild(value, true);

				idx = _tabBar.TabCount - 1;
				_orderedControls.Add(value);
				_controlToIdx[value] = idx;
			}
			value.Visible = true;
			_surpressTabChanged = true;
			_tabBar.CurrentTab = idx;
			_surpressTabChanged = false;
			UpdateTabBar();

			if (value is WorldContainer gameContainer)
			{
				World.Current = gameContainer.World;
				// Gizmos and free-look only receive input while their SubViewport owns
				// focus. Returning from a document tab must restore that focus.
				Callable.From(gameContainer.GrabFocus).CallDeferred();
			}
			if (
				value is TextEditorContainer tec
				&& World.Current != null
				&& World.Current.LinkedSession != tec.TargetSession
			)
			{
				World.Current = tec.TargetSession.OpenedWorlds[0];
			}
			if (value is TextEditorContainer)
			{
				// Terrain editing consumes viewport input while its bottom dock is open.
				// Return to Output before the code editor takes focus so the terrain
				// brush cannot continue handling clicks or keyboard shortcuts behind it.
				Docking.DockManager.OpenPanel("Output");
			}
			RefreshCreatorPresence();
			CurrentControlChanged?.Invoke(value);
		}
	}

	private bool _surpressTabChanged;

	private int _selectedIdx;

	private readonly List<Control> _orderedControls = [];
	private readonly Dictionary<Control, int> _controlToIdx = [];
	private readonly Dictionary<string, Control> _openedFiles = [];

	private Control _tabsClip = null!;
	private Button _newDocument = null!;
	private TabBar _tabBar = null!;
	private PanelContainer _tabsContainer = null!;
	private int _tabContextIndex = -1;
	private bool _closePlacePending;

	private Button _leftButton = null!,
		_rightButton = null!;
	private bool _scrollLeft,
		_scrollRight;
	private int _maxScroll;

	private const int _scrollSidePadding = 0;
	internal const int TabActionClose = 1;
	internal const int TabActionCloseOthers = 2;
	internal const int TabActionCloseRight = 3;
	internal const int TabActionCloseAll = 4;

	internal int OpenTabCount => _orderedControls.Count;

	public static Tabs Singleton { get; private set; } = null!;
	public WorldContainer? CurrentWorldContainer => CurrentControl as WorldContainer;

	public void FocusWorld(World world)
	{
		WorldContainer? container = _orderedControls
			.OfType<WorldContainer>()
			.FirstOrDefault(item => item.World == world);
		if (container != null)
			CurrentControl = container;
	}

	public Tabs()
	{
		Singleton = this;
	}

	public override void _Ready()
	{
		_tabsClip = GetNode<Control>("Bar/TabsClip");
		_tabBar = GetNode<TabBar>("Bar/TabsClip/TabBar");
		_tabsContainer = GetNode<PanelContainer>("Container");
		_leftButton = GetNode<Button>("Bar/TabsClip/LeftButton");
		_rightButton = GetNode<Button>("Bar/TabsClip/RightButton");
		var documentBar = GetNode<Control>("../../../DocumentBar");
		GetNode<Control>("Bar").Reparent(documentBar, false);
		var tasks = GetNode<TabContainer>("../../../Ribbon/Layout/TaskTabs");
		var layout = new MenuButton { Text = "Layout: Default", Flat = true, CustomMinimumSize = new(146, 0) };
		layout.AddThemeColorOverride("font_color", new Color("A3A5AB"));
		var popup = layout.GetPopup();
		popup.AddItem("Reset layout");
		popup.AddItem("Toolbox");
		popup.AddItem("Explorer");
		popup.AddItem("Properties");
		popup.AddItem("Output");
		popup.AddSeparator("Workspaces");
		string[] workspaces = ["Default", "Script", "Terrain", "Forge AI"];
		for (int i = 0; i < workspaces.Length; i++)
			popup.AddItem(workspaces[i], 50 + i);
		popup.AddSeparator("Tools");
		for (int i = 0; i < tasks.GetTabCount(); i++)
			popup.AddItem(tasks.GetTabTitle(i), 100 + i);
		void UpdateLayoutLabel(string name) => layout.Text = "Layout: " + name;
		UpdateLayoutLabel(Docking.DockManager.Workspace);
		Docking.DockManager.WorkspaceChanged += UpdateLayoutLabel;
		TreeExiting += () => Docking.DockManager.WorkspaceChanged -= UpdateLayoutLabel;
		layout.Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/chevron-down.svg");
		layout.IconAlignment = HorizontalAlignment.Right;
		layout.AddThemeConstantOverride("icon_max_width", 14);
		popup.IdPressed += id =>
		{
			if (id >= 100)
				tasks.CurrentTab = (int)id - 100;
			else if (id == 0 || id >= 50)
			{
				string workspace = workspaces[id == 0 ? 0 : (int)id - 50];
				tasks.CurrentTab = 0;
				if (id == 0)
					Docking.DockManager.ResetLayout();
				else
					Docking.DockManager.ApplyWorkspace(workspace);
			}
			else
				Docking.DockManager.OpenPanel(popup.GetItemText((int)id));
		};
		documentBar.AddChild(layout);
		var spacer = new Control();
		documentBar.AddChild(spacer);
		void FitLayoutMenu() => spacer.CustomMinimumSize = new(Mathf.Clamp(documentBar.Size.X - 1396, 0, 142), 0);
		documentBar.Resized += FitLayoutMenu;
		FitLayoutMenu();
		var maximize = new Button
		{
			TooltipText = "Toggle full screen", ThemeTypeVariation = "CreatorIconButton",
			CustomMinimumSize = new(28, 0), IconAlignment = HorizontalAlignment.Center,
			Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/maximize-2.svg"),
		};
		Window.ModeEnum previousMode = Window.ModeEnum.Windowed;
		maximize.Pressed += () =>
		{
			var window = GetWindow();
			if (window.Mode == Window.ModeEnum.Fullscreen)
				window.Mode = previousMode;
			else
			{
				previousMode = window.Mode;
				window.Mode = Window.ModeEnum.Fullscreen;
			}
		};
		documentBar.AddChild(maximize);

		_tabBar.TabCloseDisplayPolicy = TabBar.CloseButtonDisplayPolicy.ShowActiveOnly;
		_tabBar.AddThemeIconOverride("close", GD.Load<Texture2D>("res://assets/textures/ui-icons/dock-close.svg"));
		_tabBar.AddThemeConstantOverride("icon_max_width", 15);
		_tabBar.AddThemeFontSizeOverride("font_size", 12);
		foreach (var state in new[] { "tab_selected", "tab_unselected", "tab_hovered" })
		{
			var style = (StyleBox)_tabBar.GetThemeStylebox(state).Duplicate();
			style.ContentMarginLeft = 10;
			style.ContentMarginRight = 12;
			_tabBar.TabAlignment = TabBar.AlignmentMode.Left;
			_tabBar.AddThemeStyleboxOverride(state, style);
		}

		_newDocument = new Button
		{
			TooltipText = "New place", ThemeTypeVariation = "CreatorIconButton",
			Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/plus.svg"),
			IconAlignment = HorizontalAlignment.Center, Size = new(30, 30),
		};
		_newDocument.Pressed += CreatorInterface.CreateNewWorld;
		_tabsClip.AddChild(_newDocument);
		_tabsClip.Resized += UpdateTabBar;

		_tabBar.TabChanged += idx =>
		{
			if (_surpressTabChanged)
				return;
			if ((int)idx < 0 || (int)idx >= _orderedControls.Count)
				return;
			CurrentControl = _orderedControls[(int)idx];
		};

		_tabBar.TabSelected += idx => _selectedIdx = (int)idx;

		_tabBar.ActiveTabRearranged += newIdx =>
		{
			var control = _orderedControls[_selectedIdx];
			_orderedControls.RemoveAt(_selectedIdx);
			_orderedControls.Insert((int)newIdx, control);
			RebuildLookup();
			_selectedIdx = -1;
		};

		_tabBar.TabClosePressed += async idx => await Remove(_orderedControls[(int)idx]);
		_tabBar.GuiInput += OnTabBarGUIInput;

		_leftButton.ButtonDown += () => _scrollLeft = true;
		_leftButton.ButtonUp += () => _scrollLeft = false;
		_rightButton.ButtonDown += () => _scrollRight = true;
		_rightButton.ButtonUp += () => _scrollRight = false;
	}

	public void RefreshCreatorPresence()
	{
		if (CreatorService.Singleton?.LocalTestActive == true)
		{
			string testWorld = World.Current?.WorldName ?? "World";
			PresenceService.SetCreatorActivity($"Play testing {testWorld}");
			return;
		}

		switch (CurrentControl)
		{
			case TextEditorContainer editor:
				string scriptName = CreatorService.GetScriptNameFromPath(editor.TargetFilePath);
				string scriptType = CreatorService.GetScriptTypeFromPath(
					editor.TargetFilePath
				) switch
				{
					ScriptTypeEnum.Server => "Server Script",
					ScriptTypeEnum.Client => "Client Script",
					ScriptTypeEnum.Module => "Module Script",
					_ => "Script",
				};
				PresenceService.SetCreatorActivity(
					$"Editing {scriptName} {scriptType}",
					$"Project: {editor.TargetSession.ProjectFilePath.GetFile().GetBaseName()}"
				);
				break;
			case WorldContainer world:
				PresenceService.SetCreatorActivity(
					$"Building {world.World.WorldName}",
					$"Project: {world.World.LinkedSession.ProjectFilePath.GetFile().GetBaseName()}"
				);
				break;
			default:
				PresenceService.SetCreatorActivity("Creating a world");
				break;
		}
	}

	public void SetTabTitle(Control c, string to)
	{
		_tabBar.SetTabTitle(_controlToIdx[c], to);
	}

	public void Insert(TabData other, string? title = null)
	{
		Control container;
		string icon;

		if (other is GameTab gt)
		{
			container = new WorldContainer(gt.World);
			icon = "World";

			void deleted()
			{
				gt.World.Deleted -= deleted;
				if (IsInstanceValid(container))
				{
					container.QueueFree();
				}
			}
			gt.World.Deleted += deleted;
		}
		else if (other is TextEditorTab txt)
		{
			string fullPath = txt.Session.GlobalizePath(txt.TargetPath);
			if (_openedFiles.TryGetValue(fullPath, out Control? existing))
			{
				CurrentControl = existing;
				return;
			}

			TextEditorContainer tec = new(txt.TargetPath, fullPath, txt.CodeCompletion, txt.Session)
			{
				OriginTabName = txt.Title ?? "",
			};
			container = tec;
			ScriptTypeEnum st = CreatorService.GetScriptTypeFromPath(txt.TargetPath);
			icon = st switch
			{
				ScriptTypeEnum.Module => "ModuleScript",
				ScriptTypeEnum.Server => "ServerScript",
				ScriptTypeEnum.Client => "ClientScript",
				_ => "Script",
			};
			_openedFiles[fullPath] = tec;
		}
		else if (other is ParticleEditorTab particle)
		{
			ParticleEditorWindow? existing = _orderedControls
				.OfType<ParticleEditorWindow>()
				.FirstOrDefault(editor => editor.Target == particle.Target);
			if (existing != null)
			{
				CurrentControl = existing;
				return;
			}
			container = new ParticleEditorWindow(particle.Target);
			icon = "play-filled";
		}
		else
		{
			throw new NotImplementedException();
		}

		var texture = container switch
		{
			WorldContainer => GD.Load<Texture2D>("res://assets/textures/creator/lucide/box.svg"),
			TextEditorContainer => GD.Load<Texture2D>("res://assets/textures/creator/lucide/file-code.svg"),
			_ => Globals.LoadIcon(icon),
		};
		_tabBar.AddTab(title ?? other.Title, texture);
		CurrentControl = container;

		UpdateTabBar();
		_tabBar.Position = new Vector2(_maxScroll, _tabBar.Position.Y);
	}

	private async Task Remove(Control control, bool isBulkOp = false)
	{
		if (control is WorldContainer || control is TextEditorContainer)
		{
			if (!(control is TextEditorContainer txt && txt.EditorRoot.Saved))
			{
				bool isPlace = control is WorldContainer;
				bool isPrefab =
					control is WorldContainer prefabContainer
					&& prefabContainer.World.IsPrefabEditor;
				string dismissKey = isPlace
					? CreatorSettingKeys.Popups.ClosePlaceWarning
					: CreatorSettingKeys.Popups.CloseTabWarning;
				if (CreatorSettingsService.Instance.Get<bool>(dismissKey))
				{
					string title = _tabBar.GetTabTitle(_controlToIdx[control]);
					int choice = await CreatorService.Interface.ShowPlaceDecision(
						"Save changes before closing?",
						$"Choose what to do with changes to {title}.",
						[(title, isPrefab ? "Prefab" : isPlace ? "Place" : "Script")],
						"Save all",
						"Cancel",
						"Discard changes"
					);
					if (choice == 0 || !_controlToIdx.ContainsKey(control))
						return;
					if (choice == 1)
						SaveAll();
				}
			}

			if (control is WorldContainer g)
			{
				g.World.ForceDelete();
			}
			if (control is TextEditorContainer tec)
			{
				_openedFiles.Remove(tec.TargetFilePathAbsolute);
			}
		}

		int idx = _controlToIdx[control];
		_orderedControls.RemoveAt(idx);
		_tabBar.RemoveTab(idx);

		if (!isBulkOp)
		{
			RebuildLookup();
			if (_tabBar.TabCount > 0 && control == CurrentControl)
				CurrentControl = _orderedControls[Mathf.Clamp(idx, 0, _tabBar.TabCount - 1)];
		}

		control.QueueFree();
		if (_tabBar.TabCount == 0)
		{
			CurrentControl = null;
			World.Current = null;
		}
		UpdateTabBar();
	}

	private void RebuildLookup()
	{
		_controlToIdx.Clear();
		for (int i = 0; i < _tabBar.TabCount; i++)
			_controlToIdx[_orderedControls[i]] = i;
	}

	public void CloseTabsOfSession(CreatorSession session)
	{
		var sessionTabs = _orderedControls
			.Where(c => c is TextEditorContainer tec && tec.TargetSession == session)
			.Select(c => _controlToIdx[c])
			.OrderByDescending(i => i)
			.ToList();

		foreach (int idx in sessionTabs)
			_ = Remove(_orderedControls[idx], isBulkOp: true);

		if (_tabBar.TabCount > 0)
		{
			RebuildLookup();
			if (CurrentControl == null)
			{
				var lowestClosed = sessionTabs[^1];
				CurrentControl = _orderedControls[
					Mathf.Clamp(lowestClosed, 0, _tabBar.TabCount - 1)
				];
			}
		}
	}

	public class TextEditorTab : TabData
	{
		public string TargetPath = null!;
		public CreatorSession Session = null!;
		public FileTypeEnum CodeCompletion = FileTypeEnum.Lua;
	}

	public class GameTab : TabData
	{
		public World World = null!;
	}

	public class ParticleEditorTab : TabData
	{
		public Particles Target = null!;
	}

	public class TabData
	{
		public string Title = "Tab";
	}

	public override void _Process(double delta)
	{
		if (_scrollLeft)
			ScrollTabBar((float)(900 * delta));
		if (_scrollRight)
			ScrollTabBar((float)(-900 * delta));
	}

	private void OnTabBarGUIInput(InputEvent @event)
	{
		if (@event is InputEventMouseButton btn)
		{
			if (btn.ButtonIndex == MouseButton.Right && btn.Pressed)
			{
				int tabIndex = _tabBar.GetTabIdxAtPoint(btn.Position);
				if (tabIndex < 0 || tabIndex >= _orderedControls.Count)
					return;

				_tabContextIndex = tabIndex;
				ShowTabContextMenu(tabIndex);
				AcceptEvent();
				return;
			}

			if (btn.ButtonIndex == MouseButton.Middle && btn.Pressed)
			{
				int tabIndex = _tabBar.GetTabIdxAtPoint(btn.Position);
				if (tabIndex >= 0 && tabIndex < _orderedControls.Count)
				{
					_ = Remove(_orderedControls[tabIndex]);
					AcceptEvent();
				}
				return;
			}

			if (btn.ButtonIndex == MouseButton.WheelUp)
			{
				ScrollTabBar((float)(10 * btn.Factor));
			}
			else if (btn.ButtonIndex == MouseButton.WheelDown)
			{
				ScrollTabBar((float)(10 * -btn.Factor));
			}
		}
	}

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		if (@event is not InputEventKey { Pressed: true, Echo: false } key)
		{
			base._UnhandledKeyInput(@event);
			return;
		}

		if (key.Keycode == Key.F4)
		{
			CloseCurrentPlace();
			GetViewport().SetInputAsHandled();
		}
		else if (key.Keycode == Key.W && key.CtrlPressed && !key.AltPressed)
		{
			if (CurrentControl != null)
				_ = Remove(CurrentControl);
			GetViewport().SetInputAsHandled();
		}
		base._UnhandledKeyInput(@event);
	}

	private void ShowTabContextMenu(int tabIndex)
	{
		TabContextMenu menu = new() { OwnerTabs = this, TabIndex = tabIndex };

		AddChild(menu);
		menu.PopupAtCursor();
	}

	internal async void OnTabContextActionPressed(long id)
	{
		if (_tabContextIndex < 0 || _tabContextIndex >= _orderedControls.Count)
			return;

		switch ((int)id)
		{
			case TabActionClose:
				await Remove(_orderedControls[_tabContextIndex]);
				break;
			case TabActionCloseOthers:
				await RemoveAllExcept(_tabContextIndex);
				break;
			case TabActionCloseRight:
				await RemoveTabsToRight(_tabContextIndex);
				break;
			case TabActionCloseAll:
				await RemoveAllTabs();
				break;
		}
	}

	private async Task RemoveAllExcept(int keepIndex)
	{
		if (keepIndex < 0 || keepIndex >= _orderedControls.Count)
			return;

		Control keepControl = _orderedControls[keepIndex];
		List<int> indicesToRemove = [];
		for (int i = 0; i < _orderedControls.Count; i++)
		{
			if (i != keepIndex)
				indicesToRemove.Add(i);
		}

		indicesToRemove.Sort((a, b) => b.CompareTo(a));
		foreach (int index in indicesToRemove)
		{
			await Remove(_orderedControls[index], isBulkOp: true);
		}

		if (_tabBar.TabCount > 0)
		{
			RebuildLookup();
			CurrentControl = keepControl;
		}
	}

	private async Task RemoveTabsToRight(int startIndex)
	{
		if (startIndex < 0 || startIndex >= _orderedControls.Count)
			return;

		Control keepControl = _orderedControls[startIndex];
		List<int> indicesToRemove = [];
		for (int i = _orderedControls.Count - 1; i > startIndex; i--)
		{
			indicesToRemove.Add(i);
		}

		foreach (int index in indicesToRemove)
		{
			await Remove(_orderedControls[index], isBulkOp: true);
		}

		if (_tabBar.TabCount > 0)
		{
			RebuildLookup();
			CurrentControl = keepControl;
		}
	}

	private async Task RemoveAllTabs()
	{
		List<int> indicesToRemove = [];
		for (int i = _orderedControls.Count - 1; i >= 0; i--)
		{
			indicesToRemove.Add(i);
		}

		foreach (int index in indicesToRemove)
		{
			await Remove(_orderedControls[index], isBulkOp: true);
		}

		if (_tabBar.TabCount > 0)
		{
			RebuildLookup();
			CurrentControl = _orderedControls[0];
		}
	}

	private void ScrollTabBar(float delta)
	{
		_tabBar.Position = new Vector2(_tabBar.Position.X + delta, _tabBar.Position.Y);
		ClampBarScroll();
	}

	private int GetMaxScroll()
	{
		_tabBar.Size = new Vector2(0, _tabBar.Size.Y);
		return (int)
			-Mathf.Max(_tabBar.Size.X - _tabsClip.Size.X + _scrollSidePadding, -_scrollSidePadding);
	}

	private void UpdateTabBar()
	{
		_maxScroll = GetMaxScroll();
		_newDocument.Visible = _maxScroll >= 0 && _tabBar.Size.X + 34 < _tabsClip.Size.X;
		_newDocument.Position = new(_tabBar.Size.X + 4, 1);
		ClampBarScroll();
	}

	private void ClampBarScroll()
	{
		var pos = _tabBar.Position;
		pos.X = Mathf.Clamp(pos.X, _maxScroll, _scrollSidePadding);
		_tabBar.Position = pos;
		UpdateScrollButtons();
	}

	private void UpdateScrollButtons()
	{
		if (_tabBar.Position.X == _maxScroll)
		{
			_rightButton.Visible = false;
			_scrollRight = false;
		}
		else if (!_rightButton.Visible)
			_rightButton.Visible = true;

		if (_tabBar.Position.X == _scrollSidePadding)
		{
			_leftButton.Visible = false;
			_scrollLeft = false;
		}
		else if (!_leftButton.Visible)
			_leftButton.Visible = true;
	}

	public List<WorldContainer> GetAllOpenWorlds()
	{
		return _orderedControls.OfType<WorldContainer>().ToList();
	}

	public void SaveAll()
	{
		int savedDocuments = 0;
		HashSet<CreatorSession> sessions = [];
		foreach (TextEditorContainer editor in _orderedControls.OfType<TextEditorContainer>())
		{
			if (!editor.EditorRoot.Saved)
			{
				editor.EditorRoot.SaveDocument();
				savedDocuments++;
			}
			sessions.Add(editor.TargetSession);
		}
		foreach (WorldContainer container in _orderedControls.OfType<WorldContainer>())
		{
			CreatorService.CompileScriptsForBuild(
				container.World.IsPrefabEditor && container.World.PrefabRoot != null
					? container.World.PrefabRoot
					: container.World
			);
			if (container.World.IsPrefabEditor && container.World.PrefabRoot != null)
			{
				container.World.LinkedSession.SaveModel(
					container.World.PrefabRoot,
					container.World.PrefabFilePath!
				);
				savedDocuments++;
			}
			else if (!string.IsNullOrWhiteSpace(container.World.WorldFilePath))
			{
				PolyFormat.SaveWorldToFile(
					container.World,
					container.World.LinkedSession.GlobalizePath(container.World.WorldFilePath)
				);
				savedDocuments++;
			}
			sessions.Add(container.World.LinkedSession);
		}
		foreach (CreatorSession session in sessions)
			session.Save();
		CreatorService.Interface.StatusBar?.SetStatus(
			$"Saved {savedDocuments} open document{(savedDocuments == 1 ? "" : "s")}"
		);
	}

	public int SaveEditorsForSession(CreatorSession session)
	{
		int saved = 0;
		foreach (
			TextEditorContainer editor in _orderedControls
				.OfType<TextEditorContainer>()
				.Where(editor =>
					ReferenceEquals(editor.TargetSession, session) && !editor.EditorRoot.Saved
				)
		)
		{
			editor.EditorRoot.SaveDocument();
			saved++;
		}
		return saved;
	}

	public async void CloseCurrentPlace()
	{
		if (_closePlacePending)
			return;
		World? currentWorld = World.Current;
		if (currentWorld == null)
			return;

		WorldContainer? currentPlace = _orderedControls
			.OfType<WorldContainer>()
			.FirstOrDefault(container => container.World == currentWorld);
		if (currentPlace == null)
			return;

		_closePlacePending = true;
		try
		{
			await Remove(currentPlace);
			if (_orderedControls.OfType<WorldContainer>().Any())
				return;

			World.Current = null;
			StartupSplash.Singleton.Open();
		}
		finally
		{
			_closePlacePending = false;
		}
	}

	public string WorldContainerToTabTitle(WorldContainer wc)
	{
		return _tabBar.GetTabTitle(wc.GetIndex());
	}
}

internal sealed partial class TabContextMenu : ContextMenu
{
	public required Tabs OwnerTabs { get; init; }
	public required int TabIndex { get; init; }

	public override void _Ready()
	{
		Name = "TabContextMenu";

		AddIconItem("x", "Close", Tabs.TabActionClose);
		AddIconItem("panel-left-close", "Close Others", Tabs.TabActionCloseOthers);
		AddIconItem("chevrons-right", "Close Tabs to the Right", Tabs.TabActionCloseRight);
		AddSeparator();
		AddIconItem("trash", "Close All", Tabs.TabActionCloseAll);

		SetItemDisabled(GetItemIndex(Tabs.TabActionCloseOthers), OwnerTabs.OpenTabCount <= 1);
		SetItemDisabled(
			GetItemIndex(Tabs.TabActionCloseRight),
			TabIndex >= OwnerTabs.OpenTabCount - 1
		);
		SetItemDisabled(GetItemIndex(Tabs.TabActionCloseAll), OwnerTabs.OpenTabCount == 0);

		IdPressed += OnActionPressed;
		base._Ready();
	}

	private void OnActionPressed(long id)
	{
		OwnerTabs.OnTabContextActionPressed(id);
		Close();
	}
}
