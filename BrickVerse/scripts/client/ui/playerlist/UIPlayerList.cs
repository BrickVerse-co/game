// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Godot;

namespace BrickVerse.Client.UI.Playerlist;

public partial class UIPlayerList : Node
{
	[Export]
	private AnimationPlayer _leaderboardAnim = null!;

	private bool _shown = true;
	public bool IsLeaderboardShown => _shown;

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		if (@event.IsActionPressed("toggle_leaderboard"))
		{
			ToggleLeaderboard();
		}
		base._UnhandledKeyInput(@event);
	}

	public void Open()
	{
		if (_shown)
			return;
		_shown = true;
		_leaderboardAnim.Stop();
		PlayTransition("open");
	}

	public void Close()
	{
		if (!_shown)
			return;
		_shown = false;
		_leaderboardAnim.Stop();
		PlayTransition("close");
	}

	public void ToggleLeaderboard()
	{
		_shown = !_shown;
		_leaderboardAnim.Stop();
		PlayTransition(_shown ? "open" : "close");
	}
	private void PlayTransition(string animation)
	{
		_leaderboardAnim.Play(animation);
		if (BrickVerse.Client.Settings.ClientSettingsService.Instance?.Get<bool>(
			BrickVerse.Client.Settings.ClientSettingKeys.General.ReducedMotion) == true)
			_leaderboardAnim.Advance(_leaderboardAnim.CurrentAnimationLength);
	}
}
