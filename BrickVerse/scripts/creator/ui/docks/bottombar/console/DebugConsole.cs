// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BrickVerse.Datamodel.Creator;
using Godot;
using static BrickVerse.Scripting.LogDispatcher;

namespace BrickVerse.Creator.UI;

public partial class DebugConsole : Control
{
	private const int MaxLogLength = 16384;
	private const string OutputLinkMetaPrefix = "output-link:";
	private static readonly Regex OutputLinkPattern = new(
		@"(?<url>https?://[^\s<>""']+)|(?<path>(?:(?:res|user)://[^\s<>""']+|(?:[A-Za-z]:[\\/]|\\\\|/|(?:[\w.-]+[\\/])+)[^\r\n<>""']*?\.[A-Za-z0-9]{1,12})(?=$|[\s)\],;:!?]))",
		RegexOptions.Compiled | RegexOptions.IgnoreCase
	);

	private const int FontSizeStep = 2;
	private const int MinFontSize = 8;
	private const int MaxFontSize = 72;

	private readonly Dictionary<string, Texture2D> _icons = [];

	private Texture2D Icon(string name)
	{
		if (!_icons.TryGetValue(name, out var icon))
			_icons[name] = icon = GD.Load<Texture2D>($"res://assets/textures/creator/lucide/{name}.svg");
		return icon;
	}

	[Export]
	private RichTextLabel _richLabel = null!;

	[Export]
	private LineEdit _searchEdit = null!;

	[Export]
	private Button _clearBtn = null!;

	[Export]
	private Button _filterBtn = null!;

	private ConsoleFilters? _consoleFilters;
	internal HBoxContainer Actions { get; } = new() { Name = "OutputActions" };

	public static DebugConsole Singleton { get; private set; } = null!;

	private readonly List<LogData> _logs = [];
	internal IReadOnlyList<LogData> Entries => _logs;
	internal int Revision { get; private set; }
	private string SearchQuery = "";

	// Type Filter
	private readonly HashSet<LogTypeEnum> _typeFilters =
	[
		LogTypeEnum.Info,
		LogTypeEnum.Error,
		LogTypeEnum.Warning,
	];

	// Source Filter
	private readonly HashSet<LogFromEnum> _sourceFilters =
	[
		LogFromEnum.None,
		LogFromEnum.Client,
		LogFromEnum.Server,
		LogFromEnum.Addon,
	];

	// How many logs from the unfiltered list have been rendered
	private int _lastRenderedIndex = 0;
	private bool _needsFullRebuild = false;
	private bool _hasPendingAppend = false;
	private int _currentFontSize = 14;

	private bool IsSearching => !string.IsNullOrEmpty(SearchQuery);

	public DebugConsole()
	{
		Singleton = this;
	}

	public override void _Ready()
	{
		VisibilityChanged += OnVisibilityChanged;
		_clearBtn.Pressed += Clear;
		_searchEdit.TextChanged += _ => OnSearch();
		_richLabel.Clear();
		_richLabel.AddThemeConstantOverride("line_separation", 7);
		var executor = GetNode<Control>("VBoxContainer/Executor");
		var command = new Button
		{
			Icon = Icon("terminal"), TooltipText = "Toggle Luau command line",
			ToggleMode = true, ThemeTypeVariation = "CreatorIconButton",
		};
		executor.Hide();
		command.Toggled += show =>
		{
			executor.Visible = show;
			if (show)
				executor.GetNode<LineEdit>("LineEdit").GrabFocus();
		};
		var actions = Actions;
		actions.AddThemeConstantOverride("separation", 0);
		GetNode("VBoxContainer/SearchBar").AddChild(actions);
		actions.AddChild(command);
		_clearBtn.Reparent(actions);
		_filterBtn.Reparent(actions);
		_clearBtn.Icon = Icon("trash-2");
		_clearBtn.TooltipText = "Clear output";
		_filterBtn.Icon = Icon("list-filter");
		foreach (Button action in new[] { command, _clearBtn, _filterBtn })
		{
			action.ThemeTypeVariation = "CreatorIconButton";
			action.CustomMinimumSize = new Vector2(26, 26);
			action.IconAlignment = HorizontalAlignment.Center;
		}
		CreatorSearch.Configure(_searchEdit);
		_richLabel.MetaClicked += OnTraceClicked;
		VScrollBar scrollBar = _richLabel.GetVScrollBar();
		scrollBar.CustomMinimumSize = new Vector2(12, 0);
		scrollBar.Modulate = new Color(0.72f, 0.78f, 0.88f, 1);

		// ConsoleFilters is a direct child of this Console node
		_consoleFilters = GetNode<ConsoleFilters>("ConsoleFilters");
		if (_consoleFilters != null)
		{
			_filterBtn.Pressed += OnFilterButtonPressed;
		}
		else
		{
			GD.PrintErr("DebugConsole: Could not find ConsoleFilters node!");
		}

		_currentFontSize = 11;
	}

