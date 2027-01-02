// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using BrickVerse.Datamodel;
using Godot;

namespace BrickVerse.Creator.UI;

/// <summary>Standalone avatar rig used to preview unpublished UGC.</summary>
internal sealed partial class UgcPreview : SubViewportContainer
{
	private const float DefaultDistance = 12f;
	private static readonly Vector3 DefaultTarget = new(0, 0.4f, 0);

	private readonly SubViewport _viewport = new() { OwnWorld3D = true, Msaa3D = Viewport.Msaa.Msaa4X };
	private readonly Camera3D _camera = new() { Fov = 35, Near = 0.05f };
	private BrickversianModel? _rig;
	private Node3D? _accessory;
	private Vector3 _accessoryLocal;
	private BrickversianModel.CharacterAttachmentEnum _attachment;
	private Transform3D _attachmentRest;
	private bool _hasRest;
	private float _yaw;
	private float _pitch;
	private float _distance = DefaultDistance;

	/// <summary>Raised with the movement, in rig units, while the accessory is dragged.</summary>
	public event Action<Vector3>? Dragged;

	public override void _Ready()
	{
		Stretch = true;
		SizeFlagsHorizontal = SizeFlags.ExpandFill;
		SizeFlagsVertical = SizeFlags.ExpandFill;
		CustomMinimumSize = new(320, 360);
		AddChild(_viewport);

		var environment = new Godot.Environment
		{
			BackgroundMode = Godot.Environment.BGMode.Color,
			BackgroundColor = new Color("2B2E36"),
			AmbientLightSource = Godot.Environment.AmbientSource.Color,
			AmbientLightColor = Colors.White,
			AmbientLightEnergy = 0.55f,
		};
		_viewport.AddChild(new WorldEnvironment { Environment = environment });
		_viewport.AddChild(new DirectionalLight3D { RotationDegrees = new(-35, 30, 0) });
		_viewport.AddChild(_camera);
		UpdateCamera();

		_rig = new BrickversianModel();
		_viewport.AddChild(_rig.GDNode);
		_rig.InitEntry();
		_rig.Position = Vector3.Zero;
	}

	public override void _ExitTree()
	{
		_rig?.Delete();
		_rig = null;
	}

	public void SetTexture(string marketplaceType, Image image)
	{
		_rig?.SetPreviewTexture(marketplaceType, ImageTexture.CreateFromImage(image));
	}

	/// <summary>Shows a mesh as it appears when equipped. The node is owned by the preview.</summary>
	public void SetAccessory(Node3D accessory)
	{
		_accessory?.QueueFree();
		_accessory = accessory;
		_viewport.AddChild(accessory);
		accessory.Scale = Vector3.One * Datamodel.Mesh.ImportedAssetScale;
		accessory.Position = _accessoryLocal;
	}

	public void PlaceAccessory(Vector3 local, BrickversianModel.CharacterAttachmentEnum attachment)
	{
		if (attachment != _attachment)
			_hasRest = false;
		_attachment = attachment;
		_accessoryLocal = local;
	}

	public Vector3 AttachmentPosition(BrickversianModel.CharacterAttachmentEnum attachment) =>
		_rig?.GetNode3DAttachment(attachment).GlobalPosition ?? DefaultTarget;

	public string[] GetAnimations()
	{
		List<string> names = [];
		if (FindAnimationPlayer() is AnimationPlayer player)
			names.AddRange(player.GetAnimationList());
		return [.. names];
	}

	/// <summary>Plays a rig animation to test the fit; an empty name restores the rest pose.</summary>
	public void PlayAnimation(string name)
	{
		if (_rig == null || FindAnimationPlayer() is not AnimationPlayer player)
			return;
		_rig.SetAnimationOverrideTo(name.Length > 0);
		if (name.Length == 0)
		{
			player.Stop();
			return;
		}
		player.GetAnimation(name).LoopMode = Animation.LoopModeEnum.Linear;
		player.Play(name);
	}

	private AnimationPlayer? FindAnimationPlayer()
	{
		if (_rig == null)
			return null;
		var players = _rig.GDNode.FindChildren("*", "AnimationPlayer", true, false);
		return players.Count > 0 ? players[0] as AnimationPlayer : null;
	}

	public void SetView(float yawDegrees, float pitchDegrees = 0)
	{
		_yaw = Mathf.DegToRad(yawDegrees);
		_pitch = Mathf.DegToRad(pitchDegrees);
		UpdateCamera();
	}

	public override void _Process(double delta)
	{
		if (_accessory == null || _rig == null)
			return;

		// Mirrors Accessory.Process: keep the equipped offset while the bone moves.
		Transform3D current = _rig.GetNode3DAttachment(_attachment).GlobalTransform;
		if (!_hasRest)
		{
			_attachmentRest = current;
			_hasRest = true;
		}
		Basis rotation =
			current.Basis.Orthonormalized() * _attachmentRest.Basis.Orthonormalized().Inverse();
		_accessory.GlobalTransform = new Transform3D(
			rotation.Scaled(Vector3.One * Datamodel.Mesh.ImportedAssetScale),
			current.Origin + rotation * (_accessoryLocal - _attachmentRest.Origin)
		);
	}

	public override void _GuiInput(InputEvent input)
	{
		switch (input)
		{
			case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp }:
				_distance = Mathf.Max(3, _distance * 0.9f);
				break;
			case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown }:
				_distance = Mathf.Min(30, _distance * 1.1f);
				break;
			case InputEventMouseMotion motion when motion.ButtonMask != 0:
				if (_accessory != null && motion.ButtonMask.HasFlag(MouseButtonMask.Left))
				{
					float perPixel =
						2 * _distance * Mathf.Tan(Mathf.DegToRad(_camera.Fov / 2)) / Math.Max(1, Size.Y);
					Basis view = _camera.Basis;
					Dragged?.Invoke((view.X * motion.Relative.X - view.Y * motion.Relative.Y) * perPixel);
				}
				else
				{
					_yaw -= motion.Relative.X * 0.01f;
					_pitch = Mathf.Clamp(_pitch - motion.Relative.Y * 0.01f, -1.4f, 1.4f);
				}
				break;
			default:
				return;
		}
		UpdateCamera();
		AcceptEvent();
	}

	private void UpdateCamera()
	{
		var rotation = Basis.FromEuler(new Vector3(_pitch, _yaw, 0));
		_camera.Transform = new Transform3D(rotation, DefaultTarget + rotation.Z * _distance);
	}
}
