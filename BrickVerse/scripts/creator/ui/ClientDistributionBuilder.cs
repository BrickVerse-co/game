using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using BrickVerse.Formats;
using BrickVerse.Schemas.Progress;

namespace BrickVerse.Creator.UI;

internal static class ClientDistributionBuilder
{
	public static async Task<string> BuildAsync(ExportAuthorization authorization,
		string project, string output, string template, string name, string version,
		ClientExportMode mode, int target, bool sign, string tool, string identity,
		IProgress<LoadOverlayProgress> progress, long menuWorldId = 0, DistributionProfile? distribution = null)
	{
		if (string.IsNullOrWhiteSpace(output) || !Directory.Exists(output))
			throw new InvalidOperationException("Choose an existing output directory.");
		foreach (string value in new[] { name, version })
			if (string.IsNullOrWhiteSpace(value) || value is "." or ".." || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
				throw new InvalidOperationException("Enter a valid product name and version.");
		if (target != 3 && !Directory.Exists(template))
			throw new InvalidOperationException("Choose an extracted client template for the selected platform.");
		if (sign && target != 0 && string.IsNullOrWhiteSpace(identity))
			throw new InvalidOperationException("Enter a signing identity.");
		if (sign && ((target == 0 && !OperatingSystem.IsWindows()) || (target == 1 && !OperatingSystem.IsMacOS())))
			throw new InvalidOperationException("Sign Windows builds on Windows and macOS builds on macOS.");
		distribution?.Validate(target, version);
		string platform = new[] { "windows", "macos", "linux", "package" }[target];
		string destination = Path.Combine(output, $"{name}-{version}-{platform}-{mode.ToString().ToLowerInvariant()}{distribution?.Suffix}");
		if (Directory.Exists(destination) || File.Exists(destination + ".zip") || File.Exists(destination + ".bvxlo"))
			throw new IOException("A build with this name and version already exists. Choose another version or output folder.");
		if (target == 3)
		{
			await PackedFormat.PackOfflineProjectToFile(authorization, name, project, destination + ".bvxlo", mode, progress, menuWorldId, distribution?.Endpoint,
				distribution?.StoreName ?? "Direct", distribution?.StorePage);
			return destination + ".bvxlo";
		}
		string source = Path.GetFullPath(template);
		string fullDestination = Path.GetFullPath(destination);
		if (fullDestination.StartsWith(source.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
			throw new InvalidOperationException("Choose an output directory outside the client template.");
		string? app = target == 1 ? Directory.EnumerateDirectories(source, "*.app").SingleOrDefault() : null;
		string executable = target switch
		{
			0 => Path.Combine(source, "BrickVerse.exe"),
			1 => app ?? throw new InvalidOperationException("The template must contain one .app bundle."),
			_ => Path.Combine(source, "BrickVerse.x86_64")
		};
		if (target != 1 && !File.Exists(executable))
			throw new InvalidOperationException("The selected template does not contain the expected desktop client.");
		string staging = destination + ".building-" + Guid.NewGuid().ToString("N");
		Directory.CreateDirectory(staging);
		string bundle = Path.Combine(staging, Path.GetFileName(executable));
		string packageDirectory = target == 1 ? Path.Combine(bundle, "Contents", "MacOS") : staging;
		try
		{
			progress.Report(new() { Status = "Copying runtime template..." });
			await Task.Run(() => CopyDirectory(source, staging));
			distribution?.Install(packageDirectory);
			if (target == 2 && !OperatingSystem.IsWindows())
				File.SetUnixFileMode(bundle, File.GetUnixFileMode(bundle) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
			await PackedFormat.PackOfflineProjectToFile(authorization, name, project, Path.Combine(packageDirectory, "experience.bvxlo"), mode, progress, menuWorldId, distribution?.Endpoint,
				distribution?.StoreName ?? "Direct", distribution?.StorePage);
			if (sign && target == 0)
			{
				progress.Report(new() { Status = "Signing and verifying Windows executable..." });
				string[] certificate = string.IsNullOrWhiteSpace(identity) ? ["/a"] : ["/sha1", identity.Trim()];
				await Run(tool, "signtool", ["sign", .. certificate, "/fd", "SHA256", "/tr", "https://timestamp.digicert.com", "/td", "SHA256", bundle]);
				await Run(tool, "signtool", "verify", "/pa", bundle);
			}
			if (sign && target == 1)
			{
				progress.Report(new() { Status = "Signing and verifying macOS application..." });
				await Run(tool, "codesign", "--force", "--deep", "--options", "runtime", "--timestamp", "--sign", identity, bundle);
				await Run(tool, "codesign", "--verify", "--deep", "--strict", bundle);
			}
			progress.Report(new() { Status = "Creating distribution archive..." });
			string archive = staging + ".zip";
			if (OperatingSystem.IsMacOS() && target == 1)
				await Run("", "ditto", "-c", "-k", "--sequesterRsrc", staging, archive);
			else
				await Task.Run(() => ZipFile.CreateFromDirectory(staging, archive));
			if (sign && target == 2)
			{
				await Run(tool, "gpg", "--batch", "--local-user", identity, "--detach-sign", archive);
				await Run(tool, "gpg", "--batch", "--verify", archive + ".sig", archive);
			}
			if (distribution is { Channel: > 0, GenerateUpload: true })
			{
				string launch = target == 1
					? Path.GetRelativePath(staging, Directory.EnumerateFiles(packageDirectory).First(f => !Path.HasExtension(f)))
					: Path.GetFileName(bundle);
				distribution.WriteRecipe(destination, launch, version);
			}
			File.Move(archive, destination + ".zip");
			if (sign && target == 2)
				File.Move(archive + ".sig", destination + ".zip.sig");
			Directory.Move(staging, destination);
			return destination + ".zip";
		}
		finally
		{
			if (Directory.Exists(staging)) Directory.Delete(staging, true);
			File.Delete(staging + ".zip");
			File.Delete(staging + ".zip.sig");
		}
	}

	private static void CopyDirectory(string source, string destination)
	{
		Directory.CreateDirectory(destination);
		foreach (FileSystemInfo item in new DirectoryInfo(source).EnumerateFileSystemInfos())
		{
			string target = Path.Combine(destination, item.Name);
			if (item.LinkTarget is string link)
			{
				if (item is DirectoryInfo) Directory.CreateSymbolicLink(target, link);
				else File.CreateSymbolicLink(target, link);
			}
			else if (item is DirectoryInfo)
				CopyDirectory(item.FullName, target);
			else
			{
				File.Copy(item.FullName, target);
				if (!OperatingSystem.IsWindows())
					File.SetUnixFileMode(target, File.GetUnixFileMode(item.FullName));
			}
		}
	}

	private static async Task Run(string tool, string fallback, params string[] args)
	{
		ProcessStartInfo info = new(string.IsNullOrWhiteSpace(tool) ? fallback : tool)
		{
			UseShellExecute = false, CreateNoWindow = true,
			RedirectStandardOutput = true, RedirectStandardError = true
		};
		foreach (string arg in args) info.ArgumentList.Add(arg);
		using Process process = Process.Start(info) ?? throw new IOException("Could not start " + fallback);
		Task<string> stdout = process.StandardOutput.ReadToEndAsync();
		Task<string> stderr = process.StandardError.ReadToEndAsync();
		await process.WaitForExitAsync();
		if (process.ExitCode != 0)
			throw new IOException($"{fallback} failed: {await stderr}\n{await stdout}");
	}
}
