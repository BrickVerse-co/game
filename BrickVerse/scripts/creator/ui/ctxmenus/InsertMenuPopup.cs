// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using BrickVerse.Attributes;
using BrickVerse.Creator.UI.Popups;
using BrickVerse.Creator.Utils;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Datamodel.Services;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;
using Script = BrickVerse.Datamodel.Script;

namespace BrickVerse.Creator.UI;

public partial class InsertMenuPopup : PopupPanel
{
	private Vector2I _popupSize = new(360, 480);
	private const int RecentLimit = 6;
	private static readonly List<string> RecentClasses = [];
	private static readonly Dictionary<string, string> Descriptions = new(StringComparer.Ordinal)
	{
		["Part"] = "Basic solid for building and collision",
		["Mesh"] = "Imported 3D model with animation support",
		["Model"] = "Group related world objects",
		["Folder"] = "Organize instances without a transform",
		["Pawn"] = "Possessable custom character or vehicle rig",
		["NPC"] = "Character body with health and navigation",
		["SpawnLocation"] = "Possible player spawn point",
		["Camera"] = "A controllable world camera",
		["SurfaceAppearance"] = "PBR color, normal, roughness and metal maps",
		["ServerScript"] = "Luau code that runs on the server",
		["ClientScript"] = "Luau code that runs on the client",
		["ModuleScript"] = "Reusable Luau module",
		["NetworkEvent"] = "Replicated event for client/server messages",
		["InteractionPrompt"] = "World prompt for player interaction",
		["RigidBody"] = "Physics-simulated body",
		["TriggerVolume"] = "Detect objects entering a region",
		["DamageVolume"] = "Damage characters inside a region",
		["ForceVolume"] = "Apply force inside a region",
		["GUI"] = "Screen-space user interface root",
		["GUI3D"] = "User interface rendered in the world",
		["Animator"] = "Play reusable animation tracks",
		["HealthComponent"] = "Reusable health, damage, healing and death state",
		["ResourceMeter"] = "Regenerating stamina, mana, fuel or shield resource",
		["Cooldown"] = "Reusable timed ability or interaction cooldown",
		["StateMachine"] = "Finite state machine built from child State objects",
		["State"] = "Named state for AI, UI and gameplay flows",
		["Quest"] = "Ordered quest built from child quest steps",
		["QuestStep"] = "Quest stage containing one or more objectives",
		["Objective"] = "Trackable progress target with completion and failure",
		["Dialogue"] = "Branching runtime dialogue graph",
		["DialogueLine"] = "Speaker text and dialogue choices",
		["DialogueChoice"] = "Selectable branch to another dialogue line",
		["LootTable"] = "Weighted multi-roll loot selection",
		["LootEntry"] = "Weighted item and quantity configuration",
		["RandomSelector"] = "Reusable weighted random child selector",
		["WeightedOption"] = "Weighted string or object choice",
	};
	private PackedScene _categoryTitlePacked = GD.Load<PackedScene>(
		"res://scenes/creator/popups/insert/components/category_title.tscn"
	);
	private PackedScene _itemPacked = GD.Load<PackedScene>(
		"res://scenes/creator/popups/insert/components/item.tscn"
	);
	public Instance? InsertTo;
	public IReadOnlySet<string>? AllowedClasses;

	private sealed class ItemKey
	{
		public string Title = "";
		public Type[] RecommendOn = [];
	}

	private sealed class SubItems : List<string> { }

