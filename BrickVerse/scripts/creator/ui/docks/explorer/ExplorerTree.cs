// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Shared;
using Godot;
using Script = BrickVerse.Datamodel.Script;

namespace BrickVerse.Creator.UI;

public partial class ExplorerTree : Tree
{
	public ExplorerItemContextMenu? ItemContextMenu;
	public World Root = null!;
	public readonly Dictionary<Instance, TreeItem> InstanceToItem = [];
	public readonly Dictionary<TreeItem, Instance> ItemToInstance = [];
	public TreeItem? ScrollToTarget = null!;

	public override void _Ready()
	{
		ItemActivated += OnItemActivated;
		ButtonClicked += (item, _, id, _) =>
		{
			if (id != 1 || Root.IsLiveInspected || !ItemToInstance.TryGetValue(item, out Instance? instance))
				return;
			if (instance.LinkedModel?.LinkedPath is string prefabPath)
				Root.LinkedSession.OpenPrefab(prefabPath);
		};
		base._Ready();
	}

	public override void _Process(double delta)
	{
		if (ScrollToTarget != null)
		{
			if (GodotObject.IsInstanceValid(ScrollToTarget))
			{
				ScrollToItem(ScrollToTarget);
			}
			ScrollToTarget = null;
		}
		base._Process(delta);
	}

	/// <summary>
	/// Basically scroll to item but wait for next frame
	/// </summary>
	/// <param name="target"></param>
	public void ScrollToItemFrame(TreeItem target)
	{
		ScrollToTarget = target;
	}

	public override async void _GuiInput(InputEvent @event)
	{
		// Playtest Client worlds have no CreatorContext: only rename and delete apply.
		if (IsClientView)
		{
			if (@event.IsActionPressed("rename"))
			{
				AcceptEvent();
				EditSelected(true);
			}
			else if (@event.IsActionPressed("delete"))
			{
				AcceptEvent();
				DeleteLiveSelection();
			}
			return;
		}

		if (@event is InputEventMouseButton mouseEvent)
		{
			if (mouseEvent is { ButtonIndex: MouseButton.Right, Pressed: true })
			{
				TreeItem clickedItem = GetItemAtPosition(mouseEvent.Position);
				if (clickedItem != null)
				{
					ItemContextMenu?.Close();

					// This is needed because selected instances couldn't update beforehand (especially with RMB select)
					await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
					await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

					List<Instance> instances = Root
						.CreatorContext
						.Selections
						.SelectedInstances;

					if (instances.Count == 1)
					{
						instances.Clear();
						instances.Add(Explorer.GetInstanceFromTreeItem(clickedItem)!);
					}

					ItemContextMenu = new() { Targets = instances };
					AddChild(ItemContextMenu);
					ItemContextMenu.PopupAtCursor();
				}
			}
		}
		else if (@event.IsActionPressed("rename"))
		{
			AcceptEvent();
			EditSelected(true);
		}
		else if (
			@event is InputEventKey
			{
				Pressed: true,
				Echo: false,
				Keycode: Key.F,
				CtrlPressed: false,
				AltPressed: false,
				MetaPressed: false
			}
		)
		{
			// The Explorer owns keyboard focus here, so the viewport's F shortcut
			// cannot see this event. Frame the shared Creator selection directly.
			Root.CreatorContext.Freelook.MoveToSelected();
			AcceptEvent();
		}
		base._GuiInput(@event);
	}

	private void DeleteLiveSelection()
	{
		List<Instance> selected =
		[
			.. InstanceToItem
				.Where(pair => IsInstanceValid(pair.Value) && pair.Value.IsSelected(0))
				.Select(pair => pair.Key),
		];
		Properties.ClearRoot(Root);
		foreach (Instance instance in selected)
		{
			if (
				!instance.IsDeleted
				&& instance != Root
				&& !Attribute.IsDefined(instance.GetType(), typeof(Attributes.StaticAttribute))
			)
				instance.Destroy();
		}
	}

	private bool IsClientView => Root is { IsLiveInspected: true, LiveViewport: null };

	private void OnItemActivated()
	{
		if (Root.IsLiveInspected)
			return;

		TreeItem target = GetSelected();

		if (target == null)
		{
			return;
		}

		Instance clickedInstance = ItemToInstance[target];

		if (clickedInstance != null && clickedInstance is Datamodel.Script script)
		{
			CreatorService.OpenScript(script);
		}
		else if (clickedInstance?.LinkedModel?.LinkedPath is string prefabPath)
		{
			Root.LinkedSession?.OpenPrefab(prefabPath);
		}
	}

	public override Variant _GetDragData(Vector2 atPosition)
	{
		if (IsClientView)
			return default;

		return new InstanceDragData()
		{
			Instances =
			[
				.. ItemToInstance
					.Where(kvp => IsInstanceValid(kvp.Key) && kvp.Key.IsSelected(0))
					.Select(kvp => kvp.Value),
			],
		}.Serialize();
	}

	public override bool _CanDropData(Vector2 atPosition, Variant data)
	{
		DropModeFlags = (int)(DropModeFlagsEnum.OnItem | DropModeFlagsEnum.Inbetween);

		return !IsClientView;
	}

