// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using Godot;

namespace BrickVerse.Creator.UI;

internal sealed partial class PixelCanvas : Control
{
	public const int Limit = 512;
	public enum Tool { Pencil, Eraser, Fill, Pick }

	public Tool SelectedTool { get; set; }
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

		var pixel = (Vector2I)((mouse.Position - Origin) / Zoom).Floor();
		bool inside = new Rect2I(Vector2I.Zero, Picture.GetSize()).HasPoint(pixel);
		if (mouse is InputEventMouseButton button && button.ButtonIndex is MouseButton.Left or MouseButton.Right)
		{
			_last = null;
			_startedStroke = false;
			if (button.Pressed && inside)
				Begin(pixel, button.ButtonIndex == MouseButton.Right);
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
		bool fill = !erase && SelectedTool == Tool.Fill;
		if (current.ToRgba32() == _stroke.ToRgba32())
		{
			if (!fill)
				_last = point;
			return;
		}

		SaveSnapshot();
		if (fill)
			Fill(point, current);
		else
		{
			Picture.SetPixelv(point, _stroke);
			_last = point;
		}
		Refresh();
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
			Picture.SetPixelv((Vector2I)point, _stroke);
		}
	}

	private void Fill(Vector2I start, Color target)
	{
		var bounds = new Rect2I(Vector2I.Zero, Picture.GetSize());
		var pending = new Stack<Vector2I>();
		pending.Push(start);
		while (pending.TryPop(out Vector2I point))
		{
			if (!bounds.HasPoint(point) || Picture.GetPixelv(point) != target)
				continue;
			Picture.SetPixelv(point, _stroke);
			pending.Push(point + Vector2I.Left);
			pending.Push(point + Vector2I.Right);
			pending.Push(point + Vector2I.Up);
			pending.Push(point + Vector2I.Down);
		}
	}
}
