// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Text.Json.Serialization;

namespace BrickVerse.Schemas.API;

public struct CreatorAuthResponse
{
	[JsonPropertyName("token")]
	public string Token { get; set; }

	[JsonPropertyName("userID")]
	public string userID { get; set; }

	[JsonPropertyName("placeID")]
	public int? PlaceID { get; set; }
}

public struct CreatorGuildItem
{
	[JsonPropertyName("id")]
	public string Id { get; set; }

	[JsonPropertyName("name")]
	public string Name { get; set; }

	[JsonPropertyName("canEditWorlds")]
	public bool CanEditWorlds { get; set; }
}

public sealed class CreatorGuildResponse
{
	[JsonPropertyName("success")]
	public bool Success { get; set; }

	[JsonPropertyName("guilds")]
	public CreatorGuildItem[] Guilds { get; set; } = [];

	[JsonPropertyName("pagination")]
	public CreatorGuildPagination? Pagination { get; set; }
}

public sealed class CreatorGuildPagination
{
	[JsonPropertyName("page")]
	public int Page { get; set; }

	[JsonPropertyName("pages")]
	public int Pages { get; set; }

	[JsonPropertyName("total")]
	public int Total { get; set; }
}

public struct CreatorPlaceItem
{
	[JsonPropertyName("owner")]
	public string? Owner { get; set; }

	[JsonPropertyName("status")]
	public string? Status { get; set; }

	[JsonPropertyName("id")]
	[JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
	public long Id { get; set; }

	[JsonPropertyName("worldId")]
	[JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
	public long? WorldId { get; set; }

	[JsonPropertyName("universeId")]
	[JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
	public long? UniverseId { get; set; }

	[JsonPropertyName("name")]
	public string Name { get; set; }

	[JsonPropertyName("description")]
	public string Description { get; set; }

	[JsonPropertyName("createdAt")]
	public DateTime CreatedAt { get; set; }

	[JsonPropertyName("updatedAt")]
	public DateTime? UpdatedAt { get; set; }

	[JsonPropertyName("iconUrl")]
	public string IconUrl { get; set; }
}

public struct CreatorAssetItem
{
	[JsonPropertyName("id")]
	public long Id { get; set; }

	[JsonPropertyName("name")]
	public string Name { get; set; }

	[JsonPropertyName("description")]
	public string Description { get; set; }

	[JsonPropertyName("assetType")]
	public string Type { get; set; }

	[JsonPropertyName("creatorType")]
	public string CreatorType { get; set; }

	[JsonPropertyName("createdAt")]
	public DateTime CreatedAt { get; set; }

	[JsonPropertyName("updatedAt")]
	public DateTime? UpdatedAt { get; set; }

	[JsonPropertyName("textureUrl")]
	public string? IconUrl { get; set; }

	[JsonPropertyName("assetCategory")]
	public string Category { get; set; }
}

public sealed class CreatorAssetPage
{
	public CreatorAssetItem[] Items { get; init; } = [];
	public string? NextCursor { get; init; }
}

public struct CreatorPublishResponse
{
	[JsonPropertyName("success")]
	public bool Success { get; set; }

	[JsonPropertyName("link")]
	public string Link { get; set; }

	[JsonPropertyName("worldId")]
	public long WorldId { get; set; }

	[JsonPropertyName("universeId")]
	public long UniverseId { get; set; }
}

public sealed class CreatorGuildsResponse
{
	public CreatorGuildItem[] Guilds { get; set; } = [];
	public PaginationInfo Pagination { get; set; } = new();
}

public sealed class PaginationInfo
{
	public int Page { get; set; }
	public int Limit { get; set; }
	public int Total { get; set; }
	public int TotalPages { get; set; }
	public bool HasNextPage { get; set; }
	public bool HasPreviousPage { get; set; }
}

public sealed class CreatorLatestBinaryResponse
{
	[JsonPropertyName("url")]
	public string Url { get; set; } = string.Empty;

	[JsonPropertyName("createdAt")]
	public DateTime CreatedAt { get; set; }

	[JsonPropertyName("version")]
	public string Version { get; set; } = string.Empty;

	[JsonPropertyName("buildNumber")]
	public int? BuildNumber { get; set; }

	[JsonPropertyName("platform")]
	public string Platform { get; set; } = string.Empty;

	[JsonPropertyName("branch")]
	public string Branch { get; set; } = string.Empty;

	[JsonPropertyName("app")]
	public string App { get; set; } = string.Empty;
}

public sealed class CreatorWorldListResponse
{
	[JsonPropertyName("success")]
	public bool Success { get; set; }

	[JsonPropertyName("games")]
	public CreatorWorldListItem[] Games { get; set; } = [];
}

public sealed class CreatorWorldListItem
{
	[JsonPropertyName("createdAt")]
	public DateTime CreatedAt { get; set; }

	[JsonPropertyName("updatedAt")]
	public DateTime? UpdatedAt { get; set; }

	[JsonPropertyName("universeId")]
	[JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
	public long UniverseId { get; set; }

	[JsonPropertyName("id")]
	[JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
	public long Id { get; set; }

	[JsonPropertyName("name")]
	public string Name { get; set; } = string.Empty;

	[JsonPropertyName("description")]
	public string Description { get; set; } = string.Empty;

	[JsonPropertyName("thumbnailUrl")]
	public string ThumbnailUrl { get; set; } = string.Empty;

	[JsonPropertyName("visitCount")]
	public long VisitCount { get; set; }

	[JsonPropertyName("likeCount")]
	public long LikeCount { get; set; }
}

[JsonSerializable(typeof(CreatorWorldListResponse))]
[JsonSerializable(typeof(CreatorWorldListItem))]
[JsonSerializable(typeof(CreatorWorldListItem[]))]
[JsonSerializable(typeof(CreatorPublishResponse))]
[JsonSerializable(typeof(CreatorPlaceItem))]
[JsonSerializable(typeof(CreatorPlaceItem[]))]
[JsonSerializable(typeof(CreatorAuthResponse))]
[JsonSerializable(typeof(CreatorGuildResponse))]
[JsonSerializable(typeof(CreatorGuildItem))]
[JsonSerializable(typeof(CreatorGuildItem[]))]
[JsonSerializable(typeof(CreatorGuildPagination))]
[JsonSerializable(typeof(CreatorLatestBinaryResponse))]
[JsonSerializable(typeof(DateTime))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(string))]
internal partial class CreatorAPIGenerationContext : JsonSerializerContext { }
