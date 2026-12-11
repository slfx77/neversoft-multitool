// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.CLI;

public sealed class DhjWiiLevelExportCommandTests(TestPaths paths)
{
    [Fact]
    public async Task ListsRetailWiiCoursesThroughTheOrdinaryLevelCommand()
    {
        var install = FindInstall();
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", install]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        var rows = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(50, rows.Length);
        Assert.Contains(rows, row => row.StartsWith("Hong Kong\tZ_HK\t", StringComparison.Ordinal));
    }

    [Fact]
    public void HongKongCompositionKeepsSectionTransformsAndTextureOwners()
    {
        var token = TestContext.Current.CancellationToken;
        var catalog = DhjWiiNamedCourseCatalog.TryOpen(FindInstall(), token);
        Assert.NotNull(catalog);
        var course = catalog.Select("Z_HK");
        var model = DhjWiiCourseModel.Build(catalog, course, token);
        var document = model.Document;
        var scene = Assert.Single(document.Scenes);
        var sections = catalog.Graph.Reachable(course, token);
        var groups = scene.RootNodeIndices.Select(index => document.Nodes[index])
            .Where(node => node.ChildNodeIndices.Count > 0).ToArray();
        Assert.Equal(sections.Select(section => section.Zone), groups.Select(group => group.Name));
        Assert.All(groups, group => Assert.True(group.Transform.IsIdentity));
        Assert.Equal(14, model.SourcePackages.Count);
        var primitives = document.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        var sky = primitives.Where(primitive => primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any()).ToArray();
        Assert.Equal(8, sky.Length);
        Assert.Equal(202_574, document.TriangleCount);
        Assert.Equal(8, document.Textures.Count(texture => texture.Name.StartsWith("sky__", StringComparison.Ordinal)));
        Assert.Equal(1_201, document.Textures.Count);
        var moving = Assert.Single(document.Nodes, node => node.Name == "Z_HK09__sector_FC863683");
        Assert.Equal(new Vector3(-24001.7734375f, -15079.408203125f, 46664.06640625f), moving.Transform.Translation);
        var vehicles = document.Nodes.Where(node => !node.MeshIndex.HasValue &&
            node.Name.StartsWith("Z_HK06__startup_vehicle_", StringComparison.Ordinal));
        Assert.Equal(8, vehicles.Count());
        Assert.True(BlendPackageManifest.FromDocument(document, "Z_HK.blend").FrameParkOnOpen);
    }

    [CorpusFact]
    public void HongKongTerrainOverlayUsesOriginalPositionsWithoutMovingObjects()
    {
        var token = TestContext.Current.CancellationToken;
        var catalog = DhjWiiNamedCourseCatalog.TryOpen(FindInstall(), token);
        Assert.NotNull(catalog);
        var model = DhjWiiCourseModel.Build(catalog, catalog.Select("Z_HK"), token,
            includeLevelObjects: false, includeTerrainCollision: true).Document;

        var overlays = model.Meshes.Where(static mesh =>
            mesh.Name.StartsWith("collision_overlay_", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2_247, overlays.Length);
        Assert.Equal(94_813, overlays.SelectMany(static mesh => mesh.Primitives).Sum(static face => face.TriangleCount));
        Assert.Contains(overlays, static mesh => mesh.Name == "collision_overlay_E8E6686B");
        Assert.DoesNotContain(model.Meshes, static mesh => mesh.Name.EndsWith("FC863683", StringComparison.Ordinal));
        Assert.Equal(182_846 + 94_813 + 80, model.TriangleCount);
        Assert.Equal(13, model.NativeMetadata.OfType<NgcCollisionRenderMetadata>().Count());
    }

    private string FindInstall()
    {
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds is null, "Game builds unavailable.");
        var install = Path.Combine(builds, "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)");
        Assert.SkipWhen(!File.Exists(Path.Combine(install, "opening.bnr")), "Original Downhill Jam Wii data unavailable.");
        return install;
    }
}
