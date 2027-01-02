// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace BrickVerse.Creator.UI.TextEditor;

public enum EditorDiagnosticSeverity
{
	Error = 1,
	Warning = 2,
	Information = 3,
	Hint = 4,
}

public sealed record EditorDiagnosticDecoration(
	int Line,
	int StartColumn,
	int EndColumn,
	string Message,
	EditorDiagnosticSeverity Severity
);

public sealed partial class TextEditorField : CodeEdit
{
	private const int FontSizeStep = 2;
	private const int MinFontSize = 8;
	private const int MaxFontSize = 72;

	public TextEditorRoot Root = null!;

	private int _currentFontSize = 16;
	private readonly Dictionary<int, List<EditorDiagnosticDecoration>> _diagnostics = [];
	private string _inlineSuggestion = string.Empty;
	private const int FormatDocumentMenuId = 10001;
	private const int FormatSelectionMenuId = 10002;
	private const int DuplicateLineMenuId = 10003;
	private const int DeleteLineMenuId = 10004;
	private const int MoveLineUpMenuId = 10005;
	private const int MoveLineDownMenuId = 10006;
	private const int OpenExternalEditorMenuId = 10007;

	public override void _Ready()
	{
		int size = GetThemeFontSize("font_size", "Label");
		_currentFontSize = size > 0 ? size : 16;
		TextChanged += QueueRedraw;
		CaretChanged += QueueRedraw;
		GetVScrollBar().ValueChanged += _ => QueueRedraw();
		GetHScrollBar().ValueChanged += _ => QueueRedraw();
		PopupMenu menu = GetMenu();
		menu.AddSeparator();
		menu.AddItem("Format Document", FormatDocumentMenuId);
		menu.AddItem("Format Selection", FormatSelectionMenuId);
		menu.AddSeparator();
		menu.AddItem("Duplicate Line/Selection    Ctrl+D", DuplicateLineMenuId);
		menu.AddItem("Delete Line/Selection    Ctrl+Shift+K", DeleteLineMenuId);
		menu.AddItem("Move Line Up    Alt+Up", MoveLineUpMenuId);
		menu.AddItem("Move Line Down    Alt+Down", MoveLineDownMenuId);
		menu.AddSeparator();
		menu.AddItem("Open in External Editor", OpenExternalEditorMenuId);
		menu.IdPressed += OnEditorMenuPressed;
		menu.AboutToPopup += () =>
			menu.SetItemDisabled(menu.GetItemIndex(FormatSelectionMenuId), !HasSelection());
		base._Ready();
	}

	public override void _GuiInput(InputEvent @event)
	{
		if (@event is InputEventMouseButton mb && mb.Pressed)
		{
			if (mb.CtrlPressed && mb.ButtonIndex == MouseButton.WheelUp)
			{
				_currentFontSize = Mathf.Clamp(
					_currentFontSize + FontSizeStep,
					MinFontSize,
					MaxFontSize
				);
				AddThemeFontSizeOverride("font_size", _currentFontSize);
				AcceptEvent();
			}
			else if (mb.CtrlPressed && mb.ButtonIndex == MouseButton.WheelDown)
			{
				_currentFontSize = Mathf.Clamp(
					_currentFontSize - FontSizeStep,
					MinFontSize,
					MaxFontSize
				);
				AddThemeFontSizeOverride("font_size", _currentFontSize);
				AcceptEvent();
			}
		}

		base._GuiInput(@event);
	}

	private void OnEditorMenuPressed(long id)
	{
		if (id == FormatDocumentMenuId)
			Root.FormatDocument();
		else if (id == FormatSelectionMenuId)
			Root.FormatSelection();
		else if (id == DuplicateLineMenuId)
			Root.DuplicateCurrentLines();
		else if (id == DeleteLineMenuId)
			Root.DeleteCurrentLines();
		else if (id == MoveLineUpMenuId)
			Root.MoveCurrentLine(-1);
		else if (id == MoveLineDownMenuId)
			Root.MoveCurrentLine(1);
		else if (id == OpenExternalEditorMenuId)
			Root.OpenInExternalEditor();
	}

