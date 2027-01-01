// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using BrickVerse.Datamodel.Creator;
using Godot;
using static BrickVerse.Scripting.LogDispatcher;

namespace BrickVerse.Creator.UI;

internal sealed partial class DiagnosticPanel : VBoxContainer
{
	private readonly RichTextLabel _list = new()
	{
		ThemeTypeVariation = "CreatorLog", SelectionEnabled = true,
		ScrollFollowing = true, SizeFlagsVertical = SizeFlags.ExpandFill,
	};
	private readonly LineEdit _filter = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
	private readonly Label _summary = new() { ThemeTypeVariation = "CreatorMutedLabel", VerticalAlignment = VerticalAlignment.Center };
	private readonly OptionButton _origin = new() { TooltipText = "Runtime source" };
	private readonly OptionButton _severity = new() { TooltipText = "Message severity" };
	private readonly Label _empty = new() { ThemeTypeVariation = "CreatorMutedLabel", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, SizeFlagsVertical = SizeFlags.ExpandFill };
	private int _matches;
	private bool _paused;
	private int _revision = -1;
	private int _cursor;
	private bool Runtime => Name == "Debugger";

	public override void _Ready()
	{
		var scroll = new ScrollContainer { VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new(0, 36) };
		AddChild(scroll);
		var bar = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
		scroll.AddChild(bar);
		_filter.CustomMinimumSize = new(124, 28);
		bar.AddChild(_filter);
		_filter.PlaceholderText = Runtime ? "Filter runtime messages" : "Filter errors and warnings";
		CreatorSearch.Configure(_filter);
		_filter.TextChanged += _ => _revision = -1;
		if (Runtime)
		{
			foreach (string item in new[] { "All sources", "Client", "Server" }) _origin.AddItem(item);
			_origin.ItemSelected += _ => _revision = -1;
			bar.AddChild(_origin);
			var windows = new Button { Icon = Icon("monitor"), TooltipText = "Show runtime windows", ThemeTypeVariation = "CreatorIconButton" };
			windows.Pressed += () => CreatorService.Singleton.ShowRuntimeDebugWindows();
			bar.AddChild(windows);
		}
		_severity.AddItem("All levels");
		if (Runtime) _severity.AddItem("Info", 10);
		_severity.AddItem("Warnings", 11);
		_severity.AddItem("Errors", 12);
		_severity.ItemSelected += _ => _revision = -1;
		bar.AddChild(_severity);
		bar.AddChild(_summary);
		var pause = new Button { Text = "Pause", ToggleMode = true, TooltipText = "Pause incoming messages in this view" };
		pause.Toggled += paused => { _paused = paused; pause.Text = paused ? "Resume" : "Pause"; };
		bar.AddChild(pause);
		var copy = new Button { Icon = Icon("file-text"), ThemeTypeVariation = "CreatorIconButton", TooltipText = "Copy visible messages" };
		copy.Pressed += () => DisplayServer.ClipboardSet(_list.GetParsedText());
		bar.AddChild(copy);
		AddChild(_empty);
		AddChild(_list);
		_list.AddThemeFontOverride("normal_font", GD.Load<Font>("res://assets/fonts/creator/JetBrainsMono-Regular.ttf"));
		_list.AddThemeFontSizeOverride("normal_font_size", 11);
		_list.AddThemeConstantOverride("line_separation", 7);
		_list.MetaClicked += value => DebugConsole.Singleton.OnTraceClicked(value);
	}

	private static Texture2D Icon(string name) => GD.Load<Texture2D>($"res://assets/textures/creator/lucide/{name}.svg");

	public override void _Process(double delta)
	{
		if (_paused || !IsVisibleInTree())
			return;
		var console = DebugConsole.Singleton;
		if (!IsInstanceValid(console) || _revision == console.Revision)
			return;
		var entries = console.Entries;
		if (_revision < 0 || entries.Count - _cursor != console.Revision - _revision)
		{
			_list.Clear();
			_cursor = 0;
			_matches = 0;
		}
		string query = _filter.Text;
		for (; _cursor < entries.Count; _cursor++)
		{
			var entry = entries[_cursor];
			if (Runtime ? entry.LogFrom is not (LogFromEnum.Client or LogFromEnum.Server)
				: entry.LogType == LogTypeEnum.Info)
				continue;
			if (Runtime && ((_origin.Selected == 1 && entry.LogFrom != LogFromEnum.Client)
				|| (_origin.Selected == 2 && entry.LogFrom != LogFromEnum.Server)))
				continue;
			if ((_severity.GetSelectedId() == 10 && entry.LogType != LogTypeEnum.Info)
				|| (_severity.GetSelectedId() == 11 && entry.LogType != LogTypeEnum.Warning)
				|| (_severity.GetSelectedId() == 12 && entry.LogType != LogTypeEnum.Error))
				continue;
			if (entry.Content.Contains(query, StringComparison.OrdinalIgnoreCase)
				|| entry.Source?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
			{
				_matches++;
				console.RenderRow(_list, entry);
			}
		}
		_summary.Text = $"{_matches} shown";
		_empty.Text = query.Length > 0 || _severity.Selected > 0 || _origin.Selected > 0
			? "No matching messages" : Runtime ? "Start a play test to see client and server messages." : "No errors or warnings";
		_empty.Visible = _matches == 0;
		_list.Visible = _matches > 0;
		_revision = console.Revision;
	}
}
