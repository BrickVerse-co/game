using System.Reflection;
using BrickVerse.Attributes;
using BrickVerse.Datamodel.Services;

namespace BrickVerse.Tests;

public sealed class StreamingServiceTests
{
	[Fact]
	public void InstanceStreamingIsEnabledByDefault()
	{
		PropertyInfo enabledProperty = typeof(StreamingService).GetProperty(
			nameof(StreamingService.Enabled)
		)!;
		DefaultValueAttribute defaultValue = enabledProperty.GetCustomAttribute<DefaultValueAttribute>()!;

		Assert.True(StreamingService.DefaultEnabled);
		Assert.Equal(StreamingService.DefaultEnabled, defaultValue.DefaultValue);
	}

	[Theory]
	[InlineData(true, false, false, true)]
	[InlineData(true, false, true, false)]
	[InlineData(true, true, false, false)]
	[InlineData(false, false, false, false)]
	public void LocalVisibilityStreamingDoesNotOverrideServerResidency(
		bool enabled,
		bool isServer,
		bool clientConnected,
		bool expected
	)
	{
		Assert.Equal(
			expected,
			StreamingService.ShouldUseLocalVisibilityStreaming(enabled, isServer, clientConnected)
		);
	}
}
