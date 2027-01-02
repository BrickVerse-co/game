// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using Godot;

namespace BrickVerse.Creator.UI;

internal sealed partial class PixelCanvas : Control
{
	public const int Limit = 1024;
	public enum Tool { Pencil, Eraser, Line, Rectangle, Box, Ellipse, Fill, Pick }

	public Tool SelectedTool { get; set; }
	public int BrushSize { get; set; } = 1;
	public bool Mirror { get; set; }
	/// <summary>Left and right pixel columns that mirror each other add up to this.</summary>
	public int? MirrorSum { get; set; }
	/// <summary>Reference drawn under the painting; it is never saved.</summary>
	public Texture2D? Guide { get; set; }
	public float GuideOpacity { get; set; } = 0.6f;
	/// <summary>When set, painting is limited to these areas.</summary>
	public IReadOnlyList<Rect2I>? Mask { get; set; }
	public Color Ink { get; set; } = new("4B8CFF");
	public bool Grid { get; set; } = true;
	public Image Picture => _history[_index];
	public bool CanUndo => _index > 0;
	public bool CanRedo => _index + 1 < _history.Count;
	public bool Dirty => Picture != _saved;
	public event Action? Changed;
	public event Action<Color>? ColorPicked;
	public event Action<int>? ZoomChanged;

	private readonly List<Image> _history = [];
	private int _index;
	private Image? _saved;
	private ImageTexture _texture = null!;
	private ImageTexture _checker = null!;
	private Vector2I? _last;
	private Color _stroke;
	private bool _startedStroke;
	private Vector2I? _shapeStart;
	private int _zoom = 1;

	public int Zoom
	{
		get => _zoom;
		set
		{
			_zoom = value;
			CustomMinimumSize = (Vector2)Picture.GetSize() * value;
			ZoomChanged?.Invoke(value);
			QueueRedraw();
		}
	}

	private Vector2 Origin => ((Size - CustomMinimumSize) / 2).Floor();

	public override void _Ready()
	{
		SizeFlagsHorizontal = SizeFlags.ExpandFill;
		SizeFlagsVertical = SizeFlags.ExpandFill;
		TextureFilter = TextureFilterEnum.Nearest;
		TextureRepeat = TextureRepeatEnum.Enabled;
		MouseDefaultCursorShape = CursorShape.Cross;
		var background = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
		background.Fill(new Color("B8BBC2"));
		background.FillRect(new Rect2I(0, 0, 8, 8), new Color("E8E9EC"));
		background.FillRect(new Rect2I(8, 8, 8, 8), new Color("E8E9EC"));
		_checker = ImageTexture.CreateFromImage(background);
	}

	public void Reset(Image image)
	{
		_history.Clear();
		_history.Add(image);
		_index = 0;
		_saved = image;
		_last = null;
		_texture = ImageTexture.CreateFromImage(image);
		Zoom = Math.Clamp(512 / Math.Max(image.GetWidth(), image.GetHeight()), 1, 32);
		Changed?.Invoke();
	}

	public void MarkSaved()
	{
		_last = null;
		_saved = Picture;
		Changed?.Invoke();
	}

	public void Undo()
	{
		if (CanUndo)
			Restore(_index - 1);
	}

	public void Redo()
	{
		if (CanRedo)
			Restore(_index + 1);
	}

	private void Restore(int index)
	{
		_last = null;
		_index = index;
		Refresh();
	}

	private void Refresh()
	{
		_texture.Update(Picture);
		QueueRedraw();
		Changed?.Invoke();
	}

	public override void _Draw()
	{
		if (_texture == null)
			return;

		var bounds = new Rect2(Origin, CustomMinimumSize);
		DrawTextureRect(_checker, bounds, true);
		if (Guide != null)
			DrawTextureRect(Guide, bounds, false, new Color(1, 1, 1, GuideOpacity));
		DrawTextureRect(_texture, bounds, false);
		if (!Grid || Zoom < 6)
			return;

		var line = new Color(0, 0, 0, 0.2f);
		for (int x = Zoom; x < bounds.Size.X; x += Zoom)
			DrawLine(bounds.Position + new Vector2(x, 0), bounds.Position + new Vector2(x, bounds.Size.Y), line);
		for (int y = Zoom; y < bounds.Size.Y; y += Zoom)
			DrawLine(bounds.Position + new Vector2(0, y), bounds.Position + new Vector2(bounds.Size.X, y), line);
	}

