// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using BrickVerse.Datamodel.Creator;
using BrickVerse.Schemas.Progress;
using Godot;

namespace BrickVerse.Creator.UI;

public partial class LoadOverlay : Control
{
	[Export]
	private Label _titleLabel = null!;

	[Export]
	private Label _statusLabel = null!;

	[Export]
	private Label _detailLabel = null!;

	[Export]
	private ProgressBar _progressBar = null!;
	private Label _activity = null!;

	public LoadOverlay()
	{
		Visible = false;
	}

	public override void _Ready()
	{
		CreatorService.Interface.LoadOverlay = this;
		_activity = GetNode<Label>("CenterContainer/LoadingCard/CardMargin/CardContent/Footer/Activity");
		_progressBar.ValueChanged += _ => UpdatePercentage();
		_progressBar.Changed += UpdatePercentage;
		UpdatePercentage();
		base._Ready();
	}

	private void UpdatePercentage()
	{
		_activity.Text = _progressBar.Indeterminate ? "Preparing…" : $"{_progressBar.Ratio:P0}";
	}

	public new void Show()
	{
		if (!IsInsideTree())
			return;
		_progressBar.Indeterminate = true;
		SetProgress(0);
		SetDetail("");
		Visible = true;
	}

	public new void Hide()
	{
		Visible = false;
	}

	public void SetTitle(string text)
	{
		Callable
			.From(() =>
			{
				_titleLabel.Text = text;
			})
			.CallDeferred();
	}

	public void SetStatus(string text)
	{
		Callable
			.From(() =>
			{
				_statusLabel.Text = text;
			})
			.CallDeferred();
	}

	public void SetDetail(string text)
	{
		Callable
			.From(() =>
			{
				_detailLabel.Text = text;
			})
			.CallDeferred();
	}

	public void SetProgress(float val)
	{
		Callable
			.From(() =>
			{
				_progressBar.Indeterminate = val <= 0;
				_progressBar.Value = val;
				UpdatePercentage();
			})
			.CallDeferred();
	}

	public void SetMaxProgress(float val)
	{
		Callable
			.From(() =>
			{
				_progressBar.MaxValue = val;
			})
			.CallDeferred();
	}
}

public static class LoadOverlayExtensions
{
	public static IProgress<LoadOverlayProgress> CreateProgressReporter(
		this LoadOverlay? overlay,
		string title
	)
	{
		overlay?.SetTitle(title);
		overlay?.Show();
		return new Progress<LoadOverlayProgress>(p =>
		{
			if (overlay == null)
				return;

			overlay.SetStatus($"{p.Status} ({p.Current}/{p.Total})");
			overlay.SetMaxProgress(p.Total);
			overlay.SetProgress(p.Current);
		});
	}
}
