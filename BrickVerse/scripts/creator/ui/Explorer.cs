// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BrickVerse.Attributes;
using BrickVerse.Creator.Managers;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.UI;

public sealed partial class Explorer : TabContainer
{
	private const string ExplorerTabPath = "res://scenes/creator/docks/explorer/explorer_tab.tscn";
	private const int ExplorerIconMaxWidth = 14;
	private const int ExplorerRowHeight = 21;

	public static Explorer Singleton { get; private set; } = null!;

	public Explorer()
	{
		Singleton = this;
	}

	public override void _EnterTree()
	{
		CreatorIconRegistry.Changed += RefreshIcons;
		Callable.From(() =>
		{
			if (IsInsideTree() && Settings.CreatorSettingsService.Instance is { } settings)
			{
				settings.Changed -= OnIconSetting;
				settings.Changed += OnIconSetting;
			}
		}).CallDeferred();
	}

	private static void OnIconSetting(BrickVerse.Shared.Settings.SettingChangedEvent change)
	{
		if (change.Key == "creator.colored_icons" && CreatorService.CurrentSession is { } session)
			RefreshIcons(session);
	}

	public override void _ExitTree()
	{
		CreatorIconRegistry.Changed -= RefreshIcons;
		if (Settings.CreatorSettingsService.Instance is { } settings)
			settings.Changed -= OnIconSetting;
	}

	private static readonly Dictionary<Instance, TreeItem> _instanceToItem = [];
	private static readonly Dictionary<TreeItem, Instance> _itemToInstance = [];
	private static readonly Dictionary<World, ExplorerTab> _gameToTab = [];
	private readonly Dictionary<Instance, List<Instance>> _pendingChildren = [];
	private readonly HashSet<World> _bulkLoadingRoots = [];
	private readonly Dictionary<World, List<Instance>> _bulkPendingInstances = [];

	// Flag to prevent recursive selection
	private static bool _isUpdatingSelection = false;

	public static World? CurrentRoot { get; private set; }

	public void SwitchTo(World? game)
	{
		CurrentRoot = game;
		CurrentTab = game == null ? -1 : GetTabIdxFromControl(GetTabFromRoot(game));
	}

	public void Insert(Instance instance)
	{
		World? root = instance as World ?? instance.Root;
		if (root != null && instance is not World && _bulkLoadingRoots.Contains(root))
		{
			if (!_bulkPendingInstances.TryGetValue(root, out List<Instance>? pending))
			{
				pending = [];
				_bulkPendingInstances[root] = pending;
			}
			pending.Add(instance);
			return;
		}

		InsertImmediately(instance);
	}

	private void InsertImmediately(Instance instance)
	{
		// If excluded from explorer, return
		if (IsExcluded(instance))
		{
			return;
		}

		// Check if any parent in the hierarchy is excluded
		if (HasExcludedAncestor(instance))
		{
			return;
		}

		if (instance.Parent != null && !_instanceToItem.ContainsKey(instance.Parent))
		{
			// Parent doesn't exist yet, queue this instance
			if (!_pendingChildren.ContainsKey(instance.Parent))
				_pendingChildren[instance.Parent] = [];

			_pendingChildren[instance.Parent].Add(instance);
			return;
		}

		// If already exists, return
		if (_instanceToItem.ContainsKey(instance))
			return;

		ExplorerTree? rootTree = GetTreeFromRoot(instance.Root);
		TreeItem item;
		if (instance is World game)
		{
			ExplorerTab tree = Globals.CreateInstanceFromScene<ExplorerTab>(ExplorerTabPath);
			_gameToTab[game] = tree;
			tree.Root = game;
			tree.Tree.Root = game;
			tree.Tree.MultiSelected += OnMultiSelect;
			tree.Tree.ItemEdited += OnItemEdited;

			item = tree.Tree.CreateItem();
			AddChild(tree);
			rootTree = tree.Tree;
		}
		else
		{
			if (instance.Parent == null)
			{
				BV.Print(instance.Name, " no parent");
				return;
			}
			TreeItem parentItem = _instanceToItem[instance.Parent];
			item = parentItem.CreateChild();
			item.Collapsed = true;

			// Renameable
			if (
				!instance.GetType().IsDefined(typeof(StaticAttribute))
				&& instance is not Datamodel.Script
			)
			{
				item.SetEditable(0, true);
			}
		}

		ApplyCompactTreeItemStyle(item, instance);

		_instanceToItem[instance] = item;
		_itemToInstance[item] = instance;

		RefreshLinked(instance);
		if (instance is Dynamic dyn)
		{
			RefreshLocked(dyn);
		}

		if (rootTree != null)
		{
			rootTree.InstanceToItem[instance] = item;
			rootTree.ItemToInstance[item] = instance;
		}

		// Check if any children were waiting for this instance
		if (_pendingChildren.TryGetValue(instance, out List<Instance>? children))
		{
			foreach (Instance child in children)
			{
				Insert(child); // recursively insert queued children
			}
			_pendingChildren.Remove(instance);
		}
	}