	public void SetDiagnostics(
		IReadOnlyDictionary<int, List<EditorDiagnosticDecoration>> diagnostics
	)
	{
		_diagnostics.Clear();
		foreach ((int line, List<EditorDiagnosticDecoration> items) in diagnostics)
			_diagnostics[line] = [.. items];
		QueueRedraw();
	}

	public void ClearDiagnostics()
	{
		_diagnostics.Clear();
		TooltipText = string.Empty;
		QueueRedraw();
	}

	public override void _Draw()
	{
		base._Draw();
		DrawInlineSuggestion();
		if (_diagnostics.Count == 0)
			return;

		Font font = GetThemeFont("font");
		int fontSize = Math.Max(10, GetThemeFontSize("font_size") - 2);
		const float rightPadding = 14f;

		foreach ((int line, List<EditorDiagnosticDecoration> items) in _diagnostics)
		{
			if (line < 0 || line >= GetLineCount() || items.Count == 0)
				continue;

			string lineText = GetLine(line);
			int firstColumn = Math.Min(
				Math.Max(0, items.Min(static item => item.StartColumn)),
				lineText.Length
			);
			int lastColumn = Math.Min(
				Math.Max(firstColumn + 1, items.Max(static item => item.EndColumn)),
				lineText.Length
			);
			Rect2I startRect = GetRectAtLineColumn(line, firstColumn);
			Rect2I endRect = GetRectAtLineColumn(line, Math.Max(firstColumn, lastColumn - 1));
			if (startRect.Position.X < 0 || startRect.Position.Y < 0)
				continue;

			EditorDiagnosticDecoration primary = items
				.OrderBy(static item => item.Severity)
				.First();
			Color color = GetDiagnosticColor(primary.Severity);
			float underlineY = startRect.Position.Y + startRect.Size.Y - 2;
			float underlineStart = startRect.Position.X;
			float underlineEnd = Math.Max(
				underlineStart + 8,
				endRect.Position.X + Math.Max(6, endRect.Size.X)
			);
			DrawSquiggle(
				new Vector2(underlineStart, underlineY),
				underlineEnd - underlineStart,
				color
			);

			Rect2I endOfLine = GetRectAtLineColumn(line, Math.Max(0, lineText.Length - 1));
			float codeEndX =
				lineText.Length == 0
					? startRect.Position.X
					: endOfLine.Position.X + endOfLine.Size.X;
			string message =
				items.Count == 1 ? primary.Message : $"{primary.Message}  (+{items.Count - 1})";
			message = CollapseWhitespace(message);
			float available = Size.X - codeEndX - 38f;
			if (available < 90f)
				continue;

			string fitted = FitMessage(font, fontSize, message, available);
			if (string.IsNullOrEmpty(fitted))
				continue;

			float textWidth = font.GetStringSize(fitted, HorizontalAlignment.Left, -1, fontSize).X;
			float lensX = Math.Min(codeEndX + 24f, Size.X - textWidth - rightPadding);
			float lensY = startRect.Position.Y + startRect.Size.Y - 3f;
			DrawString(
				font,
				new Vector2(lensX, lensY),
				fitted,
				HorizontalAlignment.Left,
				-1,
				fontSize,
				color
			);
		}
	}

	public void SetInlineSuggestion(string suggestion)
	{
		_inlineSuggestion = suggestion;
		QueueRedraw();
	}

	public bool AcceptInlineSuggestion()
	{
		if (string.IsNullOrEmpty(_inlineSuggestion))
			return false;
		InsertTextAtCaret(_inlineSuggestion);
		SetInlineSuggestion(string.Empty);
		return true;
	}

	public bool HasActiveCodeCompletion() => GetCodeCompletionSelectedIndex() >= 0;

