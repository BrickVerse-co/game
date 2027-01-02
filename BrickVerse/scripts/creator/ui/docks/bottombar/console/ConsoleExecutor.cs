// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Threading.Tasks;
using BrickVerse.Creator.Settings;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Scripting;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.UI.Docks.BottomBar.Console;

public partial class ConsoleExecutor : HBoxContainer
{
	[Export]
	private LineEdit _codeField = null!;

	[Export]
	private Button _executeButton = null!;

	private bool _isExecuting;
	private bool _trustPending;
	private readonly PopupMenu _editMenu = new();

	private void OnMenuItem(long id)
	{
		if (_trustPending || _isExecuting)
			return;
		if (id == (long)LineEdit.MenuItems.Paste)
			RequestPaste(DisplayServer.ClipboardGet());
		else
			_codeField.MenuOption((int)id);
	}

	private void OpenEditMenu(InputEvent input)
	{
		if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
			return;
		_editMenu.Position = (Vector2I)_codeField.GetScreenPosition() + (Vector2I)_codeField.GetLocalMousePosition();
		_editMenu.Popup();
		_codeField.AcceptEvent();
	}

	private const string TrustPhrase = "I trust this code";

	public override void _Input(InputEvent input)
	{
		if (!_codeField.HasFocus() || !input.IsActionPressed("ui_paste", true))
			return;
		GetViewport().SetInputAsHandled();
		if (!_trustPending && !_isExecuting)
			RequestPaste(DisplayServer.ClipboardGet());
	}

	private void RequestPaste(string code)
	{
		if (string.IsNullOrWhiteSpace(code))
			return;
		_trustPending = true;
		var prompt = new ConfirmationDialog
		{
			Title = "Review pasted Luau",
			DialogText = "",
			MinSize = new(540, 390),
			OkButtonText = "Allow paste",
			Theme = Theme,
			Transient = true,
			Exclusive = true,
		};
		var fields = new VBoxContainer { CustomMinimumSize = new(510, 320) };
		fields.AddThemeConstantOverride("separation", 12);
		prompt.AddChild(fields);
		var warning = new Label { Text = "Only run code you trust" };
		warning.AddThemeColorOverride("font_color", Color.FromHtml("#FFB85C"));
		warning.AddThemeFontSizeOverride("font_size", 20);
		fields.AddChild(warning);
		fields.AddChild(new Label
		{
			Text = "Malicious Luau can compromise your account, steal data or destroy your project when you run it. Review every line. Cancel if you are unsure.",
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
			// A wrapping label without a width measures itself one word per line and stretches the dialog.
			CustomMinimumSize = new(510, 0),
		});
		fields.AddChild(new TextEdit
		{
			Text = code, Editable = false, CustomMinimumSize = new(0, 140),
			SizeFlagsVertical = SizeFlags.ExpandFill, WrapMode = TextEdit.LineWrappingMode.Boundary,
		});
		fields.AddChild(new Label { Text = $"Type “{TrustPhrase}” to allow this paste." });
		var phrase = new LineEdit { PlaceholderText = TrustPhrase, ContextMenuEnabled = false,
			ShortcutKeysEnabled = false, MiddleMousePasteEnabled = false, DragAndDropSelectionEnabled = false };
		fields.AddChild(phrase);
		var confirm = prompt.GetOkButton();
		confirm.Disabled = true;
		phrase.TextChanged += value => confirm.Disabled = value != TrustPhrase;
		prompt.Confirmed += () =>
		{
			if (phrase.Text != TrustPhrase || !IsInsideTree())
				return;
			if (_codeField.HasSelection())
				_codeField.DeleteText(_codeField.GetSelectionFromColumn(), _codeField.GetSelectionToColumn());
			_codeField.InsertTextAtCaret(code);
		};
		prompt.VisibilityChanged += () =>
		{
			if (prompt.Visible)
				return;
			_trustPending = false;
			prompt.QueueFree();
			_codeField.CallDeferred(Control.MethodName.GrabFocus);
		};
		AddChild(prompt);
		CreatorService.Interface.AttachModalBackdrop(prompt);
		prompt.PopupCentered();
		phrase.GrabFocus();
	}

