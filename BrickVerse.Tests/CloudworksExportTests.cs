using System;
using System.IO;
using BrickVerse.Creator.UI;
using BrickVerse.Datamodel.Services;

namespace BrickVerse.Tests;

public sealed class CloudworksExportTests
{
	[Theory]
	[InlineData("wss://play.example.com/arena", 443)]
	[InlineData("dtls://play.example.com:24221", 24221)]
	public void AcceptsSecureTransports(string url, int port) =>
		Assert.Equal(port, CloudworksService.ParseEndpoint(url).Port);

	[Theory]
	[InlineData("ws://play.example.com")]
	[InlineData("wss://user:password@play.example.com")]
	[InlineData("wss://play.example.com?token=test")]
	[InlineData("dtls://play.example.com")]
	[InlineData("dtls://play.example.com:9000/path")]
	[InlineData("dtls://play.example.com:0")]
	public void RejectsInvalidEndpoints(string url) =>
		Assert.Throws<ArgumentException>(() => CloudworksService.ParseEndpoint(url));

	private static DistributionProfile Profile(int channel) =>
		new(channel, "123", "456", "org", "product", "artifact", "", null);

	[Theory]
	[InlineData(1, "Steam")]
	[InlineData(2, "Epic")]
	public void LocalChannelRequiresNeitherSdkNorPartnerIds(int channel, string expected)
	{
		var profile = new DistributionProfile(channel, "", "", "", "", "", "", null, false);
		profile.Validate(0, "1.0");
		Assert.Equal(expected, profile.StoreName);
		Assert.Null(profile.StorePage);
		Assert.Throws<InvalidDataException>(() => (profile with { GenerateUpload = true }).Validate(0, "1.0"));
	}

	[Fact]
	public void PublicPagesUseFixedStoreOrigins()
	{
		var epic = Profile(2) with { EpicSlug = "arena-2", GenerateUpload = false };
		epic.Validate(0, "1");
		Assert.Equal("https://store.epicgames.com/p/arena-2", epic.StorePage);
		Assert.Equal("https://store.steampowered.com/app/123/", Profile(1).StorePage);
		Assert.Throws<InvalidDataException>(() => (epic with { EpicSlug = "../redirect" }).Validate(0, "1"));
	}

	[Fact]
	public void RejectsInvalidStoreTargets()
	{
		Assert.Throws<InvalidDataException>(() => Profile(1).Validate(3, "1"));
		Assert.Throws<InvalidDataException>(() => (Profile(1) with { AppId = "0" }).Validate(0, "1"));
		Assert.Throws<InvalidDataException>(() => Profile(2).Validate(0, "1;bad"));
		Assert.Throws<InvalidDataException>(() => (Profile(2) with { Bridge = "local" }).Validate(2, "1"));
	}

	[Theory]
	[InlineData(1, ".vdf")]
	[InlineData(2, ".ps1")]
	public void PublishingFilesStayOutsideBuild(int channel, string extension)
	{
		var root = Directory.CreateTempSubdirectory("bv-store-");
		string game = Path.Combine(root.FullName, "Player's Arena");
		Directory.CreateDirectory(game);
		try
		{
			var profile = Profile(channel);
			profile.Validate(0, "1.0");
			profile.WriteRecipe(game, "BrickVerse.exe", "1.0");
			Assert.Empty(Directory.GetFiles(game));
			string recipe = File.ReadAllText(game + extension);
			if (channel == 1)
			{
				Assert.Contains("\"AppID\" \"123\"", recipe);
				Assert.Contains("\"456\"", recipe);
				Assert.DoesNotContain("SetLive", recipe);
			}
			else
			{
				Assert.Contains("Player''s Arena", recipe);
				Assert.Contains("-ClientSecretEnvVar=BPT_CLIENT_SECRET", recipe);
				Assert.Contains("-ArtifactId=artifact", recipe);
			}
		}
		finally
		{
			File.Delete(game + extension);
			Directory.Delete(game);
			root.Delete();
		}
	}
}
