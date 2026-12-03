// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8Ps3ParkWibblerTests(TestPaths paths)
{
    [CorpusFact]
    public async Task FunparkDirectBlendPackagePreservesAuthoredWibblerInputs()
    {
        var package = paths.FindSampleFile("Tony Hawk's Project 8 (2006-10-6, PS3 - Final)", "z_funpark.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Funpark package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(package!, "Funpark", token);
        await using var owner = inputs;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "z_funpark",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });

        var draws = document.Meshes.SelectMany(mesh => mesh.Primitives)
            .Where(primitive => primitive.P8Ps3Wibbler is not null).ToArray();
        Assert.Equal(2, draws.Length);
        var index = document.Materials.FindIndex(material =>
            material.NativeMetadata is [P8Ps3ParkMaterialRenderMetadata { Checksum: 0xFC80E803 }]);
        Assert.True(index >= 0);
        var draw = Assert.Single(draws, primitive => primitive.MaterialIndex == index);
        var coordinates = Assert.IsType<P8Ps3Wibbler>(draw.P8Ps3Wibbler);
        Assert.Equal(draw.Vertices.Length, coordinates.DiffuseUvs.Length);
        Assert.Equal(draw.Vertices.Length, coordinates.MaskUvs.Length);
        Assert.Contains(draw.Vertices, vertex => vertex.Color.W == 0);
        Assert.Contains(draw.Vertices, vertex => vertex.Color.W == 1);

        using var stream = new MemoryStream();
        BlendPackageWriter.Write(document, stream, "funpark.blend", token);
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var material = manifest.RootElement.GetProperty("Materials")[index].GetProperty("P8Ps3Wibbler");
        Assert.True(material.GetProperty("SourceAlpha").GetBoolean());
        Assert.Equal(1, material.GetProperty("AlphaReference").GetInt32());
        Assert.Equal([0f, 0f, 0f, 0f, -2f, 0f, 0f, 0f],
            material.GetProperty("Parameters").EnumerateArray().Select(value => value.GetSingle()).ToArray());
        CheckSampler("Diffuse", "F01DC6CD", 1);
        CheckSampler("Mask", "18997782", 2);

        var primitive = Assert.Single(manifest.RootElement.GetProperty("Meshes").EnumerateArray()
            .SelectMany(mesh => mesh.GetProperty("Primitives").EnumerateArray()),
            value => value.GetProperty("MaterialIndex").GetInt32() == index);
        var uvBuffers = primitive.GetProperty("P8Ps3WibblerCoordinates");
        Assert.Equal(draw.Vertices.Length * 8L, EntryFor(uvBuffers, "DiffuseBuffer").Length);
        Assert.Equal(draw.Vertices.Length * 8L, EntryFor(uvBuffers, "MaskBuffer").Length);

        void CheckSampler(string name, string checksum, int uvSet)
        {
            var sampler = material.GetProperty(name);
            Assert.Equal(checksum, sampler.GetProperty("Checksum").GetString());
            Assert.Equal(uvSet, sampler.GetProperty("UvInput").GetInt32());
            Assert.True(EntryFor(sampler, "PngPath").Length > 0);
        }

        ZipArchiveEntry EntryFor(JsonElement parent, string name) =>
            Assert.IsType<ZipArchiveEntry>(archive.GetEntry(parent.GetProperty(name).GetString()!));
    }

    [CorpusFact]
    public async Task CartoonWibblerPreservesTheRecordedCutoutWithoutAdmittingOtherRasterStates()
    {
        var package = paths.FindSampleFile("Tony Hawk's Project 8 (2006-10-6, PS3 - Final)", "z_cartoon.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Cartoon package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var (source, _, inputs, _) = NamedParkRenderInput.Open(package!, "Cartoon", token);
        await using var owner = inputs;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = "z_cartoon",
            SourceKind = ModelSourceKind.XbxScene, CancellationToken = token
        });
        var draws = document.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        Assert.Equal(14, draws.Count(draw => draw.P8Ps3Wibbler is not null));
        using var stream = new MemoryStream();
        BlendPackageWriter.Write(document, stream, "cartoon.blend", token);
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var materialEntries = manifest.RootElement.GetProperty("Materials");
        foreach (var key in new[] { 0xC41A9233u, 0x6F25A10Bu })
        {
            var index = FindMaterial(key);
            Assert.Equal(3, draws.Count(draw => draw.MaterialIndex == index && draw.P8Ps3Wibbler is not null));
            var material = materialEntries[index].GetProperty("P8Ps3Wibbler");
            Assert.False(material.GetProperty("SourceAlpha").GetBoolean());
            Assert.Equal(50, material.GetProperty("AlphaReference").GetInt32());
        }
        foreach (var key in new[] { 0xAD6B57FDu, 0x667EAF47u })
        {
            var index = FindMaterial(key);
            Assert.DoesNotContain(draws, draw => draw.MaterialIndex == index && draw.P8Ps3Wibbler is not null);
            Assert.False(materialEntries[index].TryGetProperty("P8Ps3Wibbler", out _));
        }

        int FindMaterial(uint key)
        {
            var index = document.Materials.FindIndex(material =>
                material.NativeMetadata is [P8Ps3ParkMaterialRenderMetadata sourceMaterial] && sourceMaterial.Checksum == key);
            Assert.True(index >= 0);
            return index;
        }
    }
}
