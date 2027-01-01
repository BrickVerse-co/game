// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;

namespace BrickVerse.Creator.UI;

public partial class CreatorResponsiveLayout : Node
{
	private const float MenuHeight = 40;
	private const float RibbonHeight = 48;
	private const float DocumentHeight = 33;

	private Viewport _viewport = null!;
	private Control _ribbon = null!;
	private Control _workspaceBackground = null!;
	private Control _splitter = null!;
	private Control? _colorPicker;

	public override void _Ready()
	{
		Node gui = GetParent();
		_viewport = GetViewport();
		_ribbon = gui.GetNode<Control>("Ribbon");
		_workspaceBackground = gui.GetNode<Control>("WorkspaceBackground");
		_splitter = gui.GetNode<Control>("Splitter");
		_colorPicker = gui.GetNodeOrNull<Control>("ColorPicker");

		_viewport.SizeChanged += QueueLayoutUpdate;
		GetParent<Control>().Resized += QueueLayoutUpdate;
		CallDeferred(MethodName.UpdateLayout);
	}

	public override void _ExitTree()
	{
		GetParent<Control>().Resized -= QueueLayoutUpdate;
		if (GodotObject.IsInstanceValid(_viewport))
			_viewport.SizeChanged -= QueueLayoutUpdate;
	}

	private void QueueLayoutUpdate()
	{
		CallDeferred(MethodName.UpdateLayout);
	}

	private void UpdateLayout()
	{
		_ribbon.OffsetTop = MenuHeight;
		_ribbon.OffsetBottom = MenuHeight + RibbonHeight;
		float workspaceTop = _ribbon.OffsetBottom + DocumentHeight;
		Control rail = GetNode<Control>("../DockRail");
		float width = GetParent<Control>().Size.X;
		rail.Visible = true;
		GetNode<Control>("../DocumentBar").OffsetLeft = 0;
		var tasks = _ribbon.GetNode<Control>("Layout/TaskTabs");
		tasks.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
		tasks.CustomMinimumSize = Vector2.Zero;
		var actions = _ribbon.GetNode<Control>("Layout/WorkspaceActions");
		actions.Visible = width >= 1120;
		var home = tasks.GetNode<HBoxContainer>("Home/Margin/Buttons");
		foreach (Node child in home.GetChildren())
		{
			if (child is not Button button || button.Icon == null)
				continue;
			if (!button.HasMeta("full_label"))
			{
				button.SetMeta("full_label", button.Text);
				button.SetMeta("full_width", button.CustomMinimumSize.X);
				if (string.IsNullOrEmpty(button.TooltipText))
					button.TooltipText = button.Text;
			}
			bool compact = width < (actions.Visible ? 1540 : 1330);
			button.Text = compact ? "" : button.GetMeta("full_label").AsString();
			button.IconAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
			button.CustomMinimumSize = new(compact ? 34 : button.GetMeta("full_width").AsSingle(), 34);
		}
		actions.CustomMinimumSize = new(width >= 1550 ? 264 : 0, 0);
		var play = _ribbon.GetNode<HBoxContainer>("Layout/Play");
		play.GetNode<Control>("PlayAtCam").CustomMinimumSize = new(30, 30);
		rail.OffsetTop = workspaceTop;
		_splitter.OffsetLeft = 48;
		_workspaceBackground.OffsetTop = workspaceTop;
		_splitter.OffsetTop = workspaceTop;
		if (_colorPicker != null)
			_colorPicker.OffsetTop = workspaceTop;
	}
}