	public override void _GuiInput(InputEvent input)
	{
		if (input is not InputEventMouse mouse)
			return;

		if (mouse is InputEventMouseMotion pan && pan.ButtonMask.HasFlag(MouseButtonMask.Middle)
			&& GetParent() is ScrollContainer scroll)
		{
			scroll.ScrollHorizontal -= (int)pan.Relative.X;
			scroll.ScrollVertical -= (int)pan.Relative.Y;
			AcceptEvent();
			return;
		}
		if (mouse is InputEventMouseButton { Pressed: true, CtrlPressed: true } wheel
			&& wheel.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
		{
			Zoom = Math.Clamp(Zoom + (wheel.ButtonIndex == MouseButton.WheelUp ? 1 : -1), 1, 32);
			AcceptEvent();
			return;
		}

		var pixel = (Vector2I)((mouse.Position - Origin) / Zoom).Floor();
		bool inside = new Rect2I(Vector2I.Zero, Picture.GetSize()).HasPoint(pixel);
		if (mouse is InputEventMouseButton button && button.ButtonIndex is MouseButton.Left or MouseButton.Right)
		{
			_last = null;
			_shapeStart = null;
			_startedStroke = false;
			if (button.Pressed && inside)
				Begin(pixel, button.ButtonIndex == MouseButton.Right);
			AcceptEvent();
		}
		else if (mouse is InputEventMouseMotion drag && _shapeStart is Vector2I anchor)
		{
			if (drag.ButtonMask == 0)
			{
				_shapeStart = null;
				return;
			}
			Picture.CopyFrom(_history[_index - 1]);
			DrawShape(anchor, pixel);
			Refresh();
			AcceptEvent();
		}
		else if (mouse is InputEventMouseMotion motion && _last is Vector2I start)
		{
			if (motion.ButtonMask == 0 || !inside)
			{
				_last = null;
				return;
			}
			if (start == pixel)
				return;
			if (!_startedStroke)
				SaveSnapshot();
			DrawStroke(start, pixel);
			_last = pixel;
			Refresh();
			AcceptEvent();
		}
	}

	private void Begin(Vector2I point, bool erase)
	{
		Color current = Picture.GetPixelv(point);
		if (!erase && SelectedTool == Tool.Pick)
		{
			Ink = current;
			ColorPicked?.Invoke(current);
			return;
		}

		_stroke = erase || SelectedTool == Tool.Eraser ? Colors.Transparent : Ink;
		if (!erase && SelectedTool == Tool.Fill)
		{
			if (current.ToRgba32() == _stroke.ToRgba32() || !CanPaint(point))
				return;
			SaveSnapshot();
			Fill(point, current);
			if (Mirror && MirrorPoint(point) is var other && CanPaint(other)
				&& Picture.GetPixelv(other).ToRgba32() != _stroke.ToRgba32())
				Fill(other, Picture.GetPixelv(other));
		}
		else if (!erase && SelectedTool is Tool.Line or Tool.Rectangle or Tool.Box or Tool.Ellipse)
		{
			SaveSnapshot();
			_shapeStart = point;
			DrawShape(point, point);
		}
		else
		{
			if (BrushSize == 1 && !Mirror && current.ToRgba32() == _stroke.ToRgba32())
			{
				_last = point;
				return;
			}
			SaveSnapshot();
			Stamp(point);
			_last = point;
		}
		Refresh();
	}

	/// <summary>Composites an image into an area of the painting as a single undo step.</summary>
	public void Place(Image image, Rect2I area)
	{
		var copy = (Image)image.Duplicate();
		copy.Convert(Image.Format.Rgba8);
		copy.Resize(area.Size.X, area.Size.Y);
		SaveSnapshot();
		Picture.BlendRect(copy, new Rect2I(Vector2I.Zero, area.Size), area.Position);
		Refresh();
	}

	private Vector2I MirrorPoint(Vector2I point) =>
		new((MirrorSum ?? Picture.GetWidth() - 1) - point.X, point.Y);

	private bool CanPaint(Vector2I point)
	{
		if (point.X < 0 || point.Y < 0 || point.X >= Picture.GetWidth() || point.Y >= Picture.GetHeight())
			return false;
		if (Mask == null)
			return true;
		foreach (Rect2I area in Mask)
			if (area.HasPoint(point))
				return true;
		return false;
	}

	private void Plot(Vector2I point)
	{
		if (CanPaint(point))
			Picture.SetPixelv(point, _stroke);
		if (Mirror && CanPaint(MirrorPoint(point)))
			Picture.SetPixelv(MirrorPoint(point), _stroke);
	}

	private void Stamp(Vector2I center)
	{
		int start = -(BrushSize / 2);
		float middle = (BrushSize - 1) / 2f;
		float radius = BrushSize * BrushSize / 4f;
		for (int y = 0; y < BrushSize; y++)
			for (int x = 0; x < BrushSize; x++)
				if ((x - middle) * (x - middle) + (y - middle) * (y - middle) <= radius)
					Plot(center + new Vector2I(start + x, start + y));
	}

	private void DrawShape(Vector2I from, Vector2I to)
	{
		var low = new Vector2I(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y));
		var high = new Vector2I(Math.Max(from.X, to.X), Math.Max(from.Y, to.Y));
		switch (SelectedTool)
		{
			case Tool.Line:
				Stamp(from);
				DrawStroke(from, to);
				break;
			case Tool.Box:
				for (int y = low.Y; y <= high.Y; y++)
					for (int x = low.X; x <= high.X; x++)
						Plot(new(x, y));
				break;
			case Tool.Rectangle:
				var corners = new[] { low, new Vector2I(high.X, low.Y), high, new Vector2I(low.X, high.Y), low };
				for (int i = 0; i < 4; i++)
				{
					Stamp(corners[i]);
					DrawStroke(corners[i], corners[i + 1]);
				}
				break;
			case Tool.Ellipse:
				Vector2 centre = (Vector2)(low + high) / 2;
				Vector2 radius = (Vector2)(high - low) / 2;
				int steps = Math.Max(16, (int)(4 * (radius.X + radius.Y)));
				for (int i = 0; i < steps; i++)
				{
					float angle = Mathf.Tau * i / steps;
					Stamp((Vector2I)(centre + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius).Round());
				}
				break;
		}
	}

