using System;
using BrickVerse.Shared;
using BrickVerse.Utils;
using Godot;

namespace BrickVerse.Client.UI.Capture;

public sealed partial class ClipStudioWindow : Window
{
	private static ClipStudioWindow? _open;
	private string _url = "";
	private string? _recording;

	internal static void Open(Node owner, string source, string? game, string? recording)
	{
		if (IsInstanceValid(_open))
		{
			_open!.GrabFocus();
			return;
		}
		string url = Globals.MainEndpoint.PathJoin("/feed/clips?create=1&source=" + source
			+ (game != null ? "&game=" + Uri.EscapeDataString(game) : ""));
		var window = new ClipStudioWindow { _url = url, _recording = recording, Title = "BrickVerse Clip Studio", Size = new Vector2I(1150, 760) };
		_open = window;
		owner.AddChild(window);
		window.PopupCenteredClamped();
	}

	public override void _Ready()
	{
		CloseRequested += QueueFree;
		var content = new VBoxContainer();
		AddChild(content);
		content.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
		var bar = new HBoxContainer();
		content.AddChild(bar);
		if (_recording != null)
		{
			var reveal = new Button { Text = "Show recording" };
			reveal.Pressed += () => OS.ShellShowInFileManager(_recording);
			bar.AddChild(reveal);
		}
		var external = new Button { Text = "Open in browser" };
		external.Pressed += () => OS.ShellOpen(_url);
		bar.AddChild(external);
		var browser = new EmbeddedBrowser();
		browser.Configure(_url, 30);
		content.AddChild(browser);
	}

	public override void _ExitTree()
	{
		if (_open == this) _open = null;
	}
}
