// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using Godot;

namespace BrickVerse.Datamodel;

/// <summary>Maps website marketplace mesh offsets onto the engine avatar rig.</summary>
internal static class MarketplaceRig
{
	// CharacterPreview.tsx centers ClassicPose.obj using these vertical bounds.
	private const float CharacterBoundsMinY = -0.4980669915676117f;
	private const float CharacterBoundsMaxY = 0.421999990940094f;
	private const float CharacterCenterY = (CharacterBoundsMinY + CharacterBoundsMaxY) * 0.5f;
	private const float RigOffsetY = 0.5f + 0.17f;

	public static Vector3 ToLocal(Vector3 meshPos) =>
		(meshPos - new Vector3(0, CharacterCenterY, 0)) * Mesh.ImportedAssetScale
		+ Vector3.Up * RigOffsetY;

	public static Vector3 FromLocal(Vector3 local) =>
		(local - Vector3.Up * RigOffsetY) / Mesh.ImportedAssetScale
		+ new Vector3(0, CharacterCenterY, 0);

	public static BrickversianModel.CharacterAttachmentEnum AttachmentFor(string? accessoryType)
	{
		string normalized = (accessoryType ?? "")
			.Replace("_", "", StringComparison.Ordinal)
			.Replace("-", "", StringComparison.Ordinal)
			.Replace(" ", "", StringComparison.Ordinal)
			.ToLowerInvariant();

		return normalized switch
		{
			"neckaccessory" or "frontaccessory" or "backaccessory" or "shoulderaccessory" =>
				BrickversianModel.CharacterAttachmentEnum.UpperTorso,
			"waistaccessory" => BrickversianModel.CharacterAttachmentEnum.LowerTorso,
			_ => BrickversianModel.CharacterAttachmentEnum.Head,
		};
	}
}
