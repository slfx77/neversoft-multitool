// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;
using Slfx77.Multitool.Core.Workflows;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>The levels of Disney's Extreme Skate Adventure, which has everything in packages.</summary>
public sealed class DisneyLevelTests(TestPaths paths)
{
    private const string Xbox = "Disney's Extreme Skate Adventure (2003-6-19, Xbox - Final)/data";
    private const string GameCube = "Disney's Extreme Skate Adventure (2003-9-3, GC - Final)/pre";
    private const string Ps2 = "Disney's Extreme Skate Adventure (2003-6-30, PS2 - Final)/SKATE4";

    [Theory]
    [InlineData("HUB", 359)]
    [InlineData("SkateShop", 79)]
    public void Parse_ReadsTheTexturesBehindAGroupWithATail(string level, int count)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        var file = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Ps2.Split('/')[0]), "SKATE4", "pre", level + "Scn", "Levels", level,
            level + ".tex.ps2");
        Assert.SkipWhen(!File.Exists(file), $"The level {level} is unavailable.");

        var result = Ps2TexFile.Parse(file);

        Assert.Equal(count, result.Textures.Count);
        Assert.All(result.Textures, static texture => Assert.True(texture.Checksum > ushort.MaxValue));
    }

    [Theory]
    [InlineData("HUB")]
    [InlineData("SkateShop")]
    [InlineData("ToyStory_Bedroom")]
    [InlineData("pizza")]
    public void BuildMapping_FindsTheTextureOfEverySurface(string level)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        var file = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Ps2.Split('/')[0]), "SKATE4", "pre", level + "Scn", "Levels", level, level);
        Assert.SkipWhen(!File.Exists(file + ".tex.ps2"), $"The level {level} is unavailable.");

        var places = Ps2VramAllocator.BuildMapping(file + ".tex.ps2");
        var surfaces = Ps2GeomFile.Parse(File.ReadAllBytes(file + ".geom.ps2")).Leaves.Where(static surface => surface.DmaTex0 != 0).ToArray();

        Assert.NotEmpty(surfaces);
        Assert.All(surfaces, surface => Assert.Contains(Ps2VramAllocator.DecodeTex0Key(surface.DmaTex0, surface.GroupChecksum), places.Keys));
    }

    [Theory]
    [InlineData(Xbox, "PrideRock", ".scn.xbx", true)]
    [InlineData(Xbox, "ToyStory_Bedroom", ".scn.xbx", false)]
    [InlineData(GameCube, "PrideRock", ".scn.ngc", true)]
    [InlineData(GameCube, "ToyStory_Bedroom", ".scn.ngc", false)]
    [InlineData(Ps2, "PrideRock", ".geom.ps2", true)]
    [InlineData(Ps2, "ToyStory_Bedroom", ".geom.ps2", false)]
    public void Parse_PutsTheSkyThePropsAndTheCharactersIn(string build, string level, string suffix, bool hasSky)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        var parts = build.Split('/');
        var file = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(parts[0]), parts[1],
            parts[1] == "pre" ? string.Empty : "pre", level + "Scn", "Levels", level,
            level + suffix);
        Assert.SkipWhen(!File.Exists(file), $"The level {level} is unavailable.");

        var (meshes, textures) = (new LoadTally(), new LoadTally());
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Meshes = meshes,
            Textures = textures,
            Source = new FileSystemAssetSource(file),
            FileName = level + suffix,
            OutputStem = level,
            SourceKind = suffix == ".geom.ps2" ? ModelSourceKind.Ps2Geom : ModelSourceKind.XbxScene,
            VisibilityOverrides = new Dictionary<string, bool>
            {
                // Most props and characters come with a goal.
                [LevelNodes.ScriptedModelsId] = true,
                [LevelNodes.ScriptedPeopleId] = true
            },
            CancellationToken = TestContext.Current.CancellationToken
        });

        Assert.Equal(hasSky, document.Meshes.Exists(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal)));
        Assert.Contains(document.Meshes, static mesh => mesh.Name.StartsWith(LevelModels.Prefix, StringComparison.Ordinal));
        Assert.Contains(document.Meshes, static mesh => mesh.Name.StartsWith(LevelPeople.Prefix, StringComparison.Ordinal));
        Assert.True(meshes.Done > 100 && meshes.Done == meshes.Total, $"{meshes.Done} of {meshes.Total} meshes were counted.");
        Assert.Equal((document.Textures.Count, document.Textures.Count), (textures.Done, textures.Total));
    }
}