	public override async void _DropData(Vector2 atPosition, Variant data)
	{
		CreatorHistory history = Root.CreatorContext.History;
		TreeItem targetItem = GetItemAtPosition(atPosition);
		int dropSection = GetDropSectionAtPosition(atPosition);

		Instance target = ItemToInstance[targetItem];

		DropModeFlags = (int)DropModeFlagsEnum.Disabled;

		if (target == null)
			return;

		IDragDataUnion? dragData = DragData.Deserialize(data);

		if (dragData == null)
			return;

		List<TreeItem> draggedItems = [];

		switch (dragData)
		{
			case ToolboxAssetDragData toolboxAsset:
				await ToolboxCard.InsertAssetAsync(
					new BrickVerse.Schemas.API.APILibraryItem
					{
						ID = toolboxAsset.AssetID,
						Name = toolboxAsset.AssetName,
					},
					(BrickVerse.Schemas.API.LibraryQueryTypeEnum)toolboxAsset.AssetType,
					target
				);
				Root.PlayerGUI.GrabFocus();
				return;
			case InstanceDragData instanceDrag:
			{
				foreach (Instance item in instanceDrag.Instances)
				{
					draggedItems.Add(InstanceToItem[item]);
				}

				break;
			}
			case FileDragData fileDrag:
			{
				if (fileDrag.Files.Length == 1)
				{
					string file = fileDrag.Files[0];
					string fileExt = file.GetExtension();

					if (Globals.ScriptFileExtensions.Contains(fileExt))
					{
						bool createAsChild = true;
						string n = CreatorService.GetScriptNameFromPath(file);
						ScriptTypeEnum st = CreatorService.GetScriptTypeFromPath(file);

						if (createAsChild)
						{
							Script s = st switch
							{
								ScriptTypeEnum.Server => Root.New<ServerScript>(),
								ScriptTypeEnum.Client => Root.New<ClientScript>(),
								_ => Root.New<ModuleScript>(),
							};

							s.LinkedScript = Root.Assets.GetFileLinkByPath(file);
							s.Name = n.ToPascalCase();

							s.Parent = target;
							Root.CreatorContext.Selections.DeselectAll();
							Root.CreatorContext.Selections.Select(s);
						}
					}
					else if (fileExt == Globals.ModelFileExtension && Root.LinkedSession != null)
					{
						_ = Root.LinkedSession.InsertModel(file, target);
					}

					Root.PlayerGUI.GrabFocus();
				}

				break;
			}
			default:
				return;
		}

		Instance? parentTo = null;
		int insertIndex = 0;

		switch (dropSection)
		{
			case -1: // Above Item
				parentTo = target.Parent;
				insertIndex = target.Index;
				break;
			case 0: // On Item
				parentTo = target;
				insertIndex = parentTo.GetChildren().Length; // Add at end
				break;
			case 1: // Below Item
				parentTo = target.Parent;
				insertIndex = target.Index + 1;

				// Check if target is the descendant of any dragged items
				bool isTargetParent = draggedItems
					.Select(item => ItemToInstance[item])
					.Where(inst => inst != null)
					.Any(inst => inst.Parent == target || inst.IsDescendantOf(target));

				if (isTargetParent)
				{
					// Moving to top of parent
					parentTo = target;
					insertIndex = 0;
				}
				break;
		}

		List<Instance> sortedDraggedInstances =
		[
			.. draggedItems
				.Select(item => ItemToInstance[item])
				.Where(inst => inst != null)
				.OrderBy(inst => inst.Index),
		];

		List<(Instance instance, Instance? oldParent, int oldIndex)> originalState = [];
		List<(Instance instance, Instance? newParent, int newIndex)> finalState = [];

		foreach (Instance draggedInstance in sortedDraggedInstances)
		{
			if (parentTo == null)
				continue;
			if (draggedInstance.IsAncestorOf(parentTo) || draggedInstance == parentTo)
				continue;

			try
			{
				Instance? oldParent = draggedInstance.Parent;
				int oldIndex = draggedInstance.Index;
				originalState.Add((draggedInstance, oldParent, oldIndex));

				// Calculate adjustment if moving within same parent
				int adjustedIndex = insertIndex;
				if (draggedInstance.Parent == parentTo && draggedInstance.Index < insertIndex)
				{
					// Item is being removed from before the target position
					adjustedIndex--;
				}

				finalState.Add((draggedInstance, parentTo, adjustedIndex));
			}
			catch (Exception ex)
			{
				BV.PrintErr(ex);
				CreatorService.Interface.PopupAlert(ex.Message);
				return;
			}
		}

		// Add history action
		if (originalState.Count <= 0)
			return;
		{
			history.NewAction($"Move {originalState.Count} instance(s)");

			history.AddDoCallback(
				new(
					(_) =>
					{
						Root.CreatorContext.Selections.DeselectAll();
						foreach (var (instance, newParent, newIndex) in finalState)
						{
							if (newParent == null)
								continue;
							if (instance.Parent != newParent)
							{
								instance.Parent = newParent;
							}
							newParent.MoveChild(instance, newIndex);
							Root.CreatorContext.Selections.Select(instance);
						}
					}
				)
			);

			history.AddUndoCallback(
				new(
					(_) =>
					{
						Root.CreatorContext.Selections.DeselectAll();

						for (int i = originalState.Count - 1; i >= 0; i--)
						{
							var (instance, oldParent, oldIndex) = originalState[i];
							if (oldParent == null)
								continue;
							instance.Parent = oldParent;
							oldParent.MoveChild(instance, oldIndex);
							Root.CreatorContext.Selections.Select(instance);
						}
					}
				)
			);

			history.CommitAction();
		}
	}
}
