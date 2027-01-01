// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace BrickVerse.Creator.UI;

internal static class ExportRuntime
{
	private static readonly System.Net.Http.HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };
	private static readonly string[] Platforms = ["windows", "macos", "linux"];
	private static string Cache(int target) => ProjectSettings.GlobalizePath($"user://creator/runtimes/{Platforms[target]}");

	internal static string? Locate(string path, int target)
	{
		if (!Directory.Exists(path)) return null;
		if (target == 1)
			return Directory.EnumerateDirectories(path, "*.app", SearchOption.AllDirectories)
				.Where(app => Directory.Exists(Path.Combine(app, "Contents", "MacOS")))
				.Select(Path.GetDirectoryName).FirstOrDefault();
		return Directory.EnumerateFiles(path, target == 0 ? "BrickVerse.exe" : "BrickVerse.x86_64", SearchOption.AllDirectories)
			.Select(Path.GetDirectoryName).FirstOrDefault();
	}

	internal static string? Installed(int target)
	{
		if (target == 3) return null;
		string cache = Cache(target);
		if (!Directory.Exists(cache)) return null;
		foreach (string folder in Directory.EnumerateDirectories(cache, "release-*").OrderByDescending(Directory.GetLastWriteTimeUtc))
			if (Locate(folder, target) is { } path) return path;
		return null;
	}

	internal static async Task<string> Download(int target, IProgress<string> status, CancellationToken cancellation)
	{
		string platform = Platforms[target];
		string cache = Cache(target);
		status.Report("Checking the stable " + platform + " release…");
		using var manifest = JsonDocument.Parse(await Http.GetStringAsync(
			$"https://api.brickverse.gg/api/v3/binaries/{platform}/prod/client", cancellation));
		string version = manifest.RootElement.GetProperty("version").GetString() ?? "";
		if (version.Length == 0 || version.Length > 80 || version.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '+' or '_')))
			throw new InvalidDataException("Invalid runtime release version.");
		var uri = new Uri(manifest.RootElement.GetProperty("url").GetString()!);
		if (uri.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("Runtime download requires HTTPS.");
		string destination = Path.Combine(cache, "release-" + version);
		if (Locate(destination, target) is { } installed) return installed;
		string temp = Path.Combine(cache, Guid.NewGuid().ToString("N"));
		string archive = temp + ".zip";
		Directory.CreateDirectory(temp);
		try
		{
			using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellation);
			response.EnsureSuccessStatusCode();
			await using (var input = await response.Content.ReadAsStreamAsync(cancellation))
			await using (var output = File.Create(archive))
			{
				byte[] buffer = new byte[131072];
				long previous = -1;
				int count;
				while ((count = await input.ReadAsync(buffer, cancellation)) > 0)
				{
					await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
					long mb = output.Position >> 20;
					if (mb > 4096) throw new InvalidDataException("Runtime archive exceeds 4 GiB.");
					if (mb != previous) status.Report($"Downloading {version} • {mb} MB");
					previous = mb;
				}
			}
			status.Report("Installing runtime " + version + "…");
			await Task.Run(() =>
			{
				using var zip = ZipFile.OpenRead(archive);
				if (zip.Entries.Sum(entry => entry.Length) > 8L << 30)
					throw new InvalidDataException("Runtime exceeds 8 GiB unpacked.");
				zip.ExtractToDirectory(temp);
			}, cancellation);
			cancellation.ThrowIfCancellationRequested();
			if (Locate(temp, target) == null) throw new InvalidDataException("Release does not contain the selected platform client.");
			Directory.Move(temp, destination);
			return Locate(destination, target)!;
		}
		finally
		{
			File.Delete(archive);
			if (Directory.Exists(temp)) Directory.Delete(temp, true);
		}
	}

	internal static string SigningTool(int target)
	{
		if (target == 3) return "";
		string command = new[] { "signtool.exe", "codesign", OperatingSystem.IsWindows() ? "gpg.exe" : "gpg" }[target];
		if (target == 0 && OperatingSystem.IsWindows())
		{
			string sdk = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFilesX86), "Windows Kits", "10", "bin");
			if (Directory.Exists(sdk))
				foreach (var directory in Directory.EnumerateDirectories(sdk).OrderByDescending(p => p))
				{
					var path = Path.Combine(directory, "x64", command);
					if (File.Exists(path)) return path;
				}
		}
		return (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
			.Where(Path.IsPathFullyQualified).Select(folder => Path.Combine(folder, command)).FirstOrDefault(File.Exists) ?? "";
	}
}
