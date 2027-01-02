// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using BrickVerse.Attributes;
using BrickVerse.Creator.Properties;
using BrickVerse.Creator.UI.Misc;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.UI;

public sealed partial class Properties : TabContainer
{
	public static Properties Singleton { get; private set; } = null!;

	public Properties()
	{
		Singleton = this;
	}

	private static readonly Type _editable = typeof(EditableAttribute);
	private static readonly Type _obsolete = typeof(Attributes.ObsoleteAttribute);
	private PackedScene _propertiesPacked = GD.Load<PackedScene>(
		"res://scenes/creator/docks/properties/properties_view.tscn"
	);
	private static readonly Texture2D _arrowDown = GD.Load<Texture2D>(
		"res://assets/textures/ui-icons/chevron-down.svg"
	);
	private static readonly Texture2D _arrowRight = GD.Load<Texture2D>(
		"res://assets/textures/ui-icons/chevron-right.svg"
	);
	private static readonly Dictionary<string, bool> _foldedSections = [];
	private static readonly Dictionary<World, List<PropertyConnection>> _gameToConnections = [];

	private class PropertyConnection
	{
		public NetworkedObject Target { get; set; } = null!;
		public IProperty Input { get; set; } = null!;
		public PropertyInfo Property { get; set; } = null!;
		public Action<string> Handler { get; set; } = null!;
	}

	private static readonly Dictionary<World, PropertiesView> _gameToView = [];

	public void SwitchTo(World? game)
	{
		if (game == null || !_gameToView.TryGetValue(game, out PropertiesView? value))
		{
			CurrentTab = -1;
			return;
		}

		CurrentTab = GetTabIdxFromControl(value);
	}

	public void Insert(World game)
	{
		AddChild(_gameToView[game] = _propertiesPacked.Instantiate<PropertiesView>());
		_gameToConnections[game] = [];
	}

	public static void Remove(World game)
	{
		DisconnectAllConnections(game);
		if (_gameToView.Remove(game, out PropertiesView? container))
		{
			container.QueueFree();
			container.Dispose();
		}
		_gameToConnections.Remove(game);
	}

	private static void DisconnectAllConnections(World root)
	{
		if (!_gameToConnections.TryGetValue(root, out List<PropertyConnection>? connections))
			return;

		foreach (PropertyConnection connection in connections)
		{
			connection.Target.PropertyChanged.Disconnect(connection.Handler);
		}

		connections.Clear();
	}

	public static void Show(Instance instance)
	{
		var list = Clear(instance);
		GetView(instance.Root).SetSelection([instance]);
		WalkProperties(list, instance, instance.GetType());
		GetView(instance.Root).TagsView.Show([instance]);
	}

	public static void ShowMultiple(List<Instance> instances)
	{
		if (instances.Count == 0)
			return;
		VBoxContainer list = Clear(instances[0]);
		GetView(instances[0].Root).TagsView.Show(instances);
		GetView(instances[0].Root).SetSelection(instances);

		foreach (Type commonType in GetCommonTypes(instances))
		{
#pragma warning disable IL2072 // Datamodel types has the reflections needed
			WalkProperties(list, instances[0], commonType, instances);
#pragma warning restore IL2072
		}
	}

	private static HashSet<Type> GetCommonTypes(List<Instance> instances)
	{
		if (instances.Count == 0)
			return [];

		HashSet<Type> commonTypes = [];
		Type? type = instances[0].GetType();
		while (type != null && type.Namespace == "BrickVerse.Datamodel")
		{
			commonTypes.Add(type);
			type = type.BaseType;
		}

		for (int i = 1; i < instances.Count; i++)
		{
			HashSet<Type> instanceTypes = [];
			Type? t = instances[i].GetType();
			while (t != null && t.Namespace == "BrickVerse.Datamodel")
			{
				instanceTypes.Add(t);
				t = t.BaseType;
			}

			commonTypes.IntersectWith(instanceTypes);
		}

		return commonTypes;
	}

	public static VBoxContainer Clear(Instance instance)
	{
		return ClearRoot(instance.Root);
	}

	public static VBoxContainer ClearRoot(World root)
	{
		VBoxContainer list = _gameToView[root].PropertiesContainer;
		_gameToView[root].TagsView.Show([]);
		_gameToView[root].SetSelection([]);

		foreach (Node child in list.GetChildren())
		{
			child.QueueFree();
		}

		return list;
	}

