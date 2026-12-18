// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Media.Images;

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
        var retained = Assert.IsType<RenderWareBspNativeSource>(park.NativeSource).StartupProps;
        Assert.Equal(38_282, terrain.Primitives.Sum(p => p.TriangleCount));
        if (!includeObjects)
        {
            Assert.Empty(retained);
            Assert.Single(park.Meshes);
            Assert.Equal(38_282, park.TriangleCount);
            return;
        }

        // Twelve workers and guards of five kinds stand there too, one model for each kind; the secret tape is there only in a
        // career.
        Assert.Equal(40_980, park.TriangleCount);
        Assert.Equal(12, park.Meshes.Count);
        Assert.Equal(["CoolingVat_Crate_01", "Barrel_01", "Barrel_02", "Barrel_03", "Barrel_04", "Barrel_06"],
            retained.Select(prop => prop.Name));
        CheckBlenderWorldMaterials(park, TestContext.Current.CancellationToken);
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

    private static void CheckBlenderWorldMaterials(ModelDocument park, CancellationToken cancellationToken)
    {
        var source = Assert.IsType<RenderWareBspNativeSource>(park.NativeSource);
        var programs = RwBspMaterialProgram.Prepare(source, cancellationToken);
        using var package = new MemoryStream();
        BlendPackageWriter.Write(park, package, "Foundry.blend", cancellationToken);
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestInput = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestInput);
        var materials = manifest.RootElement.GetProperty("Materials");
        var panel = ReadBinding(4, "Foun_CG_MetalPanel_01_32.png");
        Assert.Equal(panel, ReadBinding(213, "Foun_CG_MetalPanel_01_32.png"));
        ReadBinding(149, "Foun_CG_Furnace_MetalEdge_01_32.png");
        Assert.False(materials[92].TryGetProperty("RwBspSourceColor", out _)); // Source-over blend.
        Assert.False(materials[173].TryGetProperty("RwBspSourceColor", out _)); // Late WORLD pass.

        foreach (var mesh in park.Meshes.Where(static mesh => mesh.Name != "level"))
        {
            Assert.All(mesh.Primitives, primitive =>
                Assert.False(materials[primitive.MaterialIndex].TryGetProperty("RwBspSourceColor", out _)));
        }
        var raster = programs[4].Raster!;
        using var pngEntry = archive.GetEntry(panel)!.Open();
        using var png = new MemoryStream();
        pngEntry.CopyTo(png);
        png.Position = 0;
        var decoded = ImageFrameDecoder.DecodeFirstFrame(png, "PNG", validateCompleteImage: true, skipMetadata: false);
        Assert.Equal((raster.Width, raster.Height), (decoded.Width, decoded.Height));
        Assert.True(raster.Pixels.Span.SequenceEqual(decoded.Pixels.Span));

        string ReadBinding(int index, string texture)
        {
            var binding = materials[index].GetProperty("RwBspSourceColor");
            Assert.Equal(texture, binding.GetProperty("TextureName").GetString());
            Assert.False(binding.GetProperty("Nearest").GetBoolean());
            Assert.False(binding.GetProperty("Clamp").GetBoolean());
            return binding.GetProperty("PngPath").GetString()!;
        }
    }

    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.InRange(Vector3.Distance(expected, actual), 0f, 0.001f);
}