	public override void _EnterTree()
	{
		_codeField.MiddleMousePasteEnabled = false;
		_codeField.DragAndDropSelectionEnabled = false;
		_codeField.ContextMenuEnabled = false;
		if (_editMenu.GetParent() == null)
		{
			AddChild(_editMenu);
			foreach (var item in new[] { LineEdit.MenuItems.Cut, LineEdit.MenuItems.Copy, LineEdit.MenuItems.Paste, LineEdit.MenuItems.SelectAll, LineEdit.MenuItems.Undo, LineEdit.MenuItems.Redo })
				_editMenu.AddItem(item == LineEdit.MenuItems.Paste ? "Review and paste…" : item.ToString().Capitalize(), (int)item);
		}
		_codeField.GuiInput += OpenEditMenu;
		_editMenu.IdPressed += OnMenuItem;
		_executeButton.Pressed += OnExecutePressed;
		_codeField.TextSubmitted += OnCodeSubmitted;

		base._EnterTree();
	}

	public override void _ExitTree()
	{
		_codeField.GuiInput -= OpenEditMenu;
		_editMenu.IdPressed -= OnMenuItem;
		_executeButton.Pressed -= OnExecutePressed;
		_codeField.TextSubmitted -= OnCodeSubmitted;

		base._ExitTree();
	}

	private async void OnExecutePressed()
	{
		await ExecuteAsync();
	}

	private async void OnCodeSubmitted(string _)
	{
		await ExecuteAsync();
	}

	private async Task ExecuteAsync()
	{
		if (_isExecuting || _trustPending)
			return;

		string scriptSource = _codeField.Text.Trim();

		if (string.IsNullOrWhiteSpace(scriptSource))
		{
			BV.PrintErr("Cannot execute Luau because the input is empty.");
			CreatorService.Interface.PopupAlert(
				"Cannot execute Luau because the input is empty.",
				"Execution Error"
			);
			return;
		}

		// While an attached playtest is shown, run in the runtime the Explorer is showing.
		bool runtime = EmbeddedPlaytest.TryGetViewedWorld(out World? world);
		if (!runtime)
			world = World.Current;

		if (world == null)
		{
			BV.PrintErr("Cannot execute Luau because no world is currently loaded.");
			CreatorService.Interface.PopupAlert(
				"Cannot execute Luau because no world is currently loaded.",
				"Execution Error"
			);
			return;
		}

		bool confirmed = true;
		if (
			CreatorSettingsService.Instance.Get<bool>(
				CreatorSettingKeys.Popups.ExecutorConfirmation
			)
		)
		{
			confirmed = await CreatorService.Interface.PromptConfirmation(
				"Are you sure you want to execute this Luau code? This action may have unintended consequences.",
				"Execute Luau Code"
			);
		}

		if (!confirmed || !IsInsideTree() || world.IsDeleted)
			return;

		_isExecuting = true;
		_executeButton.Disabled = true;
		_codeField.Editable = false;

		Datamodel.Script? script = null;
		bool succeeded = false;

		try
		{
			if (!runtime)
				script = world.New<Datamodel.ClientScript>(world.Environment);
			else if (world.Network.IsServer)
				script = world.New<Datamodel.ServerScript>(world.ScriptService);
			else
				script = world.New<Datamodel.ClientScript>(world.ScriptService);
			script.Name = "ConsoleExecutor";
			script.IsConsoleCommand = true;
			script.Source = scriptSource;
			script.PermissionFlags =
				ScriptPermissionFlags.CreatorAccess | ScriptPermissionFlags.ContextAccess;
			script.Compatibility = false;

			script.Run();
			succeeded = true;

			_codeField.Clear();

			// Keep the script alive briefly so yielded/deferred Luau work can run.
			await ToSignal(GetTree().CreateTimer(3.0), SceneTreeTimer.SignalName.Timeout);
		}
		catch (Exception exception)
		{
			BV.PrintErr($"Failed to execute Luau: {exception}");
			CreatorService.Interface.PopupAlert(
				$"Failed to execute Luau: {exception}",
				"Execution Error"
			);
		}
		finally
		{
			if (script != null && !script.IsDeleted)
				script.Destroy();

			if (IsInstanceValid(this))
			{
				_isExecuting = false;
				_executeButton.Disabled = false;
				_codeField.Editable = true;
				_codeField.GrabFocus();
			}

			if (
				succeeded
				&& CreatorSettingsService.Instance.Get<bool>(
					CreatorSettingKeys.Popups.ExecutorSuccess
				)
			)
			{
				CreatorService.Interface.PopupAlert(
					"Luau code executed successfully.",
					"Execution Complete"
				);
			}
		}
	}
}