	public static PropertiesView GetView(World root)
	{
		return _gameToView[root];
	}

	private static void WalkProperties(
		VBoxContainer list,
		Instance instance,
		[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)] Type type,
		List<Instance>? multiple = null
	)
	{
		VBoxContainer layout = new() { MouseFilter = MouseFilterEnum.Ignore };
		layout.AddThemeConstantOverride("separation", 0);
		layout.Visible = !_foldedSections.GetValueOrDefault(type.Name);

		bool hasProperties = false;

		foreach (
			PropertyInfo property in type.GetProperties(
				BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly
			)
		)
		{
			if (!property.IsDefined(_editable, false))
				continue;
			if (property.IsDefined(_obsolete, false))
				continue;

			// Skip if is hidden
			EditableAttribute? editableAttr = property.GetCustomAttribute<EditableAttribute>();
			if (editableAttr != null && editableAttr.IsHidden)
				continue;

			MethodInfo? getter = property.GetGetMethod(false);
			if (getter == null || getter != getter.GetBaseDefinition())
				continue;

			// Use multiple instances if available, otherwise just the single one.
			List<NetworkedObject> targets = multiple != null ? new(multiple) : [instance];
			try
			{
				layout.AddChild(CreatePropertyControl(targets, property));
			}
			catch (Exception ex)
			{
				BV.PrintErr(ex);
			}

			hasProperties = true;
		}

		if (hasProperties)
		{
			Label title = new()
			{
				Text = type.Name switch { "Dynamic" => "Transform", "Part" => "Behavior", _ => type.Name },
				TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
				CustomMinimumSize = new(0, 18),
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
			};
			title.ThemeTypeVariation = "CreatorInspectorLabel";

			TextureRect arrow = new()
			{
				Texture = _arrowDown,
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspect,
				CustomMinimumSize = new(14, 14),
				Modulate = new(0x888888ff),
			};

			HBoxContainer hbox = new() { MouseFilter = MouseFilterEnum.Pass };
			hbox.AddChild(title);
			hbox.AddChild(arrow);

			PanelContainer header = new() { MouseDefaultCursorShape = CursorShape.PointingHand };
			header.Name = type.Name;
			header.ThemeTypeVariation = "CreatorInspectorHeader";
			header.CustomMinimumSize = new(0, 24);
			arrow.Texture = layout.Visible ? _arrowDown : _arrowRight;
			hbox.MoveChild(arrow, 0);
			header.AddChild(hbox);
			list.AddChild(header);
			list.AddChild(layout);

			header.GuiInput += (@event) =>
			{
				if (
					@event is InputEventMouseButton button
					&& button.ButtonIndex == MouseButton.Left
					&& button.Pressed
				)
				{
					ToggleSection(type.Name, layout, arrow);
				}
			};
		}

		if (multiple == null && type.BaseType?.Namespace == "BrickVerse.Datamodel")
		{
			WalkProperties(list, instance, type.BaseType);
		}
	}

	internal static bool IsFolded(string name) => _foldedSections.GetValueOrDefault(name);

	private static void ToggleSection(string typeName, VBoxContainer layout, TextureRect arrow)
	{
		bool folded = _foldedSections.GetValueOrDefault(typeName);
		folded = !folded;
		_foldedSections[typeName] = folded;
		layout.Visible = !folded;
		arrow.Texture = folded ? _arrowRight : _arrowDown;
	}

	public static Control CreatePropertyControl(
		List<NetworkedObject> networkedObjects,
		PropertyInfo property
	)
	{
		HBoxContainer container = new() { CustomMinimumSize = new(0, 24) };
		PropertyLabel t = new()
		{
			Text = property.Name,
			VerticalAlignment = VerticalAlignment.Center,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
			CustomMinimumSize = new(88, 24),
			ThemeTypeVariation = "CreatorMutedLabel",
			TooltipText = property.Name,
			MouseFilter = MouseFilterEnum.Pass,
			SizeFlagsHorizontal = SizeFlags.ExpandFill,
			SizeFlagsStretchRatio = 0.4f,
			Property = property,
		};

		var editableAttr = property.GetCustomAttribute<EditableAttribute>();

		IProperty input = Globals.LoadProperty(
			property.PropertyType,
			editableAttr?.CustomPropertyControl
		);
		Control c = (Control)input;
		c.SizeFlagsStretchRatio = 0.6f;

		t.PropertyPair = input;

		container.AddChild(t);

		input.PropertyType = property.PropertyType;

		if (input is BooleanProperty)
		{
			// Special center for booleans
			c.SizeFlagsHorizontal = SizeFlags.Expand | SizeFlags.ShrinkBegin;
		}
		else
		{
			c.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		}

		InspectorValue? compact = null;
		if (c is SpinBox or Vector3Property or Vector2Property)
		{
			compact = new InspectorValue { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 0.6f };
			compact.Bind(c, input);
			container.AddChild(compact);
		}
		else
			container.AddChild(c);
		container.AddThemeConstantOverride("separation", 8);
		container.Draw += () =>
		{
			var edge = new Color("303236");
			container.DrawLine(new(0, container.Size.Y - 1), new(container.Size.X, container.Size.Y - 1), edge);
			container.DrawLine(new(t.Size.X + 4, 0), new(t.Size.X + 4, container.Size.Y), edge);
		};
		void SetInput(object? value)
		{
			if (!IsInstanceValid(c))
				return;
			input.SetValue(value);
			compact?.Refresh();
		}

		// Wait one frame for property to be ready
		Callable
			.From(() =>
			{
				if (!IsInstanceValid(c) || !c.IsInsideTree())
					return;
				Dictionary<NetworkedObject, object?> previewOldValues = [];

				NetworkedObject first = networkedObjects[0];
				SetInput(property.GetValue(first));
				World root = first.Root;

				// Playtest worlds have no undo history, so edits apply directly.
				CreatorHistory? history = first.Root.CreatorContext?.History;

				// The instance picker selects from the edited world, which a playtest world can't use.
				if (history == null && input is InstanceProperty)
					c.ProcessMode = ProcessModeEnum.Disabled;

				if (input is ColorProperty clr)
				{
					foreach (NetworkedObject item in networkedObjects)
						previewOldValues[item] = property.GetValue(item);

					clr.PreviewChanged += val =>
					{
						foreach (NetworkedObject item in networkedObjects)
						{
							property.SetValue(item, val);
						}
					};
				}

				NetworkedObject target = networkedObjects[0];

				Action<string> handler = (propName) =>
				{
					if (propName == property.Name && IsInstanceValid((Node)input))
					{
						object? value = property.GetValue(target);
						SetInput(value);
					}
				};

				PropertyConnection connection = new()
				{
					Target = target,
					Input = input,
					Property = property,
					Handler = handler,
				};

				target.PropertyChanged.Connect(handler);

				if (_gameToConnections.TryGetValue(root, out List<PropertyConnection>? connections))
				{
					connections.Add(connection);
				}

				void valueChanged(object? val)
				{
					if (history == null)
					{
						foreach (NetworkedObject item in networkedObjects)
						{
							if (!item.IsDeleted)
								property.SetValue(item, val);
						}
						previewOldValues.Clear();
						SetInput(val);
						return;
					}

					Dictionary<NetworkedObject, object?> oldValues;

					if (input is ColorProperty && previewOldValues.Count > 0)
					{
						oldValues = new(previewOldValues);
						previewOldValues.Clear();
					}
					else
					{
						oldValues = [];
						foreach (NetworkedObject item in networkedObjects)
							oldValues[item] = property.GetValue(item);
					}

					history.NewAction($"Change property {property.Name}");
					history.AddDoCallback(
						new(
							(_) =>
							{
								foreach (NetworkedObject item in networkedObjects)
								{
									property.SetValue(item, val);
								}
								SetInput(val);
							}
						)
					);

					history.AddUndoCallback(
						new(
							(_) =>
							{
								foreach (NetworkedObject item in networkedObjects)
								{
									property.SetValue(item, oldValues[item]);
								}
								SetInput(oldValues[networkedObjects[0]]);
							}
						)
					);

					history.CommitAction();
				}

				input.ValueChanged += valueChanged;
				t.Pasted += valueChanged;
			})
			.CallDeferred();

		return container;
	}
}
