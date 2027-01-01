// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace BrickVerse.Creator.UI;

internal sealed record DistributionProfile(
	int Channel, string AppId, string Depot, string Organization, string Product,
	string Artifact, string Bridge, string? Endpoint, bool GenerateUpload = true, string EpicSlug = "")
{
	internal string StoreName => Channel switch { 1 => "Steam", 2 => "Epic", _ => "Direct" };
	internal string? StorePage => Channel switch
	{
		1 when AppId.Length > 0 => "https://store.steampowered.com/app/" + AppId + "/",
		2 when EpicSlug.Length > 0 => "https://store.epicgames.com/p/" + EpicSlug,
		_ => null,
	};
	internal string Suffix => Channel switch { 1 => "-steam", 2 => "-epic", _ => "" };
	private string Runtime => Channel == 1 ? "steam_api64.dll" : "EOSSDK-Win64-Shipping.dll";

	internal void Validate(int target, string version)
	{
		if (Endpoint != null) BrickVerse.Datamodel.Services.CloudworksService.ParseEndpoint(Endpoint);
		if (Channel == 0) return;
		if (target == 3) throw new InvalidDataException("Store delivery requires a desktop target.");
		static bool Number(string id) => uint.TryParse(id, out var n) && n > 0 && n.ToString() == id;
		static bool Identifier(string id) => Regex.IsMatch(id, @"\A[A-Za-z0-9_.-]{1,100}\z");
		if (Channel == 1 && (GenerateUpload || Bridge.Length > 0 || AppId.Length > 0) && !Number(AppId))
			throw new InvalidDataException("Enter a numeric Steam App ID or leave it blank for a local build without native integration.");
		if (Channel == 1 && GenerateUpload && !Number(Depot))
			throw new InvalidDataException("Enter a numeric Steam Depot ID for SteamPipe.");
		if (Channel == 2 && EpicSlug.Length > 0 && (EpicSlug.Length > 160 || !Regex.IsMatch(EpicSlug, @"\A[a-z0-9]+(-[a-z0-9]+)*\z")))
			throw new InvalidDataException("Enter only the Epic store page slug, such as my-game.");
		if (Channel == 2 && GenerateUpload && (!Identifier(Organization) || !Identifier(Product) || !Identifier(Artifact) || !Identifier(version)))
			throw new InvalidDataException("Check the Epic organization, product, artifact and build version.");
		if (Bridge.Length == 0) return;
		if (target != 0) throw new InvalidDataException("Native store integration currently requires Windows x64.");
		foreach (string file in new[] { Runtime, "BrickVerseStore.dll" })
			if (!File.Exists(Path.Combine(Bridge, file))) throw new FileNotFoundException("Missing " + file);
	}

	internal void Install(string folder)
	{
		if (Channel == 0 || Bridge.Length == 0) return;
		foreach (string file in new[] { Runtime, "BrickVerseStore.dll" })
			File.Copy(Path.Combine(Bridge, file), Path.Combine(folder, file));
		File.WriteAllText(Path.Combine(folder, "store-runtime.txt"), Channel == 1 ? AppId : "0");
	}

	// Write beside the build so neither the archive nor the depot contains upload configuration.
	internal void WriteRecipe(string destination, string launch, string version)
	{
		if (Channel == 0 || !GenerateUpload) return;
		string folder = Path.GetFileName(destination);
		if (Channel == 1)
		{
			if (folder.IndexOfAny(['"', '\\', '\n', '\r', '$']) >= 0)
				throw new InvalidDataException("Use a simple product name and version for SteamPipe.");
			File.WriteAllText(destination + ".vdf", $$"""
				"AppBuild"
				{
				    "AppID" "{{AppId}}"
				    "Desc" "BrickVerse desktop build"
				    "ContentRoot" "./{{folder}}"
				    "BuildOutput" "./steam-output"
				    "Depots"
				    {
				        "{{Depot}}"
				        {
				            "FileMapping"
				            {
				                "LocalPath" "*"
				                "DepotPath" "."
				                "Recursive" "1"
				            }
				        }
				    }
				}
				""");
			return;
		}
		static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
		File.WriteAllText(destination + ".ps1", $$"""
			$ErrorActionPreference = 'Stop'
			if (!$env:BPT_CLIENT_ID -or !$env:BPT_CLIENT_SECRET) { throw 'Set BPT_CLIENT_ID and BPT_CLIENT_SECRET in the publishing environment.' }
			$build = Join-Path $PSScriptRoot {{Quote(folder)}}
			$cloud = Join-Path $PSScriptRoot 'epic-cloud'
			$launch = {{Quote(launch.Replace('\\', '/'))}}
			& BuildPatchTool -mode=UploadBinary -OrganizationId={{Organization}} -ProductId={{Product}} -ArtifactId={{Artifact}} "-ClientId=$env:BPT_CLIENT_ID" -ClientSecretEnvVar=BPT_CLIENT_SECRET "-BuildRoot=$build" "-CloudDir=$cloud" -BuildVersion={{version}} "-AppLaunch=$launch" '-AppArgs='
			exit $LASTEXITCODE
			""");
	}
}