	private readonly Dictionary<ItemKey, SubItems> insertItems = new()
	{
		[new() { Title = "Building" }] = new()
		{
			"Part",
			"Truss",
			"Mesh",
			"EditableMeshPart",
			"Seat",
			"VehicleSeat",
			"Model",
			"Folder",
			"Text3D",
			"Image3D",
			"Decal",
			"Attachment",
			"SurfaceAppearance",
			"Camera",
			"PCGSpline",
			"PCGScatter",
		},
		[new() { Title = "Terrain", RecommendOn = [typeof(Terrain)] }] = new()
		{
			"TerrainMaterial",
			"TerrainGrass",
			"TerrainWater",
		},
		[new() { Title = "Lighting" }] = new() { "PointLight", "SpotLight" },
		[new() { Title = "Scripting", RecommendOn = [typeof(ScriptService), typeof(Folder)] }] =
			new()
			{
				"ClickDetector",
				"DragDetector",
				"Actor",
				"ClientScript",
				"ServerScript",
				"ModuleScript",
				"InteractionPrompt",
				"NetworkEvent",
				"LocalNetworkEvent",
			},
		[new() { Title = "Values", RecommendOn = [typeof(Folder)] }] = new()
		{
			"BoolValue",
			"IntValue",
			"NumberValue",
			"RangeValue",
			"StringValue",
			"Vector2Value",
			"Vector3Value",
			"QuaternionValue",
			"ColorValue",
			"InstanceValue",
		},
		[new() { Title = "Effects" }] = new()
		{
			"Beam",
			"Highlight",
			"Particles",
			"ShaderEffect",
			"Trail",
		},
		[new() { Title = "Rendering" }] = new() { "LODGroup", "ReflectionCapture", "SceneCapture" },
		[new() { Title = "Constraints" }] = new()
		{
			"AlignPosition",
			"AlignRotation",
			"BallSocketConstraint",
			"HingeConstraint",
			"MotorConstraint",
			"PrismaticConstraint",
			"RopeConstraint",
			"SliderConstraint",
			"SpringConstraint",
			"Weld",
		},
		[new() { Title = "Audio" }] = new()
		{
			"AudioPlayer",
			"AudioEmitter",
			"AudioListener",
			"AudioDeviceInput",
			"AudioDeviceOutput",
			"AudioWire",
			"AudioFader",
			"AudioEqualizer",
			"AudioReverb",
			"Sound",
			"SoundGroup",
		},
		[new() { Title = "Characters", RecommendOn = [typeof(CharacterModel)] }] = new()
		{
			"Pawn",
			"Animator",
			"AnimationTrack",
			"Accessory",
			"Clothing",
			"NPC",
			"Tool",
		},
		[new() { Title = "Gameplay" }] = new()
		{
			"HealthComponent",
			"ResourceMeter",
			"Cooldown",
			"StateMachine",
			"Quest",
			"Dialogue",
			"LootTable",
			"RandomSelector",
			"SpawnLocation",
			"TriggerVolume",
			"DamageVolume",
			"ForceVolume",
			"CaptureSurface",
			"NavigationLink",
			"NavigationObstacle",
			"PathfindingPath",
			"VehicleSeat",
		},
		[new() { Title = "State Machine", RecommendOn = [typeof(StateMachine)] }] = new()
		{
			"State",
		},
		[new() { Title = "Quest Authoring", RecommendOn = [typeof(Quest), typeof(QuestStep)] }] =
			new()
			{
				"QuestStep",
				"Objective",
			},
		[
			new()
			{
				Title = "Dialogue Authoring",
				RecommendOn = [typeof(Dialogue), typeof(DialogueLine)],
			}
		] = new()
		{
			"DialogueLine",
			"DialogueChoice",
		},
		[new() { Title = "Loot Authoring", RecommendOn = [typeof(LootTable)] }] = new()
		{
			"LootEntry",
		},
		[new() { Title = "Weighted Selection", RecommendOn = [typeof(RandomSelector)] }] =
			new()
			{
				"WeightedOption",
			},
		[new() { Title = "Lighting Effects", RecommendOn = [typeof(Lighting)] }] = new()
		{
			"BloomEffect",
			"AmbientOcclusionEffect",
			"ColorAdjustModifier",
			"ColorCorrectionEffect",
			"FogEffect",
			"TonemapEffect",
		},
		[
			new()
			{
				Title = "UI",
				RecommendOn = [typeof(UIField), typeof(GUI), typeof(GUI3D), typeof(PlayerGUI)],
			}
		] = new()
		{
			"GUI",
			"GUI3D",
			"UIView",
			"UILabel",
			"UIButton",
			"UIImage",
			"UIVideoFrame",
			"UITextInput",
			"UIHLayout",
			"UIVLayout",
			"UIHFlow",
			"UIVFlow",
			"UIGradient",
			"UIGridLayout",
			"UIScrollView",
			"UIViewport",
			"UICorner",
			"UIStroke",
			"UIShadow",
			"UIAspectRatioRestraint",
		},
		[new() { Title = "Teams", RecommendOn = [typeof(Teams)] }] = new() { "Team" },
		[new() { Title = "Stats", RecommendOn = [typeof(Stats)] }] = new() { "Stat" },
		[new() { Title = "Skies", RecommendOn = [typeof(Lighting)] }] = new()
		{
			"ImageSky",
			"GradientSky",
			"ProceduralSky",
		},
		[new() { Title = "Physics" }] = new()
		{
			"RigidBody",
			"BodyPosition",
			"BodyRotation",
			"Grabbable",
			"Weld",
		},
		[new() { Title = "Gizmos" }] = new() { "Marker3D", "TextChatBox" },
	};

