using System.Linq;
using BrickVerse.Client.Settings;
using BrickVerse.Datamodel;
using BrickVerse.Shared.Settings;
using Godot;

namespace BrickVerse.Client.UI;

public sealed partial class SettingsSectionPage : VBoxContainer
{
	public string SectionKey { get; set; } = "";

	public override void _Ready()
	{
		SizeFlagsHorizontal = SizeFlags.ExpandFill;
		SizeFlagsVertical = SizeFlags.ExpandFill;
		AddThemeConstantOverride("separation", 12);

		var defs = ClientSettingsRegistry
			.Definitions.Values.Where(x => x.SectionKey == SectionKey)
			.ToArray();

		foreach (var def in defs)
		{
			if (IsVoiceSetting(def.Key) && CoreUIRoot.For(this)?.Root?.Players.LocalPlayer?.CanVoiceChat != true)
			{
				continue;
			}

			if (
				def.IsAdvanced
				&& !ClientSettingsService.Instance.Get<bool>(
					ClientSettingKeys.Advanced.ShowAdvancedSettings
				)
			)
			{
				continue;
			}

			SettingRow row = new() { Definition = def, Context = ClientSettingsService.Instance };

			AddChild(row);
		}

		if (SectionKey == "advanced")
		{
			AddChild(new HSeparator());
			AddChild(
				GD.Load<PackedScene>("res://scenes/shared/settings/licenses_row.tscn")
					.Instantiate<UIViewLicensesRow>()
			);
		}

		base._Ready();
	}

	private static bool IsVoiceSetting(string key) =>
		key
			is ClientSettingKeys.Audio.MicrophoneInputDevice
				or ClientSettingKeys.Audio.MicrophoneVolume
				or ClientSettingKeys.Audio.VoiceChatVolume;
}
