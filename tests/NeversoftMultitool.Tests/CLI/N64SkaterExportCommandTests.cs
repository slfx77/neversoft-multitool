// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.N64;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.CLI;

public sealed class N64SkaterExportCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task Thps2CartridgeAndFolderListOriginalOutfitsAndExportAlternateHawk()
    {
        var cartridge = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)",
            "Tony Hawk's Pro Skater 2 (USA).z64");
        Assert.SkipWhen(cartridge is null, "Retail THPS2 Nintendo 64 cartridge unavailable.");

        var direct = await Run(cartridge);
        Assert.True(direct.Code == 0, direct.Error);
        var folder = await Run(Path.GetDirectoryName(cartridge)!);
        Assert.True(folder.Code == 0, folder.Error);
        Assert.Equal(direct.Output, folder.Output);
        var rows = direct.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(33, rows.Length);
        Assert.Equal(15, rows.Select(row => row.Split('\t')[1]).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("hawk2\tTony Hawk", rows[0]);
        Assert.Equal("hawk2b\tTony Hawk", rows[1]);
        Assert.Contains("secret4\tTony Hawk", rows);
        Assert.Contains("secret3d\tSpider-Man", rows);
        Assert.DoesNotContain(rows, row => row.Contains("Custom Skater", StringComparison.Ordinal));

        var destination = Directory.CreateTempSubdirectory("nmt-n64-skater-");
        try
        {
            var export = await Run(cartridge, "HAWK2B", "--format", "glb", "-o", destination.FullName);
            Assert.True(export.Code == 0, export.Error);
            var output = Assert.Single(destination.GetFiles("*.glb"));
            Assert.Equal("hawk2b.glb", output.Name);
            var model = ModelRoot.Load(output.FullName);
            Assert.Equal(561, model.LogicalMeshes.SelectMany(mesh => mesh.Primitives)
                .Sum(primitive => primitive.GetTriangleIndices().Count()));
            Assert.NotEmpty(model.LogicalImages);
            Assert.Empty(model.LogicalAnimations);
        }
        finally
        {
            destination.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public void NativeRosterCaptureAcceptsCartridgeAndFolderAndRejectsPoseOverrides()
    {
        var cartridge = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)",
            "Tony Hawk's Pro Skater 2 (USA).z64");
        Assert.SkipWhen(cartridge is null, "Retail THPS2 Nintendo 64 cartridge unavailable.");
        var token = TestContext.Current.CancellationToken;
        foreach (var path in new[] { cartridge, Path.GetDirectoryName(cartridge)! })
        {
            var options = new MeshRenderOptions(path, null, 256, null, 10, null, null, null, null)
            {
                SkaterId = "hawk2b"
            };
            MeshRenderCommand.Validate(options, token);

            foreach (var conflicting in new[]
                     {
                         options with { EntryPath = "models/021/021_hawk2.psx.n64" },
                         options with { AnimationPath = "clip.ska" },
                         options with { AnimationTimeSeconds = 0 }
                     })
            {
                var error = Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(conflicting, token));
                Assert.Contains(CliHelp.Get("CLI.Console.MeshRender.N64SkaterStaticPose"), error.Message, StringComparison.Ordinal);
            }
        }
    }

    [CorpusFact]
    public void RetailHawkDirectSceneRetainsPreparedCornersAndAllImageBindings()
    {
        var cartridge = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)",
            "Tony Hawk's Pro Skater 2 (USA).z64");
        Assert.SkipWhen(cartridge is null, "Retail THPS2 Nintendo 64 cartridge unavailable.");
        var token = TestContext.Current.CancellationToken;
        var archive = ArchiveAssetBackend.TryOpen(cartridge);
        Assert.NotNull(archive);
        using var fileSystem = archive.FileSystem;
        var actor = Assert.Single(Thps2N64SkaterCatalog.Read(archive, token), entry => entry.Id == "hawk2");
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = actor.Source,
            FileName = actor.Source.EntryName,
            OutputStem = actor.Id,
            SourceKind = ModelSourceKind.N64Model,
            CancellationToken = token
        });

        Assert.True(N64StaticSceneAdapter.TryAdapt(document, actor.Source.DisplayName, out var adapted, out var reason, token), reason);
        Assert.NotNull(adapted);
        Assert.Equal(actor.Source.DisplayName, adapted.SourceIdentity);
        Assert.Equal(573, document.TriangleCount);
        Assert.Equal(23, adapted.Meshes.Count);
        Assert.Equal(document.Meshes.Count, adapted.Meshes.Count);
        var decalCount = 0;
        foreach (var (sourceMesh, mesh) in document.Meshes.Zip(adapted.Meshes))
        {
            Assert.Equal(sourceMesh.Primitives.Count, mesh.Primitives.Count);
            foreach (var (source, primitive) in sourceMesh.Primitives.Zip(mesh.Primitives))
            {
                Assert.Equal(source.Indices, primitive.Indices.ToArray());
                if (source.NativeMetadata.OfType<MeshDrawOrderMetadata>().SingleOrDefault() is { } layer)
                {
                    decalCount++;
                    var material = adapted.Materials[primitive.MaterialIndex!.Value];
                    Assert.Equal(document.Materials[source.MaterialIndex].TextureIndex, material.Texture?.ImageIndex);
                    Assert.Equal(layer.DrawIndex, material.RenderState?.DrawOrder?.Priority);
                }
                else
                {
                    Assert.Equal(source.MaterialIndex, primitive.MaterialIndex);
                }
                Assert.Equal(source.Vertices.Select(vertex => new SceneVertex(vertex.Position, vertex.Normal,
                    vertex.Color, vertex.TexCoord)), primitive.Vertices);
            }
        }
        Assert.Equal(4, decalCount);
        Assert.Equal(document.Nodes.Count, adapted.Nodes.Count);
        foreach (var (original, node) in document.Nodes.Zip(adapted.Nodes))
        {
            var layer = original.MeshIndex is { } mesh
                ? document.Meshes[mesh].Primitives.SelectMany(primitive => primitive.NativeMetadata)
                    .OfType<MeshDrawOrderMetadata>().FirstOrDefault()
                : null;
            var expected = layer is null ? original.Transform :
                Matrix4x4.CreateTranslation(layer.BlendOffsetX, layer.BlendOffsetY, layer.BlendOffsetZ) * original.Transform;
            Assert.Equal(expected, node.LocalTransform);
        }
        Assert.Equal(11, adapted.Images.Count);
        Assert.Equal(document.Textures.Count, adapted.Images.Count);
        foreach (var (texture, image) in document.Textures.Zip(adapted.Images))
        {
            Assert.Equal(texture.PngBytes, image.CopyContent());
        }
        Assert.Equal(document.Materials.Count + 1, adapted.Materials.Count);
        foreach (var (material, sceneMaterial) in document.Materials.Zip(adapted.Materials))
        {
            Assert.True(sceneMaterial.Unlit);
            Assert.Equal(material.DoubleSided, sceneMaterial.DoubleSided);
            Assert.Equal(material.TextureIndex, sceneMaterial.Texture?.ImageIndex);
            Assert.Equal(material.TextureIndex, sceneMaterial.Texture?.SamplerIndex);
            Assert.Equal(material.AlphaMode.ToString(), sceneMaterial.AlphaMode.ToString());
        }
        Assert.Empty(adapted.Animations);
    }

    [CorpusTheory]
    [InlineData("secret3b")]
    [InlineData("secret3c")]
    [InlineData("secret3d")]
    public void RetailSpiderManAlternateRetainsBothFacesWithTheGroupCoverageMaterial(string outfitId)
    {
        var cartridge = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)",
            "Tony Hawk's Pro Skater 2 (USA).z64");
        Assert.SkipWhen(cartridge is null, "Retail THPS2 Nintendo 64 cartridge unavailable.");
        var token = TestContext.Current.CancellationToken;
        var archive = ArchiveAssetBackend.TryOpen(cartridge);
        Assert.NotNull(archive);
        using var fileSystem = archive.FileSystem;
        var actor = Assert.Single(Thps2N64SkaterCatalog.Read(archive, token), entry => entry.Id == outfitId);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = actor.Source,
            FileName = actor.Source.EntryName,
            OutputStem = actor.Id,
            SourceKind = ModelSourceKind.N64Model,
            CancellationToken = token
        });

        var native = Assert.IsType<N64ModelNativeSource>(document.NativeSource);
        Assert.NotNull(native.ActiveGeometry);
        var authored = native.ActiveGeometry.Placements.SelectMany(placement => placement.Mesh.Triangles)
            .Where(triangle => triangle.GroupKind == 0x7001 && triangle.TextureSlot == 1239).ToArray();
        Assert.Equal(10, authored.Length);
        Assert.Equal(2, authored.Count(triangle => triangle.FaceFlags == 0x09CF));
        Assert.All(authored, triangle => Assert.Equal(0x080F, (int)triangle.DrawFlags));

        var texture = Assert.Single(document.Textures, entry => entry.NativeChecksum == 1239u);
        var textureIndex = document.Textures.IndexOf(texture);
        var coverageDraws = document.Meshes.SelectMany(mesh => mesh.Primitives)
            .Where(draw => document.Materials[draw.MaterialIndex].TextureIndex == textureIndex).ToArray();
        Assert.Equal(authored.Length, coverageDraws.Sum(draw => draw.Indices.Length / 3));
        Assert.All(coverageDraws, draw =>
            Assert.Equal(ModelAlphaMode.Mask, document.Materials[draw.MaterialIndex].AlphaMode));
        Assert.True(N64StaticSceneAdapter.TryAdapt(document, actor.Source.DisplayName, out _, out var reason, token), reason);
    }

    [CorpusTheory]
    [InlineData("hawk2", "n64_0000_part015")]
    [InlineData("cab", "n64_0000_part012")]
    public void RetailPortraitKeepsTheSourceCrownInFrameAndFacesTheCamera(string outfitId, string headMesh)
    {
        var cartridge = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)",
            "Tony Hawk's Pro Skater 2 (USA).z64");
        Assert.SkipWhen(cartridge is null, "Retail THPS2 Nintendo 64 cartridge unavailable.");
        var token = TestContext.Current.CancellationToken;
        var archive = ArchiveAssetBackend.TryOpen(cartridge);
        Assert.NotNull(archive);
        using var fileSystem = archive.FileSystem;
        var actor = Assert.Single(Thps2N64SkaterCatalog.Read(archive, token), entry => entry.Id == outfitId);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = actor.Source,
            FileName = actor.Source.EntryName,
            OutputStem = actor.Id,
            SourceKind = ModelSourceKind.N64Model,
            CancellationToken = token
        });
        Assert.True(N64StaticSceneAdapter.TryAdapt(document, actor.Source.DisplayName, out var scene, out var reason, token), reason);
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(scene.DefaultSceneIndex, token);
        evaluator.EvaluateRest(pose, token);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(new N64SkaterPortrait(outfitId).TryFrame(pose, bounds, 1f, out var frame, token));
        Assert.True(Vector3.Dot(-frame.Pose.Forward, Vector3.UnitZ) > .9f);

        var crown = float.NegativeInfinity;
        for (var index = 0; index < pose.Instances.Count; index++)
        {
            if (scene.Meshes[pose.Instances[index].MeshIndex].Name != headMesh)
                continue;
            foreach (var point in pose.GetWorldPositions(index).Span)
                crown = MathF.Max(crown, SkaterPortraitCamera.Project(frame.Pose, point).Y);
        }
        Assert.InRange(crown / frame.Lens.VerticalExtent, .39f, .44f);
    }

    private static async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", .. args]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