	[Export]
	public LineEdit SearchBox = null!;

	[Export]
	public Control ItemContainer = null!;

	[Export]
	public ScrollContainer ItemScroll = null!;

	[Export]
	public Label ResultSummary = null!;
	private Button? _bottomFix;
	private InsertPopupItem? _firstItem;

	private Control? _dummyFocus;

	public override void _Ready()
	{
		SearchBox.TextChanged += OnSearchTextChanged;
		AboutToPopup += OnAboutToPopup;
		CloseRequested += OnCloseRequested;
		TreeExiting += OnCloseRequested;

		PopulateItems();
		SearchBox.GrabFocus();
		SearchBox.GuiInput += OnSearchboxGUIInput;
		SearchBox.FocusEntered += OnSearchBoxFocusEntered;

		base._Ready();
	}

	private void OnSearchBoxFocusEntered()
	{
		SearchBox.Edit();
	}

	private void OnSearchboxGUIInput(InputEvent @event)
	{
		if (@event is InputEventKey { Pressed: true } key)
		{
			if (key.Keycode == Key.Down)
			{
				_firstItem?.GrabFocus();
				SearchBox.AcceptEvent();
			}
			else if ((key.Keycode == Key.Enter || key.Keycode == Key.KpEnter) && _firstItem != null)
			{
				OnInsert(_firstItem.Classname);
				SearchBox.AcceptEvent();
			}
		}
	}

	private void Clear()
	{
		for (int i = ItemContainer.GetChildCount() - 1; i >= 0; i--)
		{
			Node child = ItemContainer.GetChild(i);
			child.QueueFree();
		}
	}

