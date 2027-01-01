// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using BrickVerse.Creator.Utils;
using BrickVerse.Formats;
using Godot;

namespace BrickVerse.Creator.UI;

internal sealed class ExportAuthorization
{
	internal string Id { get; }
	internal long WorldId { get; private init; }
	private ExportAuthorization(string id) => Id = Guid.Parse(id).ToString();

	internal static async Task<ExportAuthorization> Begin(string policy, long world, int target,
		string channel, int mode, string version)
	{
		JsonObject request = new()
		{
			["accepted"] = true, ["policyVersion"] = policy,
			["platform"] = new[] { "windows", "macos", "linux", "package" }[target],
			["networking"] = new[] { "offline", "brickverse", "custom" }[mode],
			["channel"] = channel, ["buildVersion"] = version,
		};
		if (world > 0) request["worldId"] = world.ToString();
		using var response = await CreatorAPI.ExportRequest("authorize", request);
		return new(response.RootElement.GetProperty("id").GetString()!) { WorldId = world };
	}

	internal async Task Seal(MemoryStream package)
	{
		byte[] bytes = package.GetBuffer();
		int length = checked((int)package.Length);
		if (length < 22 || BitConverter.ToUInt32(bytes, length - 22) != 0x06054b50 ||
			BitConverter.ToUInt16(bytes, length - 2) != 0)
			throw new InvalidDataException("Expected an export archive without a comment.");
		bytes[length - 2] = ExportSignature.Length;
		string digest = await Task.Run(() => Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, length))));
		using var response = await CreatorAPI.ExportRequest(Id + "/sign", new()
		{
			["digest"] = digest, ["bytes"] = length + ExportSignature.Length,
		});
		string signature = response.RootElement.GetProperty("signature").GetString()!;
		ExportSignature.Check(digest, signature);
		package.Position = length;
		package.Write(Encoding.ASCII.GetBytes(signature));
	}

	internal async Task<bool> Finish(string outcome)
	{
		try
		{
			using var result = await CreatorAPI.ExportRequest(Id + "/finish", new() { ["outcome"] = outcome });
			return result.RootElement.GetProperty("recorded").GetBoolean();
		}
		catch (Exception) { GD.PushWarning("Export outcome could not be reported."); return false; }
	}
}
