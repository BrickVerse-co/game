// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;

namespace BrickVerse.Client.UI;

public partial class UIMenuTabButton : Button
{
	[Export]
	public UIGameMenu.GameMenuViewEnum SwitchTo;

	public override void _Ready()
	{
		CoreUIRoot.For(this).GameMenu.RegisterTabButton(this);
		CoreUIRoot.For(this).GameMenu.ViewChanged += OnViewChanged;
		base._Ready();
	}

	public override void _Pressed()
	{
		CoreUIRoot.For(this).GameMenu.SwitchView(SwitchTo);
		base._Pressed();
	}

	private void OnViewChanged(UIGameMenu.GameMenuViewEnum @enum)
	{
		SetPressedNoSignal(@enum == SwitchTo);
	}
}
