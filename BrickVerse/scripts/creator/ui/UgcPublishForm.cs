// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using BrickVerse.Creator.Utils;
using BrickVerse.Shared;
using Godot;

namespace BrickVerse.Creator.UI;

internal record struct UgcUpload(byte[]? Texture, byte[]? Mesh, Vector3 MeshPosition);

/// <summary>Listing details and upload for a marketplace item.</summary>
internal sealed partial class UgcPublishForm : VBoxContainer
{
	private readonly LineEdit _name = new() { PlaceholderText = "Item name", MaxLength = 100 };
	private readonly TextEdit _description = new()
	{
		PlaceholderText = "Description",
		CustomMinimumSize = new(0, 80),
		WrapMode = TextEdit.LineWrappingMode.Boundary,
	};
	private readonly OptionButton _owner = new();
	private readonly CheckBox _limited = new() { Text = "Limited edition" };
	private readonly SpinBox _stock = new() { MinValue = 1, MaxValue = 10_000_000, Value = 100, Visible = false };
	private readonly Label _fee = new();
	private readonly Button _publish = new() { Text = "Publish to Marketplace" };
	private readonly Button _view = new() { Text = "View item", Visible = false };
	private readonly Label _status = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
	private readonly List<string> _guildIds = [];
	private string _type = "Hat";
	private string _link = "";
	private bool _busy;

	/// <summary>Builds the files to upload; throws with a readable message if they are not ready.</summary>
	public required Func<UgcUpload> Build { get; init; }

	public string ItemType
	{
		get => _type;
		set
		{
			_type = value;
			Refresh();
		}
	}

	public override async void _Ready()
	{
		CustomMinimumSize = new(260, 0);
		AddThemeConstantOverride("separation", 8);
		AddChild(new Label { Text = "Name" });
		AddChild(_name);
		AddChild(_description);
		AddChild(new Label { Text = "Publish as" });
		AddChild(_owner);
		AddChild(_limited);
		AddChild(_stock);
		AddChild(_fee);
		AddChild(_publish);
		AddChild(_view);
		AddChild(_status);

		_owner.AddItem("Me");
		_limited.Toggled += on => _stock.Visible = on;
		_name.TextChanged += _ => Refresh();
		_publish.Pressed += Publish;
		_view.Pressed += () => OS.ShellOpen(_link);
		Refresh();

		if (!CreatorAPI.IsUserAuthenticated)
		{
			_status.Text = "Log in to publish.";
			return;
		}
		try
		{
			foreach (var guild in await CreatorAPI.GetUserGuilds(limitToEditable: true))
			{
				if (!IsInstanceValid(this))
					return;
				_guildIds.Add(guild.Id);
				_owner.AddItem(guild.Name);
			}
		}
		catch (Exception exception)
		{
			BV.PrintErr("Could not load guilds: " + exception.Message);
		}
	}

	private void Refresh()
	{
		bool clothing = _type is "Shirt" or "Pants";
		_limited.Disabled = clothing;
		if (clothing)
			_limited.ButtonPressed = false;
		int fee = _type is "Shirt" or "Pants" or "FaceMakeup" ? 10 : 50;
		_fee.Text = $"Upload fee: {fee} cubes (or one UGC credit)";
		_publish.Disabled = _busy || string.IsNullOrWhiteSpace(_name.Text);
	}

	private async void Publish()
	{
		_busy = true;
		_view.Visible = false;
		Refresh();
		try
		{
			UgcUpload upload = Build();
			int owner = _owner.Selected;
			string description = _description.Text.Trim();
			_status.Text = "Uploading...";
			_link = await CreatorAPI.UploadMarketplaceItem(
				_type,
				_name.Text.Trim(),
				description.Length == 0 ? _name.Text.Trim() : description[..Math.Min(500, description.Length)],
				owner > 0 ? "GUILD" : "USER",
				owner > 0 ? _guildIds[owner - 1] : CreatorAPI.UserID,
				upload.Texture,
				upload.Mesh,
				upload.MeshPosition,
				_limited.ButtonPressed ? (int)_stock.Value : 0
			);
			BV.Print("Published marketplace item: " + _link);
			if (!IsInstanceValid(this))
				return;
			_status.Text = "Published. It starts off-sale; set a price on the website.";
			_view.Visible = true;
		}
		catch (Exception exception)
		{
			BV.PrintErr("UGC publish failed: " + exception.Message);
			if (!IsInstanceValid(this))
				return;
			_status.Text = exception.Message;
		}
		_busy = false;
		Refresh();
	}
}
