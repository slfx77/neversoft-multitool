// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

/// <summary>The scenes of Disney's Extreme Skate Adventure for the Xbox: those of THPS4 for Windows, with the bones of each sector.</summary>
public sealed class DisneyXboxSceneTests(TestPaths paths)
{
    private const string Build = "Disney's Extreme Skate Adventure (2003-6-19, Xbox - Final)";

    [Fact]
    public void Parse_ReadsAModelToItsEnd()
    {
        var file = Directory.EnumerateFiles(Root(), "goal_stat_balance.mdl.xbx", SearchOption.AllDirectories).First();

        var mesh = Assert.Single(Assert.Single(XbxSceneFile.Parse(file).Sectors).Meshes);

        Assert.Equal(40, mesh.Vertices.Length);
        Assert.Equal(77, mesh.FaceIndices.Length);
    }

    [CorpusFact]
    public void Parse_ReadsEveryScene()
    {
        var files = Directory.EnumerateFiles(Root(), "*.xbx", SearchOption.AllDirectories)
            .Where(static file => new[] { ".scn.xbx", ".mdl.xbx", ".skin.xbx" }
                .Any(kind => file.EndsWith(kind, StringComparison.OrdinalIgnoreCase))).ToList();

        Assert.Equal(411, files.Count);
        Assert.All(files, static file => Assert.NotEmpty(XbxSceneFile.Parse(file).Sectors));
    }

    private string Root()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build));
        Assert.SkipWhen(!Directory.Exists(root), "The Xbox game is unavailable.");
        return root;
    }
}
