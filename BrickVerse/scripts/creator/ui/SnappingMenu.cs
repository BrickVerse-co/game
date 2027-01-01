// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using BrickVerse.Creator.Settings;
using BrickVerse.Datamodel.Creator;
using Godot;

namespace BrickVerse.Creator.UI;

public partial class SnappingMenu : Control
{
	[Export]
	private CheckBox _moveCheck = null!;

	[Export]
	private SpinBox _moveValue = null!;

	[Export]
	private CheckBox _rotateCheck = null!;

	[Export]
	private SpinBox _rotateValue = null!;
	private bool _initializing;

	public override void _Ready()
	{
		_moveValue.ValueChanged += MoveValueChanged;
		_rotateValue.ValueChanged += RotateValueChanged;

		_moveCheck.Toggled += MoveCheckToggled;
		_rotateCheck.Toggled += RotateCheckToggled;

		_initializing = true;
		_moveCheck.ButtonPressed = CreatorSettingsService.Instance.Get<bool>(
			CreatorSettingKeys.Interface.MoveSnapEnabled
		);
		_moveValue.Value = CreatorSettingsService.Instance.Get<float>(
			CreatorSettingKeys.Interface.MoveSnapStep
		);
		_rotateCheck.ButtonPressed = CreatorSettingsService.Instance.Get<bool>(
			CreatorSettingKeys.Interface.RotateSnapEnabled
		);
		_rotateValue.Value = CreatorSettingsService.Instance.Get<float>(
			CreatorSettingKeys.Interface.RotateSnapStep
		);
		_initializing = false;
		var magnet = new Button
		{
			Icon = GD.Load<Texture2D>("res://assets/textures/creator/lucide/magnet.svg"),
			ThemeTypeVariation = "CreatorIconButton", ToggleMode = true,
			TooltipText = "Toggle move and rotation snapping", CustomMinimumSize = new(23, 30),
			IconAlignment = HorizontalAlignment.Center,
		};
		AddChild(magnet);
		MoveChild(magnet, 0);
		void Sync() => magnet.SetPressedNoSignal(_moveCheck.ButtonPressed && _rotateCheck.ButtonPressed);
		magnet.Toggled += enabled =>
		{
			_moveCheck.ButtonPressed = enabled;
			_rotateCheck.ButtonPressed = enabled;
		};
		_moveCheck.Toggled += _ => Sync();
		_rotateCheck.Toggled += _ => Sync();
		Sync();
		AddPicker(_moveCheck, _moveValue, [0.01, 0.05, 0.1, 0.2, 0.25, 0.5, 1, 2, 4, 8], "");
		AddPicker(_rotateCheck, _rotateValue, [1, 5, 10, 15, 22.5, 30, 45, 60, 90, 180], "°");

		base._Ready();
	}

	private static void AddPicker(CheckBox check, SpinBox value, double[] steps, string suffix)
	{
		check.Hide();
		value.Hide();
		var picker = new OptionButton
		{
			CustomMinimumSize = new(70, 30), FitToLongestItem = false,
			TooltipText = check.TooltipText, ClipText = true,
		};
		picker.AddItem("Off");
		foreach (double step in steps)
			picker.AddItem(step.ToString("0.###") + suffix);
		picker.AddItem("Custom…");
		value.GetParent().AddChild(picker);
		void Refresh()
		{
			int match = System.Array.FindIndex(steps, step => Mathf.IsEqualApprox(value.Value, step));
			picker.Select(!check.ButtonPressed ? 0 : match < 0 ? steps.Length + 1 : match + 1);
			if (match < 0 && check.ButtonPressed)
				picker.Text = value.Value.ToString("0.###") + suffix;
		}
		picker.ItemSelected += index =>
		{
			if (index == steps.Length + 1)
			{
				picker.Hide();
				value.Show();
				value.GetLineEdit().GrabFocus();
				value.GetLineEdit().SelectAll();
				return;
			}
			if (index > 0)
				value.Value = steps[index - 1];
			check.ButtonPressed = index > 0;
			Refresh();
		};
		value.GetLineEdit().FocusExited += () =>
		{
			value.Hide();
			picker.Show();
			check.ButtonPressed = true;
			Refresh();
		};
		value.ValueChanged += _ => Refresh();
		check.Toggled += _ => Refresh();
		Refresh();
	}

	private void MoveCheckToggled(bool toggledOn)
	{
		if (_initializing)
			return;
		CreatorSettingsService.Instance.Set(
			CreatorSettingKeys.Interface.MoveSnapEnabled,
			toggledOn
		);
		CreatorService.Interface.MoveSnapEnabled = toggledOn;
	}

	private void RotateCheckToggled(bool toggledOn)
	{
		if (_initializing)
			return;
		CreatorSettingsService.Instance.Set(
			CreatorSettingKeys.Interface.RotateSnapEnabled,
			toggledOn
		);
		CreatorService.Interface.RotateSnapEnabled = toggledOn;
	}

	private void MoveValueChanged(double value)
	{
		if (_initializing)
			return;
		CreatorSettingsService.Instance.Set(
			CreatorSettingKeys.Interface.MoveSnapStep,
			(float)value
		);
		CreatorService.Interface.UserMoveSnapping = (float)value;
	}

	private void RotateValueChanged(double value)
	{
		if (_initializing)
			return;
		CreatorSettingsService.Instance.Set(
			CreatorSettingKeys.Interface.RotateSnapStep,
			(float)value
		);
		CreatorService.Interface.UserRotateSnapping = (float)value;
	}
}
