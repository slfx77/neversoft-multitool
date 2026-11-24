// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PsxParkOrderingFaceTests(TestPaths paths)
{
    [CorpusFact]
    public void WarehouseEmitsOriginalTriangleAndQuadDepthInputsOnlyForTerrain()
    {
        var executable = paths.FindSampleFile("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)",
            ThpsPsxLevelCatalog.Thps1ExecutableName);
        Assert.SkipWhen(executable is null, "The original US PlayStation disc is unavailable.");
        var park = ThpsPsxLevelInstall.ReadCatalog(executable, TestContext.Current.CancellationToken)[0];
        var disc = ArchiveAssetBackend.TryOpen(Path.Combine(Path.GetDirectoryName(executable)!, "CD.WAD"));
        Assert.NotNull(disc);
        using var owner = disc.FileSystem;
        var source = ThpsPsxLevelInstall.FindMember(disc, park);
        Assert.NotNull(source);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = park.GeometryFile, OutputStem = "skware",
            SourceKind = ModelSourceKind.Psx, ThpsPsxLevel = park, IncludeLevelObjects = true
        });
        var file = Assert.IsType<PsxNativeSource>(document.NativeSource).File;
        var bankFaces = document.Nodes.Where(n => n.Name.StartsWith("objects_", StringComparison.Ordinal) &&
                                                 n.Name.Contains("__blend", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(bankFaces);
        Assert.All(bankFaces, n => Assert.Empty(document.Meshes[n.MeshIndex!.Value].NativeMetadata.OfType<PsxParkOrderingFace>()));

        var (bytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        using var json = JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes, 12)));
        var extras = json.RootElement.GetProperty("meshes").EnumerateArray()
            .Where(m => m.TryGetProperty("extras", out var e) && e.TryGetProperty("neversoftPsxOrderingFace", out _))
            .Select(m => m.GetProperty("extras").GetProperty("neversoftPsxOrderingFace"))
            .ToDictionary(x => (x.GetProperty("objectIndex").GetInt32(), x.GetProperty("faceIndex").GetInt32()));
        foreach (var (objectIndex, faceIndex, expectedBias, cornerCount) in new[] { (59, 0, 384, 4), (82, 1, 0, 3) })
        {
            var obj = file.Objects[objectIndex];
            var mesh = file.Meshes[obj.MeshIndex];
            var face = mesh.Faces[faceIndex];
            var raw = Assert.Single(mesh.FaceReadInfos, f => f.AcceptedFaceIndex == faceIndex);
            var meta = extras[(objectIndex, raw.RawFaceIndex)];
            Assert.Equal(expectedBias, meta.GetProperty("bias").GetInt32());
            var corners = meta.GetProperty("corners").EnumerateArray().Select(c => c.GetSingle()).ToArray();
            Assert.Equal(3 * cornerCount, corners.Length);

            var node = Assert.Single(document.Nodes, n => n.Name == $"object_{objectIndex:D3}__blend{faceIndex:D3}");
            var offset = new Vector3(obj.X(file.TranslationDivisor), -obj.Y(file.TranslationDivisor), -obj.Z(file.TranslationDivisor));
            uint[] indices = [face.Index0, face.Index1, face.Index2, face.Index3];
            for (var i = 0; i < cornerCount; i++)
            {
                var v = mesh.Vertices[(int)indices[i]];
                var authored = offset + new Vector3(v.X, -v.Y, -v.Z);
                var local = new Vector3(corners[3 * i], corners[3 * i + 1], corners[3 * i + 2]);
                Assert.InRange(Vector3.Distance(authored, Vector3.Transform(local, node.Transform)), 0f, 0.001f);
            }
        }
    }
}