	private void PopulateItems(string? search = null)
	{
		Clear();

		string? query = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
		InsertPopupItem? previousItem = null;
		InsertPopupItem? firstItem = null;
		_firstItem = null;

		_bottomFix?.QueueFree();
		_bottomFix = new() { Visible = false };
		ItemContainer.AddChild(_bottomFix);

		List<(ItemKey cat, List<string> filtered)> toProcess = [];
		HashSet<string> categorized = insertItems
			.Values.SelectMany(static items => items)
			.ToHashSet(StringComparer.Ordinal);
		List<string> uncategorized = typeof(Instance)
			.Assembly.GetTypes()
			.Where(static type =>
				type.IsClass
				&& !type.IsAbstract
				&& typeof(Instance).IsAssignableFrom(type)
				&& type.IsDefined(typeof(InstantiableAttribute), false)
				&& !type.IsDefined(typeof(InternalAttribute), false)
			)
			.Select(static type => type.Name)
			.Where(name => AllowedClasses == null || AllowedClasses.Contains(name))
			.Where(name =>
				CreatorBetaFeatures.IsEnabled(CreatorBetaFeatures.SolidModeling)
				|| name is not nameof(UnionOperation) and not nameof(NegateOperation)
			)
			.Where(name =>
				CreatorBetaFeatures.IsEnabled(CreatorBetaFeatures.SkinnedGrass)
				|| name is not nameof(TerrainGrass)
			)
			.Where(name =>
				!categorized.Contains(name) && (query == null || MatchesSearch(name, query))
			)
			.OrderBy(static name => name, StringComparer.Ordinal)
			.ToList();

		// Process recommended
		foreach (KeyValuePair<ItemKey, SubItems> kv in insertItems)
		{
			ItemKey category = kv.Key;
			SubItems subItems = kv.Value;

			// filter subitems based on search
			List<string> filtered =
				query == null
					? [.. subItems]
					: subItems.Where(s => MatchesSearch(s, query)).ToList();
			if (AllowedClasses != null)
				filtered.RemoveAll(name => !AllowedClasses.Contains(name));
			if (!CreatorBetaFeatures.IsEnabled(CreatorBetaFeatures.SolidModeling))
				filtered.RemoveAll(name =>
					name is nameof(UnionOperation) or nameof(NegateOperation)
				);
			if (!CreatorBetaFeatures.IsEnabled(CreatorBetaFeatures.SkinnedGrass))
				filtered.RemoveAll(name => name is nameof(TerrainGrass));

			// If none matched, skip this category
			if (filtered.Count == 0)
				continue;

			// Check if this category is recommended
			bool isRecommended = false;
			if (InsertTo != null && category.RecommendOn.Length > 0)
			{
				Type insertToType = InsertTo.GetType();

				isRecommended = category.RecommendOn.Any(insertToType.IsAssignableTo);
			}

			if (isRecommended)
			{
				toProcess.Insert(0, (category, filtered));
			}
			else
			{
				toProcess.Add((category, filtered));
			}
		}

		if (uncategorized.Count > 0)
			toProcess.Add((new ItemKey { Title = "Other" }, uncategorized));
		if (query == null && RecentClasses.Count > 0)
		{
			List<string> recent = RecentClasses
				.Where(name => AllowedClasses == null || AllowedClasses.Contains(name))
				.ToList();
			if (recent.Count > 0)
				toProcess.Insert(0, (new ItemKey { Title = "Recently Used" }, recent));
		}

		// Process categories
		foreach (var (cat, filtered) in toProcess)
		{
			Control categoryTitle = _categoryTitlePacked.Instantiate<Control>();
			categoryTitle.GetNode<Label>("Label").Text = cat.Title;
			ItemContainer.AddChild(categoryTitle);

			foreach (string className in filtered)
			{
				string myClass = className;

				InsertPopupItem item = _itemPacked.Instantiate<InsertPopupItem>();
				item.Pressed += () => OnInsert(myClass);
				item.Classname = myClass;
				item.Description = GetDescription(myClass);
				ItemContainer.AddChild(item);
				firstItem ??= item;

				if (previousItem != null)
				{
					previousItem.FocusNeighborBottom = item.GetPath();
					item.FocusNeighborTop = previousItem.GetPath();
				}
				previousItem = item;
			}
		}

		if (firstItem != null)
		{
			_firstItem = firstItem;
			SearchBox.FocusNeighborBottom = firstItem.GetPath();
			_bottomFix!.FocusNeighborBottom = firstItem.GetPath();
			firstItem.FocusNeighborTop = SearchBox.GetPath();
		}

		ItemScroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, 0);
		int resultCount = toProcess.Sum(group => group.filtered.Count);
		ResultSummary.Text =
			query == null
				? $"{resultCount} objects  ·  ↑↓ navigate  ·  Enter insert"
				: $"{resultCount} match{(resultCount == 1 ? "" : "es")} for “{query}”";
	}

	private static string GetDescription(string className) =>
		Descriptions.TryGetValue(className, out string? description)
			? description
			: $"Create a {SplitClassName(className)} instance";

	private static bool MatchesSearch(string className, string query)
	{
		string description = GetDescription(className);
		string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		return terms.All(term =>
			className.Contains(term, StringComparison.OrdinalIgnoreCase)
			|| description.Contains(term, StringComparison.OrdinalIgnoreCase)
			|| IsSubsequence(term, className)
		);
	}

	private static bool IsSubsequence(string query, string value)
	{
		int queryIndex = 0;
		foreach (char character in value)
			if (
				queryIndex < query.Length
				&& char.ToUpperInvariant(character) == char.ToUpperInvariant(query[queryIndex])
			)
				queryIndex++;
		return queryIndex == query.Length;
	}

	private static string SplitClassName(string value) =>
		string.Concat(
			value.Select(
				(character, index) =>
					index > 0 && char.IsUpper(character) && !char.IsUpper(value[index - 1])
						? " " + char.ToLowerInvariant(character)
						: char.ToLowerInvariant(character).ToString()
			)
		);

	private void OnSearchTextChanged(string newText)
	{
		PopulateItems(newText);
	}

	private void OnInsert(string className)
	{
		InsertClass(className, InsertTo);
		QueueFree();
	}

	internal static void InsertClass(string className, Instance? target = null)
	{
		if (World.Current == null)
		{
			return;
		}

		Instance instance = Globals.LoadInstance<Instance>(className, World.Current)!;
		Instance parentTo;

		if (target != null)
		{
			parentTo = target;
		}
		else
		{
			switch (instance)
			{
				// Default insert path
				case Part:
					parentTo = World.Current.Environment;
					break;
				case Light:
					parentTo = World.Current.Lighting;
					break;
				case GUI:
					parentTo = World.Current.PlayerGUI;
					break;
				case UIField when instance is not GUI:
				{
					GUI? existingUI = (GUI?)World.Current.PlayerGUI.FindChild("GUI");
					if (existingUI == null)
					{
						existingUI = World.Current.New<GUI>();
						existingUI.Parent = World.Current.PlayerGUI;
					}

					parentTo = existingUI;
					break;
				}
				case Script:
					parentTo = World.Current.ScriptService;
					break;
				default:
					parentTo = World.Current.Environment;
					break;
			}
		}

		instance.Name = className;
		RecentClasses.Remove(className);
		RecentClasses.Insert(0, className);
		if (RecentClasses.Count > RecentLimit)
			RecentClasses.RemoveRange(RecentLimit, RecentClasses.Count - RecentLimit);
		instance.CreatorInserted();

		World.Current.CreatorContext.History.CreateInstances([instance], parentTo);
		World.Current.CreatorContext.Selections.SelectOnly(instance);
		if (instance is Dynamic dyn)
		{
			Datamodel.Environment.RayResult? hit =
				World.Current.CreatorContext.Freelook.GetPlacementRay();
			if (hit != null)
			{
				Vector3 surfacePoint = hit.Value.Position;
				Vector3 surfaceNormal = hit.Value.Normal;
				float offsetDistance = dyn.CalculateBounds().Size.Y / 2;

				dyn.Position = surfacePoint + surfaceNormal * offsetDistance;
			}
			else
			{
				dyn.Position = World.Current.CreatorContext.Freelook.GetPlacementPosition();
			}

			if (CreatorService.Interface.MoveSnapEnabled)
			{
				dyn.Position = dyn.Position.Snap(CreatorService.Interface.MoveSnapping);
			}
			CreatorBuildEffects.Emit(dyn);
		}
		CreatorSoundEffects.PlayPlace();
	}

	private void OnCloseRequested()
	{
		_dummyFocus?.QueueFree();
	}

	private void OnAboutToPopup()
	{
		_dummyFocus = new();
		GetParent().AddChild(_dummyFocus);
		_dummyFocus.FocusMode = Control.FocusModeEnum.All;
		_dummyFocus.GrabFocus();
	}

	public void PopupAtCursor()
	{
		Popup(new((Vector2I)GetViewport().GetMousePosition(), _popupSize));
	}
}
