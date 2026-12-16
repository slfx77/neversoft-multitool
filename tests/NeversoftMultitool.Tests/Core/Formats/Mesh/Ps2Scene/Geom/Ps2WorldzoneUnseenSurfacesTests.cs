// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Surfaces that a level stores and the game never shows.</summary>
public sealed class Ps2WorldzoneUnseenSurfacesTests(TestPaths paths)
{
    [Fact]
    public void OccludersAreLeftOut()
    {
        // The passage holds four large walls without a picture, only there to hide the city behind them.
        var document = Level("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_bhsm.pak.ps2");

        Assert.NotEmpty(document.Meshes);
        Assert.All(document.Meshes.SelectMany(static mesh => mesh.Primitives),
            primitive => Assert.NotNull(document.Materials[primitive.MaterialIndex].TextureIndex));
    }

    [CorpusFact]
    public void FullyTransparentPicturesAreLeftOutWhereTheirTexelsAreTested()
    {
        var document = Level("Tony Hawk's Proving Ground (2007-9-2, PS2 - Final)", "z_slums.pak.ps2");

        Assert.NotEmpty(document.Materials);
        Assert.DoesNotContain(document.Materials, static material =>
            material.Name.StartsWith("tex_D5E64519", StringComparison.Ordinal) ||
            material.Name.StartsWith("tex_9AAC203B", StringComparison.Ordinal));
    }

    private ModelDocument Level(string build, string name)
    {
        var path = paths.FindSampleFile(build, name);
        Assert.SkipWhen(path is null, "The game is not available");
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            FileName = name,
            OutputStem = name[..name.IndexOf('.')],
            Source = new FileSystemAssetSource(path),
            SourceKind = ModelSourceKind.Ps2Worldzone,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }
}
