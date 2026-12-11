using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class PspGeMipExportTests(TestPaths paths)
{
    private static readonly int[] ExpectedMaterialIndices = [0, 1];

    [Theory]
    [InlineData("ge")]
    [InlineData("generic")]
    [InlineData("level-xbx")]
    public void SameBaseDifferentAuthoredLowerLevels_RetainExactIndependentChains(string provenance)
    {
        var document = CreateDocument(provenance);
        var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        Assert.Equal(2, triangles);
        using var json = JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes, 12)));
        var root = json.RootElement;
        var library = root.GetProperty("scenes")[0].GetProperty("extras")
            .GetProperty(PspGeMipChainExport.LibraryKey);
        Assert.Equal(1, library.GetProperty("version").GetInt32());
        var chains = library.GetProperty("chains").EnumerateArray().ToArray();
        Assert.Equal(2, chains.Length);
        var image = Assert.Single(root.GetProperty("images").EnumerateArray()); // portable base is shared
        var view = root.GetProperty("bufferViews")[image.GetProperty("bufferView").GetInt32()];
        var binaryStart = 20 + BitConverter.ToInt32(bytes, 12) + 8;
        var offset = view.TryGetProperty("byteOffset", out var byteOffset) ? byteOffset.GetInt32() : 0;
        var portablePng = bytes.AsSpan(binaryStart + offset, view.GetProperty("byteLength").GetInt32()).ToArray();
        Assert.Equal(document.Textures[0].PngBytes, portablePng);
        using (var portableImage = Image.Load<Rgba32>(portablePng))
        {
            var pixels = new byte[portableImage.Width * portableImage.Height * 4];
            portableImage.CopyPixelDataTo(pixels);
            Assert.Equal(document.Textures[0].NativePspMipLevels![0].Rgba, pixels);
        }

        for (var index = 0; index < chains.Length; index++)
        {
            Assert.Equal(index, chains[index].GetProperty("id").GetInt32());
            var levels = chains[index].GetProperty("levels").EnumerateArray().ToArray();
            Assert.Equal(2, levels.Length); // intentionally stops at 2x2, not generated to 1x1
            for (var level = 0; level < levels.Length; level++)
            {
                var native = document.Textures[index].NativePspMipLevels![level];
                var png = Convert.FromBase64String(levels[level].GetProperty("png").GetString()!);
                Assert.Equal(native.GetPngBytes(), png);
                using var mipImage = Image.Load<Rgba32>(png);
                Assert.Equal((native.Width, native.Height), (mipImage.Width, mipImage.Height));
                var pixels = new byte[mipImage.Width * mipImage.Height * 4];
                mipImage.CopyPixelDataTo(pixels);
                Assert.Equal(native.Rgba, pixels);
            }
        }

        Assert.Equal(ExpectedMaterialIndices, root.GetProperty("materials").EnumerateArray()
            .Select(material => material.GetProperty("extras").GetProperty(PspGeMipChainExport.MaterialKey).GetInt32())
            .Order().ToArray());
        foreach (var material in root.GetProperty("materials").EnumerateArray())
        {
            Assert.Equal(provenance == "ge", material.GetProperty("extras")
                .TryGetProperty("neversoftPspGeMaterial", out _));
        }
    }

    [Fact]
    public void AutomaticBias_UsesLocalModeBeforeKnownSkinnerSetup()
    {
        var document = CreateDocument();
        document.NativeMetadata.Add(new PspProject8SkaterPortraitMetadata(1));
        for (var i = 0; i < document.Materials.Count; i++)
        {
            var material = document.Materials[i];
            var native = Assert.IsType<PspGeMaterialRenderMetadata>(Assert.Single(material.NativeMetadata));
            material.NativeMetadata[0] = native with
            {
                State = native.State with { TextureFilter = 0x107, TextureLevel = i == 0 ? null : 0xF80001u }
            };
        }

        var (bytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        using var json = JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes, 12)));
        var materials = json.RootElement.GetProperty("materials").EnumerateArray()
            .Select(material => material.GetProperty("extras"))
            .OrderBy(extras => extras.GetProperty(PspGeMipChainExport.MaterialKey).GetInt32()).ToArray();
        Assert.Equal(-0.5f, materials[0].GetProperty(PspGeMipChainExport.BiasKey).GetSingle());
        Assert.False(materials[1].TryGetProperty(PspGeMipChainExport.BiasKey, out _));
        Assert.Equal(0xF80001u, materials[1].GetProperty("neversoftPspGeMaterial")
            .GetProperty("textureLevel").GetUInt32());
    }

    [Fact]
    public void UnusedNativeResourceAndOrdinaryBaseOnlyMaterial_DoNotPublishMipsOrChangePortableOutput()
    {
        var document = CreateDocument();
        document.Materials[0].NativeMetadata.Clear();
        document.Textures[0].NativePspMipLevels = null;
        document.Meshes[0].Primitives.RemoveAt(1);
        var (bytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        using var json = JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes, 12)));
        var scene = json.RootElement.GetProperty("scenes")[0];
        Assert.False(scene.TryGetProperty("extras", out var extras)
                     && extras.TryGetProperty(PspGeMipChainExport.LibraryKey, out _));
        var material = Assert.Single(json.RootElement.GetProperty("materials").EnumerateArray());
        Assert.False(material.TryGetProperty("extras", out extras)
                     && extras.TryGetProperty(PspGeMipChainExport.MaterialKey, out _));
        Assert.Single(json.RootElement.GetProperty("images").EnumerateArray());
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("tooMany")]
    [InlineData("dimensions")]
    [InlineData("missingPixels")]
    [InlineData("wrongBase")]
    public void InconsistentNativeResource_FailsExportRatherThanUsingAnotherChain(string damage)
    {
        // Image-resource validation must not depend on native-model GE state.
        var document = CreateDocument("generic");
        var texture = document.Textures[0];
        texture.NativePspMipLevels = damage switch
        {
            "empty" => [],
            "tooMany" => Enumerable.Repeat(Mip(1, 1, 0, 0, 0), 9).ToArray(),
            "dimensions" => [texture.NativePspMipLevels![0], Mip(3, 2, 0, 0, 0)],
            "missingPixels" => [new PspGeMeshTextureMip(4, 4, null)],
            _ => [Mip(4, 4, 0, 0, 0)]
        };
        Assert.Throws<InvalidDataException>(() => new GltfModelExporter().BuildGlbBytes(document));
    }

    [Theory]
    [InlineData("ge")]
    [InlineData("generic")]
    public void MissingPortableBaseWithPresentNativeChain_IsNotSilentlyOmitted(string provenance)
    {
        var document = CreateDocument(provenance);
        document.Textures[0] = new ModelTexture
        {
            Name = "missing-base",
            NativePspMipLevels = document.Textures[0].NativePspMipLevels
        };
        Assert.Throws<InvalidDataException>(() => new GltfModelExporter().BuildGlbBytes(document));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PortableBaseProcessing_CannotConflictWithAnExplicitAuthoredMipChain(bool hasNativeChain)
    {
        var document = CreateDocument("generic");
        document.Materials[0].NativeMetadata.Add(new Ps2GsRenderMetadata(
            // C=FIX, FIX=64 applies an actual 1/2 alpha conversion even though
            // the source already has meaningful alpha (43). A plain 0x48
            // additive recipe correctly leaves that source PNG unchanged.
            0x4000000068UL, null, null, null, null, null,
            0, null, null, "synthetic-conflicting-recipe"));
        if (hasNativeChain)
        {
            var error = Assert.Throws<InvalidDataException>(() => new GltfModelExporter().BuildGlbBytes(document));
            Assert.Contains("transformed portable base", error.Message);
        }
        else
        {
            // Ordinary portable texture processing remains supported.
            foreach (var texture in document.Textures)
            {
                texture.NativePspMipLevels = null;
            }

            var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
            Assert.NotNull(bytes);
            Assert.Equal(2, triangles);
            using var json = JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes, 12)));
            var root = json.RootElement;
            var images = root.GetProperty("images").EnumerateArray().ToArray();
            Assert.Equal(2, images.Length); // transformed and untouched portable bases
            var binaryStart = 20 + BitConverter.ToInt32(bytes, 12) + 8;
            var alphas = new List<byte>();
            var changedPngCount = 0;
            foreach (var image in images)
            {
                var view = root.GetProperty("bufferViews")[image.GetProperty("bufferView").GetInt32()];
                var offset = view.TryGetProperty("byteOffset", out var byteOffset) ? byteOffset.GetInt32() : 0;
                var png = bytes.AsSpan(binaryStart + offset, view.GetProperty("byteLength").GetInt32()).ToArray();
                if (!png.AsSpan().SequenceEqual(document.Textures[0].PngBytes))
                {
                    changedPngCount++;
                }

                using var decoded = Image.Load<Rgba32>(png);
                Assert.Equal((4, 4), (decoded.Width, decoded.Height));
                var alpha = decoded[0, 0].A;
                alphas.Add(alpha);
                for (var y = 0; y < decoded.Height; y++)
                {
                    for (var x = 0; x < decoded.Width; x++)
                    {
                        Assert.Equal(new Rgba32(255, 17, 61, alpha), decoded[x, y]);
                    }
                }
            }

            Assert.Equal(1, changedPngCount); // the conflict guard must not be tested vacuously
            Assert.Equal(new byte[] { 22, 43 }, alphas.Order().ToArray());
        }
    }

    [Fact]
    public void RealNativeArrow_SharedParserCarriesAllSourceImagesIntoExport()
    {
        const string build = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
        var path = paths.FindSampleFile(build, "arrow.mdl.psp");
        Assert.SkipWhen(path == null, "Remix arrow fixture unavailable");
        var source = PspGeMeshFile.Parse(File.ReadAllBytes(path));
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = Path.GetFileName(path),
            OutputStem = "arrow",
            SourceKind = ModelSourceKind.XbxScene
        });
        var native = Assert.Single(source.Textures);
        var texture = Assert.Single(document.Textures);
        Assert.Equal(4, texture.NativePspMipLevels!.Count);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(native.MipLevels[i].Rgba, texture.NativePspMipLevels[i].Rgba);
        }

        var (bytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        using var json = JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes, 12)));
        var chain = Assert.Single(json.RootElement.GetProperty("scenes")[0].GetProperty("extras")
            .GetProperty(PspGeMipChainExport.LibraryKey).GetProperty("chains").EnumerateArray());
        Assert.Equal(4, chain.GetProperty("levels").GetArrayLength());
    }

    private static ModelDocument CreateDocument(string provenance = "ge")
    {
        var document = new ModelDocument { Name = "two-authored-chains", SourceKind = ModelSourceKind.Generic };
        var mesh = new ModelMesh { Name = "cards" };
        for (var i = 0; i < 2; i++)
        {
            var levels = new[]
            {
                Mip(4, 4, 255, 17, 61, 43), Mip(2, 2, 0, i == 0 ? (byte)255 : (byte)0, i == 1 ? (byte)255 : (byte)0)
            };
            document.Textures.Add(new ModelTexture
            {
                Name = "same-name",
                PngBytes = levels[0].GetPngBytes(),
                NativeChecksum = (uint)i,
                NativePspMipLevels = levels
            });
            var material = new RenderMaterial { Name = "same-name", TextureIndex = i, Unlit = true };
            if (provenance == "ge")
            {
                material.NativeMetadata.Add(new PspGeMaterialRenderMetadata((uint)i, (uint)i,
                        new PspGeMaterialInfo(0, 1, 0, 0, 0x100, 0x104, 0, 0xFF0007, 0x32, null, null,
                            0, TextureMode: 0x10001, LightingEnable: 0))
                { BaseTextureDecoded = true, BaseTextureBound = true });
            }
            else if (provenance == "level-xbx")
            {
                material.NativeMetadata.Add(new XbxMaterialRenderMetadata((uint)i, (uint)i,
                    0, false, 0, 0, (uint)i, 0, PassCount: 1));
            }

            document.Materials.Add(material);
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = "card-" + i,
                MaterialIndex = i,
                Indices = [0, 1, 2],
                Vertices =
                [
                    new ModelVertex(new Vector3(i * 2, 0, 0), Vector3.UnitZ, Vector4.One, Vector2.Zero),
                    new ModelVertex(new Vector3(i * 2 + 1, 0, 0), Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                    new ModelVertex(new Vector3(i * 2, 1, 0), Vector3.UnitZ, Vector4.One, Vector2.UnitY)
                ]
            });
        }

        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "cards", MeshIndex = 0 });
        return document;
    }

    private static PspGeMeshTextureMip Mip(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = r;
            pixels[i + 1] = g;
            pixels[i + 2] = b;
            pixels[i + 3] = a;
        }

        return new PspGeMeshTextureMip(width, height, pixels);
    }
}
