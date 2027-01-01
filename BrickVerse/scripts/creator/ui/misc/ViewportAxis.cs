// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;
using Godot;

namespace BrickVerse.Creator.UI;

public partial class ViewportAxis : Control
{
	[Export]
	public WorldContainerOverlay Overlay = null!;

	[Export]
	private Control _speedIndicator = null!;

	[Export]
	private ProgressBar _speedBar = null!;

	private BrickVerse.Datamodel.Camera? _worldCamera = null;
	private Basis _view = Basis.Identity;
	private Vector3 _hover;
	private readonly List<(Vector3 Normal, Vector2[] Polygon)> _faces = [];
	private static readonly Vector3[] Normals =
		[Vector3.Right, Vector3.Left, Vector3.Up, Vector3.Down, Vector3.Back, Vector3.Forward];

	private Vector3 _tweenStart,
		_tweenTarget;
	private float _tweenProgress = 1f;
	private float _speedIndicatorTime;
	private const float _tweenDuration = .2f;
	private const float SpeedIndicatorDuration = 1.5f;
	private const float SpeedIndicatorFadeDuration = .25f;

	private readonly Dictionary<Key, (Vector3 noMod, Vector3 withMod)> KeyToRotation = new()
	{
		{ Key.Kp1, (new Vector3(0, 0, 0), new Vector3(0, 180, 0)) },
		{ Key.Kp3, (new Vector3(0, 90, 0), new Vector3(0, -90, 0)) },
		{ Key.Kp7, (new Vector3(-90, 180, 0), new Vector3(90, 0, 0)) },
	};

	public override void _Ready()
	{
		MouseExited += () => Highlight(Vector3.Zero);
		_speedIndicator.Visible = false;
	}

	public override void _Process(double delta)
	{
		if (_tweenProgress < 1f)
		{
			_tweenProgress = Mathf.Min(_tweenProgress + (float)delta / _tweenDuration, 1f);
			float t = Mathf.SmoothStep(0, 1, _tweenProgress);
			_worldCamera?.Rotation = _tweenStart.Lerp(_tweenTarget, t);
		}

		if (Overlay?.World?.CreatorContext?.Freelook is not { } camera)
			return;
		if (_worldCamera != camera)
		{
			if (_worldCamera != null)
			{
				_worldCamera.MoveSpeedChanged -= ShowMoveSpeed;
			}

			_worldCamera = camera;
			_worldCamera.MoveSpeedChanged += ShowMoveSpeed;
		}

		Basis view = camera.Camera3D.GlobalBasis.Orthonormalized().Transposed();
		if (!_view.IsEqualApprox(view))
		{
			_view = view;
			QueueRedraw();
		}

		if (_speedIndicatorTime > 0f)
		{
			_speedIndicatorTime = Mathf.Max(0f, _speedIndicatorTime - (float)delta);
			float alpha = Mathf.Clamp(_speedIndicatorTime / SpeedIndicatorFadeDuration, 0f, 1f);
			_speedIndicator.Modulate = new Color(1f, 1f, 1f, alpha);
			if (_speedIndicatorTime <= 0f)
			{
				_speedIndicator.Visible = false;
			}
		}
	}

	public override void _ExitTree()
	{
		if (_worldCamera != null)
		{
			_worldCamera.MoveSpeedChanged -= ShowMoveSpeed;
		}
	}

	private void ShowMoveSpeed(float speed)
	{
		_speedBar.Value = 1f + Mathf.Log(speed / 2f) / Mathf.Log(2f);
		_speedIndicator.Modulate = Colors.White;
		_speedIndicator.Visible = true;
		_speedIndicatorTime = SpeedIndicatorDuration + SpeedIndicatorFadeDuration;
	}

	// Draw and hit-test the same projected faces, without a second 3D viewport.
	public override void _Draw()
	{
		DrawStyleBox(GetThemeStylebox("panel", "CreatorViewportOverlay"), new Rect2(Vector2.Zero, Size));
		_faces.Clear();
		Vector2 center = Size / 2;
		Vector2 Project(Vector3 point)
		{
			Vector3 local = _view * point;
			return center + new Vector2(local.X, -local.Y) * 13;
		}
		foreach (var normal in Normals)
		{
			if ((_view * normal).Z <= 0.001f)
				continue;
			var u = normal.Cross(normal.Y == 0 ? Vector3.Up : Vector3.Back);
			var v = normal.Cross(u);
			Vector2[] face = [Project(normal + u + v), Project(normal - u + v),
				Project(normal - u - v), Project(normal + u - v)];
			_faces.Add((normal, face));
			DrawColoredPolygon(face, new Color(normal == _hover ? "53667F" : "232529"));
			for (int i = 0; i < 4; i++)
				DrawLine(face[i], face[(i + 1) % 4], new Color("E7E8EA"), 1.3f, true);
		}
		void Axis(string text, Vector3 direction, string color)
		{
			var pos = Project(direction * 2);
			if (pos.DistanceTo(center) > 19)
				DrawString(GetThemeDefaultFont(), pos + new Vector2(-3, 3), text,
					HorizontalAlignment.Left, -1, 10, new Color(color));
		}
		Axis("X", Vector3.Right, "D18B8B");
		Axis("Y", Vector3.Up, "8FC6A6");
		Axis("Z", Vector3.Back, "B8C9E2");
	}

	private void Highlight(Vector3 normal)
	{
		if (_hover == normal)
			return;
		_hover = normal;
		QueueRedraw();
	}

	public bool HandleInput(InputEvent input)
	{
		if (_worldCamera == null)
			return false;
		if (input is InputEventKey { Pressed: true, Echo: false } key
			&& KeyToRotation.TryGetValue(key.Keycode, out var rotations))
		{
			RotateWorldCamera(key.CtrlPressed ? rotations.withMod : rotations.noMod);
			return true;
		}
		if (!IsVisibleInTree() || input is not InputEventMouse)
			return false;
		var point = GetLocalMousePosition();
		foreach (var (normal, face) in _faces)
		{
			if (!Geometry2D.IsPointInPolygon(point, face))
				continue;
			Highlight(normal);
			if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
			{
				Vector3 up = normal.Y != 0 ? Vector3.Back : Vector3.Up;
				RotateWorldCamera(Basis.LookingAt(-normal, up).GetEuler() * (180f / Mathf.Pi));
				return true;
			}
			return false;
		}
		Highlight(Vector3.Zero);
		return false;
	}

	private static float Shorten(float from, float to)
	{
		float diff = (to - from + 540f) % 360f - 180f;
		return from + diff;
	}

	private void RotateWorldCamera(Vector3 rotation)
	{
		_tweenStart = _worldCamera!.Rotation;
		_tweenTarget = new Vector3(
			Shorten(_tweenStart.X, rotation.X),
			Shorten(_tweenStart.Y, rotation.Y),
			Shorten(_tweenStart.Z, rotation.Z)
		);
		if (_tweenStart == _tweenTarget)
			return;
		_tweenProgress = 0f;
	}
}