	private void DrawInlineSuggestion()
	{
		if (string.IsNullOrEmpty(_inlineSuggestion) || HasSelection() || GetCaretCount() != 1)
			return;

		Rect2I caretRect = GetRectAtLineColumn(GetCaretLine(), GetCaretColumn());
		if (caretRect.Position.X < 0 || caretRect.Position.Y < 0)
			return;

		Font font = GetThemeFont("font");
		int fontSize = GetThemeFontSize("font_size");
		Vector2 position = new(
			caretRect.Position.X,
			caretRect.Position.Y + font.GetAscent(fontSize)
		);
		DrawString(
			font,
			position,
			_inlineSuggestion,
			HorizontalAlignment.Left,
			-1,
			fontSize,
			Color.FromHtml("#6E7681")
		);
	}

	private void DrawSquiggle(Vector2 start, float width, Color color)
	{
		const float segment = 3f;
		Vector2 previous = start;
		bool up = true;
		for (float x = segment; x <= width + segment; x += segment)
		{
			Vector2 next = new(start.X + Math.Min(x, width), start.Y + (up ? -2f : 0f));
			DrawLine(previous, next, color, 1.25f, true);
			previous = next;
			up = !up;
		}
	}

	private static Color GetDiagnosticColor(EditorDiagnosticSeverity severity) =>
		severity switch
		{
			EditorDiagnosticSeverity.Error => Color.FromHtml("#FF7B72"),
			EditorDiagnosticSeverity.Warning => Color.FromHtml("#D29922"),
			EditorDiagnosticSeverity.Information => Color.FromHtml("#58A6FF"),
			_ => Color.FromHtml("#8B949E"),
		};

	private static string CollapseWhitespace(string value)
	{
		return string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
	}

	private static string FitMessage(Font font, int fontSize, string message, float availableWidth)
	{
		if (font.GetStringSize(message, HorizontalAlignment.Left, -1, fontSize).X <= availableWidth)
			return message;

		const string ellipsis = "…";
		int low = 0;
		int high = message.Length;
		while (low < high)
		{
			int mid = (low + high + 1) / 2;
			string candidate = message[..mid] + ellipsis;
			if (
				font.GetStringSize(candidate, HorizontalAlignment.Left, -1, fontSize).X
				<= availableWidth
			)
				low = mid;
			else
				high = mid - 1;
		}
		return low < 4 ? string.Empty : message[..low] + ellipsis;
	}

	public override void _ConfirmCodeCompletion(bool replace)
	{
		int index = GetCodeCompletionSelectedIndex();
		if (index == -1)
			return;

		var selectedOption = GetCodeCompletionOption(index);
		string insertText = (string)selectedOption["insert_text"];

		int line = GetCaretLine();
		int column = GetCaretColumn();
		string text = GetLine(line);
		int start = column - GetCompletionPrefix().Length;
		int end = column;
		while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
			end++;

		if (insertText.EndsWith("()") && text[end..].StartsWith("("))
			insertText = insertText[..^2];
		else if (insertText.EndsWith(")") && text[end..].StartsWith(")"))
			end++;

		CancelCodeCompletion();
		SetInlineSuggestion(string.Empty);
		BeginComplexOperation();
		RemoveText(line, start, line, end);
		SetCaretColumn(start);
		InsertTextAtCaret(insertText);
		if (insertText.EndsWith("()"))
			SetCaretColumn(GetCaretColumn() - 1);
		EndComplexOperation();
	}

	private string GetCompletionPrefix()
	{
		string lineText = GetLine(GetCaretLine());
		int column = GetCaretColumn();
		int start = column;

		while (
			start > 0 && !IsSymbol(lineText[start - 1]) && !char.IsWhiteSpace(lineText[start - 1])
		)
		{
			start--;
		}

		return lineText[start..column];
	}

	private static bool IsSymbol(char c)
	{
		return "!\"#$%&'()*+,-./:;<=>?@[\\]^`{|}~".Contains(c);
	}
}
