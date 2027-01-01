// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System.Globalization;
using System.Linq;
using BrickVerse.Creator.Properties;
using Godot;

namespace BrickVerse.Creator.UI;

internal sealed partial class InspectorValue : HBoxContainer
{
	private readonly Button _display = new()
	{
		Alignment = HorizontalAlignment.Left, ClipText = true,
		SizeFlagsHorizontal = SizeFlags.ExpandFill, ThemeTypeVariation = "CreatorValueButton",
	};
	private Control _editor = null!;
	private IProperty _input = null!;
	private LineEdit[] _fields = [];

	public void Bind(Control editor, IProperty input)
	{
		_input = input;
		_editor = editor;
		AddChild(_display);
		AddChild(editor);
		_editor.Hide();
		_fields = editor is SpinBox spin
			? [spin.GetLineEdit()]
			: editor.GetChildren().OfType<SpinBox>().Select(box => box.GetLineEdit()).ToArray();
		foreach (var field in _fields)
		{
			field.AddThemeConstantOverride("minimum_character_width", 1);
			field.AddThemeColorOverride("font_color", new Color("E7E8EA"));
			field.FocusExited += () => Callable.From(Finish).CallDeferred();
			field.TextSubmitted += _ => _display.GrabFocus();
		}
		_display.Pressed += () =>
		{
			_display.Hide();
			_editor.Show();
			_fields[0].GrabFocus();
			_fields[0].SelectAll();
		};
	}

	private void Finish()
	{
		if (!IsInsideTree() || _fields.Any(field => field.HasFocus()))
			return;
		_editor.Hide();
		_display.Show();
		Refresh();
	}

	public void Refresh()
	{
		static string Number(float n) => n.ToString("0.######", CultureInfo.InvariantCulture);
		_display.Text = _input.GetValue() switch
		{
			Vector3 v => $"{Number(v.X)}, {Number(v.Y)}, {Number(v.Z)}",
			Vector2 v => $"{Number(v.X)}, {Number(v.Y)}",
			float n => Number(n),
			var value => value?.ToString() ?? "",
		};
		_display.TooltipText = _display.Text;
	}
}
