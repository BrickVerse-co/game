// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Reflection;
using BrickVerse.Datamodel;
using BrickVerse.Attributes;
using Godot;

namespace BrickVerse.Creator.Properties;

public sealed partial class EnumProperty : OptionButton, IProperty<int>
{
	private int _value;

	public int Value
	{
		get => _value;
		set
		{
			_value = value;
			Refresh();
		}
	}

	public Type PropertyType { get; set; } = null!;

	public event Action<object?>? ValueChanged;

	private PopupMenu _popup = null!;

	public object? GetValue()
	{
		return Value;
	}

	public void SetValue(object? value)
	{
		if (value == null)
			return;
		Value = _popup.GetItemIndex((int)value);
	}

	public void Refresh()
	{
		Selected = Value;
	}

	public override void _Ready()
	{
		CreatorEnumOptionsAttribute? options =
			PropertyType.GetCustomAttribute<CreatorEnumOptionsAttribute>();
		string[] enums = Enum.GetNames(PropertyType);

		_popup = GetPopup();

		if (options != null)
		{
			switch (options.SortOption)
			{
				case EnumSortOption.Alphabetical:
					Array.Sort(enums);
					break;
			}
		}

		foreach (string name in enums)
		{
			int id = (int)Enum.Parse(PropertyType, name);
			if (PropertyType == typeof(Part.PartMaterialEnum) || PropertyType == typeof(Part.ShapeEnum))
			{
				AddIconItem(PartThumbnails.Get(this, PropertyType == typeof(Part.PartMaterialEnum), name), name.Capitalize(), id);
				AddThemeConstantOverride("icon_max_width", 18);
				FitToLongestItem = false;
				ClipText = true;
				_popup.AddThemeConstantOverride("v_separation", 6);
			}
			else AddItem(name, id);
		}

		Refresh();

		_popup.IdPressed += value =>
		{
			ValueChanged?.Invoke((int)value);
		};
	}
}