	/// <summary>Mirrors a running playtest world into the Explorer and Properties docks.</summary>
	internal void ShowLive(World world)
	{
		if (!_gameToTab.ContainsKey(world))
		{
			world.IsLiveInspected = true;
			Properties.Singleton.Insert(world);
			InsertImmediately(world);
			foreach (Instance instance in world.GetDescendants())
				InsertImmediately(instance);
		}

		SwitchTo(world);
		Properties.Singleton.SwitchTo(world);
	}

	internal void HideLive(World world)
	{
		if (!world.IsLiveInspected)
			return;
		world.IsLiveInspected = false;

		if (_gameToTab.Remove(world, out ExplorerTab? tab))
		{
			foreach ((Instance instance, TreeItem item) in tab.Tree.InstanceToItem)
			{
				_instanceToItem.Remove(instance);
				_itemToInstance.Remove(item);
			}
			RemoveChild(tab);
			tab.QueueFree();
		}
		foreach (Instance parent in _pendingChildren.Keys.ToList())
			if (parent == world || parent.Root == world)
				_pendingChildren.Remove(parent);
		Properties.Remove(world);
	}

	/// <summary>Returns both docks to the edited world after a live view.</summary>
	internal void ShowEditor()
	{
		World? world = World.Current;
		if (world == null || !_gameToTab.ContainsKey(world))
			return;
		SwitchTo(world);
		Properties.Singleton.SwitchTo(world);
	}

	private static void ShowLiveSelection()
	{
		if (GetCurrentTree() is not { } tree || !tree.Root.IsLiveInspected)
			return;

		List<Instance> selected =
		[
			.. tree.InstanceToItem.Where(pair =>
					!pair.Key.IsDeleted
					&& GodotObject.IsInstanceValid(pair.Value)
					&& pair.Value.IsSelected(0)
				)
				.Select(pair => pair.Key),
		];

		if (selected.Count == 1)
			Properties.Show(selected[0]);
		else if (selected.Count > 1)
			Properties.ShowMultiple(selected);
		else
			Properties.ClearRoot(tree.Root);
	}

	public void BeginBulkUpdate(World root)
	{
		_bulkLoadingRoots.Add(root);
		_bulkPendingInstances.Remove(root);
	}

	public void EndBulkUpdate(World root)
	{
		_bulkLoadingRoots.Remove(root);
		if (!_bulkPendingInstances.Remove(root, out List<Instance>? pending) || pending.Count == 0)
			return;
		_ = FlushBulkInstancesAsync(root, pending);
	}

	private async Task FlushBulkInstancesAsync(World root, List<Instance> instances)
	{
		const int InstancesPerFrame = 256;
		for (int index = 0; index < instances.Count; index++)
		{
			Instance instance = instances[index];
			if (!instance.IsDeleted && instance.Root == root)
				InsertImmediately(instance);
			if ((index + 1) % InstancesPerFrame == 0 && IsInsideTree())
				await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		}
	}

	private static void ApplyCompactTreeItemStyle(TreeItem item, Instance instance)
	{
		item.SetIcon(0, CreatorIconRegistry.Resolve(instance));
		item.SetIconMaxWidth(0, ExplorerIconMaxWidth);
		item.SetCustomMinimumHeight(ExplorerRowHeight);
		item.SetText(0, instance.Name);
	}

	public static void RefreshIcon(Instance instance)
	{
		if (
			_instanceToItem.TryGetValue(instance, out TreeItem? item)
			&& GodotObject.IsInstanceValid(item)
		)
			item.SetIcon(0, CreatorIconRegistry.Resolve(instance));
	}

	private static void RefreshIcons(CreatorSession session)
	{
		foreach ((Instance instance, TreeItem item) in _instanceToItem)
			if (
				(instance as World ?? instance.Root)?.LinkedSession == session
				&& GodotObject.IsInstanceValid(item)
			)
				item.SetIcon(0, CreatorIconRegistry.Resolve(instance));
	}

	// Players are hidden while editing, but are part of a running game.
	private static bool IsExcluded(Instance instance) =>
		instance.GetType().IsDefined(typeof(ExplorerExcludeAttribute))
		&& !(instance is Player && instance.Root?.IsLiveInspected == true);

