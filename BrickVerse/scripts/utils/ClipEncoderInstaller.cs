using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace BrickVerse.Utils;

internal static class ClipEncoderInstaller
{
	private const string Release = "b6.1.1";
	private static readonly System.Net.Http.HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(3) };
	private static readonly SemaphoreSlim InstallLock = new(1);

	internal static async Task<string> EnsureAsync()
	{
		string os = OS.GetName();
		var arch = RuntimeInformation.OSArchitecture;
		var (platform, digest) = (os, arch) switch
		{
			("Windows", Architecture.X64 or Architecture.Arm64) => ("win32-x64", "04e1307997530f9cf2fe35cba2ca7e8875ca91da02f89d6c7243df819c94ad00"),
			("Linux", Architecture.X64) => ("linux-x64", "e7e7fb30477f717e6f55f9180a70386c62677ef8a4d4d1a5d948f4098aa3eb99"),
			("Linux", Architecture.Arm64) => ("linux-arm64", "6bb182d0d75d23028db82e9e4f723ca69b853d055698486e6984ddb2c06fb8ce"),
			("macOS", Architecture.Arm64) => ("darwin-arm64", "a90e3db6a3fd35f6074b013f948b1aa45b31c6375489d39e572bea3f18336584"),
			("macOS", Architecture.X64) => ("darwin-x64", "ebdddc936f61e14049a2d4b549a412b8a40deeff6540e58a9f2a2da9e6b18894"),
			_ => throw new PlatformNotSupportedException("Clip recording is available on supported desktop clients."),
		};
		string root = ProjectSettings.GlobalizePath($"user://clip-tools/{Release}/{platform}");
		string path = Path.Combine(root, os == "Windows" ? "ffmpeg.exe" : "ffmpeg");
		await InstallLock.WaitAsync();
		try
		{
			if (File.Exists(path) && await MatchesAsync(path, digest))
				return path;
			Directory.CreateDirectory(root);
			string staging = Path.Combine(root, Guid.NewGuid().ToString("N") + ".download");
			try
			{
				using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
				using var response = await Http.GetAsync(
					$"https://github.com/eugeneware/ffmpeg-static/releases/download/{Release}/ffmpeg-{platform}",
					HttpCompletionOption.ResponseHeadersRead, timeout.Token);
				response.EnsureSuccessStatusCode();
				await using (var remote = await response.Content.ReadAsStreamAsync(timeout.Token))
				await using (var output = File.Create(staging))
				{
					byte[] buffer = new byte[128 * 1024];
					long size = 0;
					int read;
					while ((read = await remote.ReadAsync(buffer, timeout.Token)) > 0)
					{
						size += read;
						if (size > 100 * 1024 * 1024)
							throw new InvalidDataException("FFmpeg download exceeded its expected size.");
						await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
					}
				}
				if (!await MatchesAsync(staging, digest))
					throw new InvalidDataException("The downloaded FFmpeg checksum did not match.");
				if (!OperatingSystem.IsWindows())
					File.SetUnixFileMode(staging, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
				File.Move(staging, path, overwrite: true);
				return path;
			}
			finally
			{
				if (File.Exists(staging)) File.Delete(staging);
			}
		}
		finally { InstallLock.Release(); }
	}

	private static async Task<bool> MatchesAsync(string path, string digest)
	{
		await using var stream = File.OpenRead(path);
		byte[] hash = await SHA256.HashDataAsync(stream);
		return Convert.ToHexString(hash).Equals(digest, StringComparison.OrdinalIgnoreCase);
	}
}