	private void OnFilterButtonPressed()
	{
		if (_consoleFilters == null)
			return;

		if (_consoleFilters.Visible)
		{
			_consoleFilters.Hide();
			return;
		}

		_consoleFilters.OpenAt(_filterBtn.GlobalPosition);
	}

	public override void _Process(double delta)
	{
		if (!IsVisibleInTree())
		{
			base._Process(delta);
			return;
		}

		if (_needsFullRebuild)
			FullRebuild();
		else if (_hasPendingAppend)
			AppendPendingLogs();

		base._Process(delta);
	}

	public override void _Input(InputEvent @event)
	{
		if (@event is not InputEventMouseButton { Pressed: true } mb)
			return;
		if (!GetGlobalRect().HasPoint(mb.GlobalPosition))
			return;

		switch (mb)
		{
			case { CtrlPressed: true, ButtonIndex: MouseButton.WheelUp }:
				_currentFontSize = Mathf.Clamp(
					_currentFontSize + FontSizeStep,
					MinFontSize,
					MaxFontSize
				);
				_richLabel.AddThemeFontSizeOverride("normal_font_size", _currentFontSize);
				GetViewport().SetInputAsHandled();
				break;
			case { CtrlPressed: true, ButtonIndex: MouseButton.WheelDown }:
				_currentFontSize = Mathf.Clamp(
					_currentFontSize - FontSizeStep,
					MinFontSize,
					MaxFontSize
				);
				_richLabel.AddThemeFontSizeOverride("normal_font_size", _currentFontSize);
				GetViewport().SetInputAsHandled();
				break;
		}
	}

	private void OnSearch()
	{
		SearchQuery = _searchEdit.Text;
		// Search always requires a full rebuild, filtered view can't be incrementally appended
		ForceFullRebuild();
	}

	public void Clear()
	{
		_logs.Clear();
		Revision++;
		_lastRenderedIndex = 0;
		_needsFullRebuild = false;
		_hasPendingAppend = false;
		_richLabel.Clear();
	}

	private void Filter()
	{
		ForceFullRebuild();
	}

	// Toggle a log type filter. If all types are disabled, nothing will be filtered.
	public void ToggleTypeFilter(LogTypeEnum type, bool enabled)
	{
		if (enabled)
			_typeFilters.Add(type);
		else
			_typeFilters.Remove(type);

		ForceFullRebuild();
	}

	public bool IsTypeFilterEnabled(LogTypeEnum type)
	{
		return _typeFilters.Contains(type);
	}

	// Toggle a log source filter. If all sources are disabled, nothing will be filtered.
	public void ToggleSourceFilter(LogFromEnum source, bool enabled)
	{
		if (enabled)
			_sourceFilters.Add(source);
		else
			_sourceFilters.Remove(source);

		ForceFullRebuild();
	}

	public bool IsSourceFilterEnabled(LogFromEnum source)
	{
		return _sourceFilters.Contains(source);
	}

	public IEnumerable<LogTypeEnum> GetActiveTypeFilters()
	{
		return _typeFilters;
	}

	public IEnumerable<LogFromEnum> GetActiveSourceFilters()
	{
		return _sourceFilters;
	}

	public void NewLog(LogData data)
	{
		data.LoggedAt = DateTime.Now;

		_logs.Add(data);
		Revision++;
		if (_logs.Count > MaxLogLength)
		{
			_logs.RemoveRange(0, MaxLogLength / 16);
			ForceFullRebuild();
		}
		else
			_hasPendingAppend = true;
	}

	private void OnVisibilityChanged()
	{
		if (!IsVisibleInTree())
			return;

		if (_needsFullRebuild)
			FullRebuild();
		else if (_hasPendingAppend)
			AppendPendingLogs();
	}

	private void ForceFullRebuild()
	{
		_needsFullRebuild = true;
		_hasPendingAppend = false;
	}