	private static bool HasExcludedAncestor(Instance instance)
	{
		Instance? current = instance.Parent;
		while (current != null)
		{
			if (IsExcluded(current))
			{
				return true;
			}
			current = current.Parent;
		}
		return false;
	}

	public static ExplorerTree? GetCurrentTree()
	{
		if (CurrentRoot == null)
		{
			return null;
		}
		return GetTreeFromRoot(CurrentRoot);
	}

	public static ExplorerTree? GetTreeFromRoot(World root)
	{
		if (root == null)
			return null;
		if (_gameToTab.TryGetValue(root, out ExplorerTab? tab))
		{
			return tab.Tree;
		}
		return null;
	}

	public static ExplorerTab? GetTabFromRoot(World root)
	{
		if (root == null)
			return null;
		if (_gameToTab.TryGetValue(root, out ExplorerTab? tab))
		{
			return tab;
		}
		return null;
	}

	public static void Remove(Instance instance)
	{
		if (_instanceToItem.Remove(instance, out TreeItem? item))
		{
			_itemToInstance.Remove(item);
			ExplorerTab? tree = GetTabFromRoot(instance.Root);
			if (tree != null)
			{
				tree.Tree.InstanceToItem.Remove(instance);
				tree.Tree.ItemToInstance.Remove(item);
			}

			if (instance is World game)
			{
				_gameToTab.Remove(game);
				Properties.Remove(game);
				if (tree != null)
				{
					tree.QueueFree();
					tree.Dispose();
				}
			}
			else if (IsInstanceValid(item))
			{
				item.Free();
			}
		}
	}

	public static Instance? GetInstanceFromTreeItem(TreeItem item)
	{
		if (_itemToInstance.TryGetValue(item, out Instance? instance))
		{
			return instance;
		}
		return null;
	}

	public static TreeItem? GetTreeItemFromInstance(Instance item)
	{
		if (_instanceToItem.TryGetValue(item, out TreeItem? instance))
		{
			return instance;
		}
		return null;
	}

	public static void Rename(Instance instance)
	{
		if (_instanceToItem.TryGetValue(instance, out TreeItem? item))
		{
			// lastly, set text
			Callable
				.From(() =>
				{
					if (instance.IsDeleted)
						return;
					if (!Node.IsInstanceValid(item))
						return;

					item.SetText(0, instance.Name);
				})
				.CallDeferred();
		}
	}

	public static void Move(Instance instance, int index)
	{
		if (!_instanceToItem.TryGetValue(instance, out TreeItem? item))
			return;

		bool collapseState = item.Collapsed;
		TreeItem parent = item.GetParent();
		int childCount = parent.GetChildCount();
		int currentTreeIndex = item.GetIndex();

		index = Mathf.Clamp(index, 0, childCount - 1);

		if (currentTreeIndex == index)
			return;

		if (index >= childCount)
		{
			// Move to the end
			TreeItem last = parent.GetChild(childCount - 1);
			item.MoveAfter(last);
		}
		else
		{
			int targetIndex = index;
			if (currentTreeIndex < index)
			{
				targetIndex++;
			}

			if (targetIndex >= childCount)
			{
				TreeItem last = parent.GetChild(childCount - 1);
				item.MoveAfter(last);
			}
			else
			{
				TreeItem sibling = parent.GetChild(targetIndex);
				item.MoveBefore(sibling);
			}
		}

		item.Collapsed = collapseState;
		ExplorerTree tree = (ExplorerTree)item.GetTree();
		tree.ScrollToItemFrame(item);
	}

	public static void Reparent(Instance instance, Instance to)
	{
		if (!_instanceToItem.TryGetValue(instance, out TreeItem? item))
			return;

		if (!_instanceToItem.TryGetValue(to, out TreeItem? newParent))
		{
			item.SetMeta("_force_invisible", true);
			RefreshTreeItemVisibility(item);
			return;
		}

		TreeItem? oldParent = item.GetParent();
		oldParent?.RemoveChild(item);
		newParent.AddChild(item);
		item.SetMeta("_force_invisible", false);
		RefreshTreeItemVisibility(item);
	}

	internal static void RefreshTreeItemVisibility(TreeItem item)
	{
		bool forceInvisible =
			item.HasMeta("_force_invisible") && item.GetMeta("_force_invisible").AsBool();
		bool modelNonEditable =
			item.HasMeta("_model_non_editable") && item.GetMeta("_model_non_editable").AsBool();

		item.Visible = !forceInvisible && !modelNonEditable;
		if (item.Visible && GetInstanceFromTreeItem(item) is Instance i)
		{
			// Refresh instance tree item if just became visible (rename doesn't work when invisible for some reason DUH!!!)
			Rename(i);
		}
	}

