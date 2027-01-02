// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Globalization;
using Instance = BrickVerse.Datamodel.Instance;
using Godot;

namespace BrickVerse.Creator.UI;

public partial class PropertiesView : Control
{
	public VBoxContainer PropertiesContainer = null!;
	public InstanceTagView TagsView = null!;
	private LineEdit _search = null!;
	private Label _filterStatus = null!;
	private Label _name = null!;
	private Label _type = null!;
	private PanelContainer _summary = null!;
	private VBoxContainer _attributes = null!;
	private Instance? _target;
	private string _lastFilter = "";
	private int _lastChildCount = -1;

	public override void _EnterTree()
	{
		PropertiesContainer = GetNode<VBoxContainer>("Properties/Scroll/Margin/Container");
		_search = GetNode<LineEdit>("Properties/Search");
		_filterStatus = GetNode<Label>("Properties/FilterStatus");
		if (!_search.HasNode("SearchGlyph"))
		{
			_search.TextChanged += _ => ApplyPropertyFilter();
			_search.Ready += () => CreatorSearch.Configure(_search);
		}
		TagsView = GetNode<InstanceTagView>("Tags");
		_summary = GetNode<PanelContainer>("Properties/Selection");
		_name = _summary.GetNode<Label>("Row/Info/Name");
		_type = _summary.GetNode<Label>("Row/Info/Type");
		_attributes = GetNode<VBoxContainer>("Attributes");
		base._EnterTree();
	}

	public void SetSelection(List<Instance> targets)
	{
		if (_target != null)
			_target.AttributeChanged.Disconnect(OnAttributeChanged);
		_target = targets.Count == 1 ? targets[0] : null;
		_summary.Visible = targets.Count > 0;
		_summary.GetNode<TextureRect>("Row/Icon").Texture = _target == null
			? GD.Load<Texture2D>("res://assets/textures/creator/lucide/layers.svg")
			: BrickVerse.Creator.Managers.CreatorIconRegistry.Resolve(_target);
		_name.Text = _target?.Name ?? $"{targets.Count} selected";
		_type.Text = _target?.ClassName ?? "Multiple instances";
		if (_target != null)
			_target.AttributeChanged.Connect(OnAttributeChanged);
		RefreshAttributes();
	}

	private void OnAttributeChanged(string name) => Callable.From(RefreshAttributes).CallDeferred();

	private void RefreshAttributes()
	{
		if (!IsInsideTree())
			return;
		foreach (Node child in _attributes.GetChildren())
			child.QueueFree();
		if (_target == null)
		{
			_attributes.AddChild(new Label { Text = "Select one instance to edit attributes." });
			return;
		}

		var target = _target;
		var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
		var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		_attributes.AddChild(scroll);
		scroll.AddChild(rows);
		foreach (var (key, value) in target.GetAttributes())
		{
			var row = new HBoxContainer();
			row.AddChild(new Label { Text = key, SizeFlagsHorizontal = SizeFlags.ExpandFill });
			var input = new LineEdit
			{
				Text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
				SizeFlagsHorizontal = SizeFlags.ExpandFill,
				Editable = value is string or bool or int or long or float or double,
			};
			input.TextSubmitted += text =>
			{
				try
				{
					ChangeAttribute(target, key, Convert.ChangeType(text, value!.GetType(), CultureInfo.InvariantCulture));
				}
				catch (Exception ex)
				{
					input.TooltipText = ex.Message;
					input.Text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
				}
			};
			row.AddChild(input);
			var remove = new Button { Text = "×", TooltipText = "Remove attribute" };
			remove.Pressed += () => ChangeAttribute(target, key, null);
			row.AddChild(remove);
			rows.AddChild(row);
		}
		var create = new HBoxContainer();
		var name = new LineEdit { PlaceholderText = "Attribute name", SizeFlagsHorizontal = SizeFlags.ExpandFill, MaxLength = 100 };
		var add = new Button { Text = "Add", ThemeTypeVariation = "CreatorPrimaryButton" };
		add.Pressed += () =>
		{
			string key = name.Text.Trim();
			if (key.Length > 0 && target.GetAttribute(key) == null)
				ChangeAttribute(target, key, "");
		};
		create.AddChild(name);
		create.AddChild(add);
		_attributes.AddChild(create);
	}

	private static void ChangeAttribute(Instance target, string name, object? value)
	{
		var old = target.GetAttribute(name);
		if (Equals(old, value))
			return;
		var history = target.Root.CreatorContext?.History;
		if (history == null)
		{
			target.SetAttribute(name, value);
			return;
		}
		history.NewAction($"Change attribute {name}");
		history.AddDoCallback(new(_ => target.SetAttribute(name, value)));
		history.AddUndoCallback(new(_ => target.SetAttribute(name, old)));
		history.CommitAction();
	}

	public override void _ExitTree()
	{
		if (_target != null)
			_target.AttributeChanged.Disconnect(OnAttributeChanged);
	}

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		if (
			IsVisibleInTree()
			&& @event
				is InputEventKey { Pressed: true, Echo: false, CtrlPressed: true, Keycode: Key.F }
		)
		{
			_search.GrabFocus();
			_search.SelectAll();
			GetViewport().SetInputAsHandled();
		}
		base._UnhandledKeyInput(@event);
	}

	public override void _Process(double delta)
	{
		// Property controls are rebuilt after selection changes. Reapply the active
		// filter when that happens without coupling the builder to this view.
		if (_lastChildCount != PropertiesContainer.GetChildCount())
			ApplyPropertyFilter();
	}

	private void ApplyPropertyFilter()
	{
		string query = _search.Text.Trim();
		_lastFilter = query;
		_lastChildCount = PropertiesContainer.GetChildCount();
		Godot.Collections.Array<Node> children = PropertiesContainer.GetChildren();
		int visibleFields = 0;
		for (int i = 0; i < children.Count; i++)
		{
			if (
				children[i] is not PanelContainer header
				|| i + 1 >= children.Count
				|| children[i + 1] is not VBoxContainer fields
			)
				continue;
			bool sectionMatches = query.Length == 0 || ContainsLabel(header, query);
			int sectionVisible = 0;
			foreach (Node field in fields.GetChildren())
			{
				bool fieldMatches = sectionMatches || ContainsLabel(field, query);
				if (field is Control control)
					control.Visible = fieldMatches;
				if (fieldMatches)
					sectionVisible++;
			}
			header.Visible = sectionVisible > 0;
			fields.Visible = sectionVisible > 0 && (query.Length > 0 || !Properties.IsFolded(header.Name));
			visibleFields += sectionVisible;
		}
		_filterStatus.Visible = query.Length > 0;
		_filterStatus.Text =
			visibleFields == 0
				? $"No properties match “{query}”"
				: $"{visibleFields} matching propert{(visibleFields == 1 ? "y" : "ies")}";
	}

	private static bool ContainsLabel(Node node, string query)
	{
		if (
			node is Label label
			&& label.Text.Contains(query, System.StringComparison.OrdinalIgnoreCase)
		)
			return true;
		foreach (Node child in node.GetChildren())
			if (ContainsLabel(child, query))
				return true;
		return false;
	}
}
