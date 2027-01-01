// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using BrickVerse.Datamodel;
using Godot;

namespace BrickVerse.Client.UI;

public partial class SpatialUIBase : Sprite3D
{
	public override void _Process(double delta)
	{
		var world = GetViewport().GetNodeOrNull<ClientEntry>("Client")?.Root ?? World.Current;
		if (world == null)
		{
			Visible = false;
			return;
		}
		Camera? cam = world.Environment.CurrentCamera;

		if (cam != null)
		{
			Visible =
				(cam.Position - GlobalPosition).Length()
				< world.CoreUI.ChatBubbleRenderDistance;
		}
	}
}