	public static void Select(Instance instance)
	{
		if (_instanceToItem.TryGetValue(instance, out TreeItem? item))
		{
			if (_isUpdatingSelection)
				return;

			_isUpdatingSelection = true;
			try
			{
				item.Select(0);

				ExplorerTab? tab = GetTabFromRoot(instance.Root);
				tab?.RevealSelection(item);

				ExplorerTree tree = (ExplorerTree)item.GetTree();
				tree.ScrollToItemFrame(item);
			}
			finally
			{
				_isUpdatingSelection = false;
			}
		}
	}

	public static void RefreshLinked(Instance instance)
	{
		if (_instanceToItem.TryGetValue(instance, out TreeItem? item))
		{
			if (item.GetButtonById(0, 1) == -1 && instance.LinkedModel != null)
			{
				item.AddButton(
					0,
					Globals.LoadUIIcon("link"),
					1,
					tooltipText: $"Linked Model ({instance.LinkedModel.LinkedPath})"
				);
			}
			else if (item.GetButtonById(0, 1) != -1 && instance.LinkedModel == null)
			{
				item.EraseButton(0, item.GetButtonById(0, 1));
			}

			if (instance.LinkedModel != null)
			{
				foreach (Instance ch in instance.ModelChilds.Values)
				{
					TreeItem? i = GetTreeItemFromInstance(ch);
					if (i != null)
					{
						MarkTreeItemEditable(i, instance.EditableChildren);
					}
				}
			}

			if (instance.ModelRoot != null)
			{
				MarkTreeItemEditable(item, instance.ModelRoot.EditableChildren);
			}
			else
			{
				item.SetMeta("_model_non_editable", false);
				RefreshTreeItemVisibility(item);
				item.ClearCustomColor(0);
			}
		}
	}

	public static void RefreshLocked(Dynamic dyn)
	{
		if (_instanceToItem.TryGetValue(dyn, out TreeItem? item))
		{
			if (item.GetButtonById(0, 2) == -1 && dyn.Locked)
			{
				item.AddButton(0, Globals.LoadUIIcon("lock"), 2, tooltipText: "Locked");
			}
			else if (item.GetButtonById(0, 2) != -1 && !dyn.Locked)
			{
				item.EraseButton(0, item.GetButtonById(0, 2));
			}
		}
	}

	private static void MarkTreeItemEditable(TreeItem item, bool to)
	{
		item.SetMeta("_model_non_editable", !to);
		RefreshTreeItemVisibility(item);
		if (to)
		{
			item.SetCustomColor(0, new("#FFBC58"));
		}
		else
		{
			item.ClearCustomColor(0);
		}
	}

	public static void Deselect(Instance instance)
	{
		if (_instanceToItem.TryGetValue(instance, out TreeItem? item) && item != null)
		{
			if (_isUpdatingSelection)
				return;

			_isUpdatingSelection = true;
			try
			{
				item.Deselect(0);
			}
			finally
			{
				_isUpdatingSelection = false;
			}
		}
	}

	private void OnMultiSelect(TreeItem item, long _, bool selected)
	{
		if (_isUpdatingSelection)
			return;

		if (CurrentRoot is { IsLiveInspected: true, LiveViewport: null })
		{
			Callable.From(ShowLiveSelection).CallDeferred();
			return;
		}

		Instance instance = _itemToInstance[item];

		if (selected && !Input.IsKeyPressed(Key.Ctrl) && !Input.IsKeyPressed(Key.Shift))
		{
			CurrentRoot?.CreatorContext.Selections.DeselectAll();
		}

		_isUpdatingSelection = true;
		try
		{
			if (selected)
			{
				CurrentRoot?.CreatorContext.Selections.Select(instance);
			}
			else
			{
				CurrentRoot?.CreatorContext.Selections.Deselect(instance);
			}
		}
		finally
		{
			_isUpdatingSelection = false;
		}
	}

	private void OnItemEdited()
	{
		ExplorerTree currentTree = GetCurrentTree()!;

		TreeItem targetItem = currentTree.GetEdited();
		Instance? instance = GetInstanceFromTreeItem(targetItem);

		if (instance == null)
			return;
		string newName = targetItem.GetText(0);
		try
		{
			if (currentTree.Root is { IsLiveInspected: true, LiveViewport: null })
				instance.Name = newName;
			else
				currentTree.Root.CreatorContext.History.RenameInstance(instance, newName);
		}
		catch (System.Exception ex)
		{
			CreatorService.Interface.PopupAlert(ex.Message, "Error renaming instance");
		}

		// Lastly update the name in-case name got rejected
		Callable
			.From(() =>
			{
				targetItem.SetText(0, instance.Name);
			})
			.CallDeferred();
	}
}
