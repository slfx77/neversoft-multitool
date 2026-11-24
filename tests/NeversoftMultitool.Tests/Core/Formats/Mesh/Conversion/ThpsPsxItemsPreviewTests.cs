// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ThpsPsxItemsPreviewTests(TestPaths paths)
{
    [Fact]
    public void OriginalPickupBankRetainsCutoutsTexelCentresAndRigidPlacements()
    {
        var path = paths.SampleBuildsDir is { } root
            ? Path.Combine(root, "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "CD", "items.psx") : null;
        Assert.SkipWhen(path is null || !File.Exists(path), "THPS1 retail CD/items.psx is unavailable.");

        var token = TestContext.Current.CancellationToken;
        var model = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path), FileName = "items.psx", OutputStem = "items",
            SourceKind = ModelSourceKind.Psx, CancellationToken = token
        });
        var source = Assert.IsType<PsxNativeSource>(model.NativeSource).File;
        Assert.Equal(9, source.Meshes.Count);
        Assert.Equal(209, source.Meshes.Sum(static mesh => mesh.Faces.Count));
        Assert.Equal(173, source.Meshes.Sum(static mesh => mesh.Faces.Count(static face => face.IsTextured)));

        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(model, path, out var scene, out var reason, token), reason);
        Assert.Equal(path, scene.SourceIdentity);
        Assert.Contains("neversoftPsxV4", scene.ExtrasJson, StringComparison.Ordinal);
        Assert.Equal(model.Nodes.Select(static node => node.Transform), scene.Nodes.Select(static node => node.LocalTransform));
        Assert.Equal(6, scene.Images.Count);
        Assert.Contains(scene.Materials, static material => material.AlphaMode == SceneAlphaMode.Mask);
        Assert.All(scene.Samplers, static sampler => Assert.Equal(SceneTextureFilter.Nearest, sampler.MinFilter));

        var smallImage = Assert.Single(Enumerable.Range(0, scene.Images.Count), index =>
        {
            var png = scene.Images[index].CopyContent();
            return BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)) == 12 &&
                   BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20)) == 12;
        });
        var mapped = scene.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Where(primitive => scene.Materials[primitive.MaterialIndex!.Value].Texture?.ImageIndex == smallImage)
            .SelectMany(static primitive => primitive.Vertices).Select(static vertex => vertex.TexCoord).ToArray();
        Assert.NotEmpty(mapped);
        Assert.Equal(.5f / 12, mapped.Min(static uv => uv.X), 6);
        Assert.Equal(11.5f / 12, mapped.Max(static uv => uv.X), 6);
        Assert.Equal(.5f / 12, mapped.Min(static uv => uv.Y), 6);
        Assert.Equal(11.5f / 12, mapped.Max(static uv => uv.Y), 6);
        PsxV6StaticSceneAdapter.ValidateV4Scene(scene, token);
    }
}
