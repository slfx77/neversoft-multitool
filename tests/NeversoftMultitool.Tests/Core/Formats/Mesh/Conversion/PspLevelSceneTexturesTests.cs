// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Slfx77.Multitool.Core.Models;
using SourceDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PspLevelSceneTexturesTests
{
    [Fact]
    public void EqualBaseImagesKeepIndependentPartialLaddersAndOwnedBytes()
    {
        var source = new SourceDocument { Name = "authored-ladders" };
        var first = Texture("same-name", 31);
        var second = Texture("same-name", 219);
        source.Textures.AddRange([first, second]);
        var baseBytes = first.PngBytes!.ToArray();
        var lowerBytes = first.NativePspMipLevels![1].GetPngBytes().ToArray();

        var (images, samplers) = PspLevelSceneTextures.Copy(source, TestContext.Current.CancellationToken);

        Assert.Equal(2, images.Count);
        Assert.Equal(2, samplers.Count);
        Assert.Equal(images[0].CopyContent(), images[1].CopyContent());
        var firstLower = Assert.Single(images[0].MipLevels);
        var secondLower = Assert.Single(images[1].MipLevels);
        Assert.Equal((2, 2), (firstLower.Width, firstLower.Height)); // Stops here; do not synthesize a 1x1 tail.
        Assert.Equal(lowerBytes, firstLower.CopyContent());
        Assert.False(firstLower.CopyContent().AsSpan().SequenceEqual(secondLower.CopyContent()));
        Assert.Equal("same-name", images[0].Name);

        first.PngBytes![0] ^= 255;
        first.NativePspMipLevels![1].GetPngBytes()[0] ^= 255;
        source.Textures.Clear();
        Assert.Equal(baseBytes, images[0].CopyContent());
        Assert.Equal(lowerBytes, firstLower.CopyContent());
    }

    [Theory]
    [InlineData(false, ModelTextureWrap.Repeat, ModelTextureWrap.ClampToEdge, 9987, 9729, 10497, 33071)]
    [InlineData(true, ModelTextureWrap.ClampToEdge, ModelTextureWrap.Repeat, 9728, 9728, 33071, 10497)]
    [InlineData(false, ModelTextureWrap.MirroredRepeat, ModelTextureWrap.MirroredRepeat, 9987, 9729, 33648, 33648)]
    public void SamplersMatchTheExportedLevelAndViewerDefaults(bool nearest, ModelTextureWrap u, ModelTextureWrap v,
        int expectedMin, int expectedMag, int expectedU, int expectedV)
    {
        var source = Triangle(Texture("sample", 91, nearest, u, v));
        var (images, samplers) = PspLevelSceneTextures.Copy(source, TestContext.Current.CancellationToken);
        var actual = Assert.Single(samplers);
        Assert.Single(images);
        Assert.Equal(nearest ? SceneTextureFilter.Nearest : SceneTextureFilter.LinearMipmapLinear, actual.MinFilter);
        Assert.Equal(nearest ? SceneTextureFilter.Nearest : SceneTextureFilter.Linear, actual.MagFilter);
        Assert.Equal(expectedU, WrapCode(actual.WrapU));
        Assert.Equal(expectedV, WrapCode(actual.WrapV));

        var (glb, triangles) = new GltfModelExporter().BuildGlbBytes(source);
        Assert.NotNull(glb);
        Assert.Equal(1, triangles);
        using var json = JsonDocument.Parse(glb.AsMemory(20, BitConverter.ToInt32(glb, 12)));
        var texture = Assert.Single(json.RootElement.GetProperty("textures").EnumerateArray());
        var sampler = texture.TryGetProperty("sampler", out var samplerIndex)
            ? json.RootElement.GetProperty("samplers")[samplerIndex.GetInt32()] : default;
        // GLTFLoader supplies these defaults when the exporter omits ordinary filtering fields.
        Assert.Equal(expectedMin, Field(sampler, "minFilter", 9987));
        Assert.Equal(expectedMag, Field(sampler, "magFilter", 9729));
        Assert.Equal(expectedU, Field(sampler, "wrapS", 10497));
        Assert.Equal(expectedV, Field(sampler, "wrapT", 10497));
    }

    [Fact]
    public void BaseOnlyTextureDoesNotInventAuthoredLevels()
    {
        var source = Triangle(new ModelTexture { Name = "base", PngBytes = Mip(4, 4, 37).GetPngBytes() });
        var (images, samplers) = PspLevelSceneTextures.Copy(source, TestContext.Current.CancellationToken);
        Assert.Empty(Assert.Single(images).MipLevels);
        Assert.True(Assert.Single(samplers).UsesMipmaps); // The ordinary viewer may generate these, independently.
    }

    [Fact]
    public void AuthoredSingleLevelClampsSamplingInsteadOfGeneratingMissingImages()
    {
        var texture = Texture("single-authored-level", 61);
        texture.NativePspMipLevels = [texture.NativePspMipLevels![0]];
        var source = Triangle(texture);
        var (images, samplers) = PspLevelSceneTextures.Copy(source, TestContext.Current.CancellationToken);
        Assert.Empty(Assert.Single(images).MipLevels);
        Assert.Equal(texture.PngBytes, images[0].CopyContent());
        var sampler = Assert.Single(samplers);
        Assert.Equal(SceneTextureFilter.Linear, sampler.MinFilter);
        Assert.Equal(SceneTextureFilter.Linear, sampler.MagFilter);
        Assert.False(sampler.UsesMipmaps);
    }

    [Theory]
    [InlineData("base")]
    [InlineData("pixels")]
    [InlineData("dimensions")]
    [InlineData("tail")]
    public void InconsistentAuthoredChainIsNotReplacedByGeneratedImages(string damage)
    {
        var texture = Texture("damaged", 17);
        texture.NativePspMipLevels = damage switch
        {
            "base" => [Mip(4, 4, 255), Mip(2, 2, 17)],
            "pixels" => [new PspGeMeshTextureMip(4, 4, null)],
            "dimensions" => [texture.NativePspMipLevels![0], Mip(1, 2, 17)],
            _ => [texture.NativePspMipLevels![0], Mip(2, 2, 17), Mip(1, 1, 17), Mip(1, 1, 17)]
        };
        var source = Triangle(texture);
        Assert.Throws<InvalidDataException>(() => PspLevelSceneTextures.Copy(source, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CanceledCopyLeavesTheSourceUnchanged()
    {
        var texture = Texture("source", 61);
        var source = Triangle(texture);
        var png = texture.PngBytes!.ToArray();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => PspLevelSceneTextures.Copy(source, cancel.Token));
        Assert.Same(texture, Assert.Single(source.Textures));
        Assert.Equal(png, texture.PngBytes);
    }

    private static int Field(JsonElement sampler, string name, int fallback) =>
        sampler.ValueKind == JsonValueKind.Object && sampler.TryGetProperty(name, out var field) ? field.GetInt32() : fallback;

    private static int WrapCode(SceneTextureWrap wrap) => wrap switch
    {
        SceneTextureWrap.Repeat => 10497,
        SceneTextureWrap.ClampToEdge => 33071,
        SceneTextureWrap.MirroredRepeat => 33648,
        _ => throw new InvalidDataException("Unexpected sampler wrapping.")
    };

    private static ModelTexture Texture(string name, byte lower, bool nearest = false,
        ModelTextureWrap u = ModelTextureWrap.Repeat, ModelTextureWrap v = ModelTextureWrap.Repeat)
    {
        PspGeMeshTextureMip[] levels = [Mip(4, 4, 43), Mip(2, 2, lower)];
        return new ModelTexture
        {
            Name = name,
            PngBytes = levels[0].GetPngBytes(),
            NativePspMipLevels = levels,
            NearestFilter = nearest,
            WrapU = u,
            WrapV = v
        };
    }

    private static PspGeMeshTextureMip Mip(int width, int height, byte color)
    {
        var pixels = new byte[width * height * 4];
        for (var index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = color;
            pixels[index + 1] = 71;
            pixels[index + 2] = 183;
            pixels[index + 3] = 117;
        }
        return new PspGeMeshTextureMip(width, height, pixels);
    }

    private static SourceDocument Triangle(ModelTexture texture)
    {
        var source = new SourceDocument { Name = "level" };
        source.Textures.Add(texture);
        var material = new RenderMaterial { Name = "level", TextureIndex = 0 };
        material.NativeMetadata.Add(new XbxMaterialRenderMetadata(1, 1, 0, false, 0, 0, 1, 0, PassCount: 1));
        source.Materials.Add(material);
        var mesh = new ModelMesh { Name = "level" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "triangle",
            MaterialIndex = 0,
            Indices = [0, 1, 2],
            Vertices =
            [
                new ModelVertex(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                new ModelVertex(Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                new ModelVertex(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY)
            ]
        });
        source.Meshes.Add(mesh);
        source.Nodes.Add(new ModelNode { Name = "level", MeshIndex = 0 });
        return source;
    }
}