	private void SaveSnapshot()
	{
		// Store one snapshot per gesture, capped at 32 undo steps.
		_history.RemoveRange(_index + 1, _history.Count - _index - 1);
		_history.Add((Image)Picture.Duplicate());
		if (_history.Count > 33)
			_history.RemoveAt(0);
		_index = _history.Count - 1;
		_startedStroke = true;
	}

	private void DrawStroke(Vector2I start, Vector2I end)
	{
		Vector2I delta = end - start;
		int steps = Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y));
		for (int i = 1; i <= steps; i++)
		{
			var point = ((Vector2)start).Lerp(end, (float)i / steps).Round();
			Stamp((Vector2I)point);
		}
	}

	private void Fill(Vector2I start, Color target)
	{
		var bounds = new Rect2I(Vector2I.Zero, Picture.GetSize());
		var pending = new Stack<Vector2I>();
		pending.Push(start);
		while (pending.TryPop(out Vector2I point))
		{
			if (!bounds.HasPoint(point) || !CanPaint(point) || Picture.GetPixelv(point) != target)
				continue;
			Picture.SetPixelv(point, _stroke);
			pending.Push(point + Vector2I.Left);
			pending.Push(point + Vector2I.Right);
			pending.Push(point + Vector2I.Up);
			pending.Push(point + Vector2I.Down);
		}
	}
}
