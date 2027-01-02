using System;
using System.Linq;
using BrickVerse.Datamodel;
using BrickVerse.Datamodel.Services;
using BrickVerse.DocsGen;

namespace BrickVerse.Tests;

public sealed class APIReferenceGeneratorTests
{
	[Fact]
	public void ScriptEnumMapIncludesEnumsExposedByCreatorAndClientApis()
	{
		Assert.Equal(typeof(GameSetting.SettingTypeEnum), ScriptService.EnumMap["SettingType"]);
		Assert.Equal(typeof(PathStatus), ScriptService.EnumMap["PathStatus"]);
		Assert.Equal(
			typeof(PCGSpline.InterpolationModeEnum),
			ScriptService.EnumMap["InterpolationMode"]
		);
		Assert.Equal(typeof(AdShape), ScriptService.EnumMap["AdShape"]);
	}

	[Fact]
	public void CachedCreatorDefinitionsAreIncompleteWhenAnEnumIsMissing()
	{
		string definitions = string.Join(
			System.Environment.NewLine,
			ScriptService.EnumMap.SelectMany(pair =>
				LuaDefinitionGenerator
					.GetEnumDeclarationLines(pair.Key, pair.Value.Name)
				.Concat(LuaDefinitionGenerator.GetEnumOptionLines(pair.Key, Enum.GetNames(pair.Value)))
			)
		);
		string missingEnum = definitions.Replace(
			"declare class PathStatus extends Enum",
			"",
			StringComparison.Ordinal
		);
		string missingEnumOption = definitions.Replace(
			"\tSuccess:PathStatus",
			"",
			StringComparison.Ordinal
		);

		Assert.True(LuaDefinitionGenerator.ContainsAllEnums(definitions));
		Assert.False(LuaDefinitionGenerator.ContainsAllEnums(missingEnum));
		Assert.False(LuaDefinitionGenerator.ContainsAllEnums(missingEnumOption));
	}

	[Fact]
	public void EnumsWithoutAnAliasNameUseOneLuauClassDeclaration()
	{
		Assert.Equal(
			["declare class PathStatus extends Enum"],
			LuaDefinitionGenerator.GetEnumDeclarationLines("PathStatus", "PathStatus")
		);
		Assert.Equal(
			["declare class SettingType end", "declare class SettingTypeEnum extends Enum"],
			LuaDefinitionGenerator.GetEnumDeclarationLines("SettingType", "SettingTypeEnum")
		);
	}
}
