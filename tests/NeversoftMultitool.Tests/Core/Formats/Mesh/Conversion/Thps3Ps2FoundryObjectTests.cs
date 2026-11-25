// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps3Ps2FoundryObjectTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
    private const string Barrel = "Foun_CG_CoolingVat_Barrel_01.png";
    private const string Barrel32 = "Foun_CG_CoolingVat_Barrel_01_32.png";
    private const string Crate = "Foun_CG_Wall_Crate_01_32.png";

    [CorpusTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExpandedParkRespectsObjectSelectionAndKeepsAuthoredFrames(bool includeObjects)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The THPS3 PS2 retail install is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build),
            "SKATE3/pre/FounBSP/Levels/Foun/Foun.bsp");
        Assert.SkipUnless(File.Exists(path), "The expanded retail Foundry is unavailable.");
        var source = new FileSystemAssetSource(path);
        var park = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "Foun",
            SourceKind = ModelSourceKind.RenderWareBsp,
            IncludeLevelObjects = includeObjects,
            CancellationToken = TestContext.Current.CancellationToken
        });

        var terrain = Assert.Single(park.Meshes, mesh => mesh.Name == "level");
        Assert.Equal(39_778, terrain.Primitives.Sum(p => p.TriangleCount));
        if (!includeObjects)
        {
            Assert.Single(park.Meshes);
            Assert.Equal(39_778, park.TriangleCount);
            return;
        }

        Assert.Equal(39_970, park.TriangleCount);
        Assert.Equal(7, park.Meshes.Count);
        CheckProp("Barrel_01", 36, Barrel);
        CheckProp("Barrel_02", 36, Barrel32);
        CheckProp("Barrel_03", 36, Barrel);
        CheckProp("Barrel_04", 36, Barrel32);
        var rotated = CheckProp("Barrel_06", 36, Barrel);
        var crate = CheckProp("CoolingVat_Crate_01", 12, Crate);
        Near(new Vector3(-3532.623f, -285.12164f, 567.90356f), rotated.Translation);
        Near(new Vector3(-3520.7559f, -282.00055f, 981.59717f), crate.Translation);
        Near(new Vector3(0.8660254f, 0, 0.5f), Vector3.TransformNormal(Vector3.UnitX, rotated));
        Near(Vector3.UnitX, Vector3.TransformNormal(Vector3.UnitX, crate));

        Matrix4x4 CheckProp(string name, int triangles, string texture)
        {
            var node = Assert.Single(park.Nodes, n => n.Name == name);
            var mesh = park.Meshes[Assert.IsType<int>(node.MeshIndex)];
            Assert.Equal(name, mesh.Name);
            var primitive = Assert.Single(mesh.Primitives);
            Assert.Equal(triangles, primitive.TriangleCount);
            var material = park.Materials[primitive.MaterialIndex];
            Assert.Equal(texture, material.Name);
            Assert.NotEmpty(park.Textures[Assert.IsType<int>(material.TextureIndex)].PngBytes!);
            Near(Vector3.UnitY, Vector3.TransformNormal(Vector3.UnitZ, node.Transform));
            return node.Transform;
        }
    }

    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.InRange(Vector3.Distance(expected, actual), 0f, 0.001f);
}