	private void AppendPendingLogs()
	{
		while (_lastRenderedIndex < _logs.Count)
		{
			LogData item = _logs[_lastRenderedIndex++];
			if (!_typeFilters.Contains(item.LogType) || !_sourceFilters.Contains(item.LogFrom))
				continue;
			if (IsSearching && !item.Content.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase)
				&& item.Source?.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase) != true)
				continue;
			RenderRow(_richLabel, item);
		}
		_hasPendingAppend = false;
	}

	private void FullRebuild()
	{
		_richLabel.Clear();
		_lastRenderedIndex = 0;
		_needsFullRebuild = false;
		AppendPendingLogs();
	}

	internal void RenderRow(RichTextLabel target, LogData item)
	{
		var (icon, tint) = item.LogType switch
		{
			LogTypeEnum.Error => ("circle-x", "E38B8B"),
			LogTypeEnum.Warning => ("triangle-alert", "DDB575"),
			_ when item.Content.Contains("connected to", StringComparison.OrdinalIgnoreCase)
				=> ("circle-check", "8CC7A6"),
			_ => ("box", "B8C9E2"),
		};
		target.PushColor(new Color("71747C"));
		target.AddText(item.LoggedAt.ToString("HH:mm:ss") + "   ");
		target.Pop();
		target.AddImage(Icon(icon), 14, 14, new Color(tint));
		target.PushColor(new Color(item.LogType == LogTypeEnum.Info ? "E7E8EA" : tint));
		target.AddText("  ");
		AddOutputMessage(target, item.Content.Replace("[lb]", "[").Replace("[rb]", "]"));
		target.Pop();
		if (!string.IsNullOrWhiteSpace(item.Source))
		{
			bool link = item.SourceLine > 0 && CanOpenSource(item.Source);
			target.PushColor(new Color("B8C9E2"));
			if (link)
				target.PushMeta("trace:" + item.ID);
			target.AddText("  " + item.Source + (item.SourceLine > 0 ? $":{item.SourceLine}" : ""));
			if (link)
				target.Pop();
			target.Pop();
		}
		target.Newline();
	}

	private static void AddOutputMessage(RichTextLabel target, string message)
	{
		int textIndex = 0;
		foreach (Match match in OutputLinkPattern.Matches(message))
		{
			string link = TrimOutputLink(match.Value);
			if (link.Length == 0)
				continue;

			if (match.Index > textIndex)
				target.AddText(message[textIndex..match.Index]);

			target.PushMeta(OutputLinkMetaPrefix + link);
			target.PushColor(new Color("92C5F5"));
			target.AddText(link);
			target.Pop();
			target.Pop();
			textIndex = match.Index + link.Length;
		}

		if (textIndex < message.Length)
			target.AddText(message[textIndex..]);
	}

	private static string TrimOutputLink(string value)
	{
		return value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}');
	}

	internal static bool CanOpenSource(string source)
	{
		CreatorSession? session = CreatorService.CurrentSession;
		if (session == null || string.IsNullOrWhiteSpace(source))
			return false;
		return File.Exists(session.GlobalizePath(source));
	}

	internal void OnTraceClicked(Variant metadata)
	{
		string value = metadata.AsString();
		if (value.StartsWith(OutputLinkMetaPrefix, StringComparison.Ordinal))
		{
			if (Input.IsKeyPressed(Key.Ctrl))
				OpenOutputLink(value[OutputLinkMetaPrefix.Length..]);
			return;
		}

		if (!value.StartsWith("trace:", StringComparison.Ordinal))
			return;
		string id = value["trace:".Length..];
		LogData? item = _logs.FirstOrDefault(log => log.ID == id);
		if (item == null || item.SourceLine <= 0 || !CanOpenSource(item.Source))
			return;
		CreatorService.OpenFile(item.Source, item.SourceLine);
	}

	private static void OpenOutputLink(string value)
	{
		if (Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
			&& (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
		{
			OS.ShellOpen(uri.AbsoluteUri);
			return;
		}

		CreatorSession? session = CreatorService.CurrentSession;
		string absolutePath;
		try
		{
			if (value.StartsWith("res://", StringComparison.OrdinalIgnoreCase)
				|| value.StartsWith("user://", StringComparison.OrdinalIgnoreCase))
			{
				absolutePath = ProjectSettings.GlobalizePath(value);
			}
			else if (Path.IsPathRooted(value))
			{
				absolutePath = Path.GetFullPath(value);
			}
			else if (session != null)
			{
				absolutePath = session.GlobalizePath(value);
			}
			else
			{
				absolutePath = Path.GetFullPath(value);
			}
		}
		catch (Exception exception) when (
			exception is ArgumentException
				or IOException
				or InvalidOperationException
				or NotSupportedException
		)
		{
			return;
		}

		if (Directory.Exists(absolutePath))
		{
			OS.ShellOpen(absolutePath);
			return;
		}

		if (!File.Exists(absolutePath))
			return;

		if (session != null)
		{
			try
			{
				CreatorService.OpenFile(session.LocalizePath(absolutePath));
				return;
			}
			catch (InvalidOperationException)
			{
				// The path is outside the current project; open it with the OS instead.
			}
		}

		OS.ShellOpen(absolutePath);
	}
}
