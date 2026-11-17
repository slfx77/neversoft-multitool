using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Fixture = NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare.RwNeversoftMaterialFixture;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

/// <summary>Checks raw Neversoft alpha extraction, original owner boundaries and BSP/DFF compatibility material behavior.</summary>
public sealed class RwNeversoftMaterialTests(TestPaths paths)
{
    private const string BuildName = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";

    /// <summary>The fixed payload boundary preserves uninterpreted register bytes and accepts opaque tails.</summary>
    /// <param name="length">The exact original payload size.</param><param name="accepted">Whether both fields have the required source envelope.</param>
    [Theory]
    [InlineData(0, false)]
    [InlineData(43, false)]
    [InlineData(44, true)]
    [InlineData(51, true)]
    public void RawPayloadRetainsExactBytes(int length, bool accepted)
    {
        var payload = Fixture.Payload(0xFE, 0xE7, length);
        var original = payload.ToArray();
        Assert.Equal(accepted, RwNeversoftMaterialPayload.TryReadAlpha(payload, out var alpha, out var fix));
        if (accepted)
        {
            Assert.Equal(0xFE, alpha);
            Assert.Equal(0xE7, fix);
        }
        else
        {
            Assert.Equal(0, alpha);
            Assert.Equal(0, fix);
        }
        Assert.Equal(original, payload);
    }

    /// <summary>Both actual material paths retain matching color, texture names, factors and complete raw alpha metadata.</summary>
    /// <param name="textured">Whether a complete original texture precedes the material extension.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompleteMaterialsAgreeWithoutLosingExistingFields(bool textured)
    {
        var extension = Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x68, 0xE7)));
        byte[] children = textured ? [.. Fixture.Texture(), .. extension] : extension;
        var bytes = Fixture.Material(children, textured);
        var bsp = Fixture.ParseBsp(bytes);
        var (dff, reason) = Fixture.ParseDff(bytes);
        AssertFields(bsp, textured);
        AssertFields(dff, textured);
        AssertAlpha(bsp, 0x68, 0xE7);
        AssertAlpha(dff, 0x68, 0xE7);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.True(dff.IsAdditive);
        Assert.False(dff.IsSubtractive);
        var document = new ModelDocument { Name = "raw-material" };
        var index = RwGeometryWriter.AddRwMaterial(document, dff, null, false);
        var output = document.Materials[index];
        Assert.Equal(new Vector4(18 / 255f, 52 / 255f, 86 / 255f, 171 / 255f), output.BaseColor);
        var metadata = Assert.IsType<RwGsAlphaRenderMetadata>(Assert.Single(output.NativeMetadata));
        Assert.Equal(dff.GsAlpha, metadata.GsAlpha);
        Assert.Equal(dff.GsAlphaFix, metadata.GsAlphaFix);
        Assert.Equal(dff.IsAdditive, metadata.IsAdditive);
        Assert.Equal(dff.IsSubtractive, metadata.IsSubtractive);
        Assert.Equal(dff.IsBlend, metadata.IsBlend);
        Assert.Equal(dff.TextureName, metadata.TextureName);
    }

    /// <summary>The last complete matching duplicate wins; unknown and short declarations cannot erase it.</summary>
    /// <param name="lastAlpha">The final qualifying raw value, including an intentional reset to zero.</param>
    [Theory]
    [InlineData((byte)0x62)]
    [InlineData((byte)0)]
    public void DuplicatePluginsUseLastCompleteValue(byte lastAlpha)
    {
        byte[] plugins = [.. Fixture.Plugin(Fixture.Payload(0x68, 17)),
            .. Fixture.Plugin(Fixture.Payload(0x48, 29, 43)),
            .. Fixture.Plugin(Fixture.Payload(0x44, 31), type: 0x0120),
            .. Fixture.Plugin(Fixture.Payload(lastAlpha, 0xD3)),
            .. Fixture.Plugin(Fixture.Payload(0x42, 19, 43))];
        var material = Fixture.Material(Fixture.Extension(plugins));
        AssertAlpha(Fixture.ParseBsp(material), lastAlpha, 0xD3);
        AssertAlpha(Fixture.ParseDff(material).Material, lastAlpha, 0xD3);
    }

    /// <summary>Only the first material-owned extension is considered even when it contains no complete matching declaration.</summary>
    /// <param name="kind">An empty, short or valid first extension.</param>
    [Theory]
    [InlineData("empty")]
    [InlineData("short")]
    [InlineData("valid")]
    public void FirstExtensionRemainsAuthoritative(string kind)
    {
        var first = kind switch
        {
            "empty" => Fixture.Extension([]),
            "short" => Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x68, 9, 43))),
            "valid" => Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x68, 9))),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var later = Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x62, 27)));
        var material = Fixture.Material([.. first, .. later]);
        var alpha = kind == "valid" ? (byte)0x68 : (byte)0;
        var fix = kind == "valid" ? (byte)9 : (byte)0;
        AssertAlpha(Fixture.ParseBsp(material), alpha, fix);
        AssertAlpha(Fixture.ParseDff(material).Material, alpha, fix);
    }

    /// <summary>DFF observes metadata before textures while BSP preserves its original post-texture observation cursor.</summary>
    [Fact]
    public void PreTextureExtensionPreservesEachFormatsDeclaredPolicy()
    {
        var first = Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x68, 9)));
        var later = Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x62, 27)));
        var material = Fixture.Material([.. first, .. Fixture.Texture(), .. later], textured: true);
        AssertAlpha(Fixture.ParseDff(material).Material, 0x68, 9);
        AssertAlpha(Fixture.ParseBsp(material), 0x62, 27);
    }

    /// <summary>An earlier unrelated native refusal does not prevent DFF compatibility metadata extraction.</summary>
    [Fact]
    public void EarlierNativeRefusalDoesNotSuppressAlphaObservation()
    {
        var extension = Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x42, 0xF3)));
        var material = Fixture.Material(extension, earlierRefusal: true);
        var (parsed, reason) = Fixture.ParseDff(material);
        Assert.Contains("material struct extent", reason);
        AssertAlpha(parsed, 0x42, 0xF3);
        AssertFields(parsed, false);
    }

    /// <summary>Malformed parent, plugin and physical-file extents cannot borrow otherwise usable fields from adjacent bytes.</summary>
    /// <param name="kind">The independently malformed boundary or size declaration.</param>
    [Theory]
    [InlineData("extension-parent")]
    [InlineData("extension-file")]
    [InlineData("plugin-extension")]
    [InlineData("plugin-overflow")]
    [InlineData("preceding-child")]
    public void MalformedExtentsCannotBorrowSiblingBytes(string kind)
    {
        var complete = Fixture.Plugin(Fixture.Payload(0x68, 0xF3));
        var children = kind switch
        {
            "extension-parent" => Fixture.Extension(complete, (uint)complete.Length + 4),
            "extension-file" => Fixture.Extension(Fixture.Plugin(Fixture.Payload(0, 0, 12)), 56),
            "plugin-extension" => Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x68, 0xF3, 43), 44)),
            "plugin-overflow" => Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x68, 0xF3), uint.MaxValue)),
            "preceding-child" => Fixture.Plugin([], uint.MaxValue, 0x98765432),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        byte[] suffix = kind == "extension-parent" ? [0x68, 0xF3, 0x68, 0xF3] : [];
        var material = Fixture.Material(children);
        AssertAlpha(Fixture.ParseBsp(material, suffix), 0, 0);
        AssertAlpha(Fixture.ParseDff(material, suffix).Material, 0, 0);
    }

    /// <summary>A malformed later plugin stops scanning but retains fields from the earlier complete declaration.</summary>
    [Fact]
    public void MalformedLaterPluginPreservesEarlierCompleteValue()
    {
        var valid = Fixture.Plugin(Fixture.Payload(0x62, 71));
        var invalid = Fixture.Plugin(Fixture.Payload(0x68, 89, 43), 44);
        var material = Fixture.Material(Fixture.Extension([.. valid, .. invalid]));
        AssertAlpha(Fixture.ParseBsp(material), 0x62, 71);
        AssertAlpha(Fixture.ParseDff(material).Material, 0x62, 71);
    }

    /// <summary>Legacy material salvage cannot extend alpha observation beyond the original enclosing material list.</summary>
    [Fact]
    public void MaterialListBoundaryPreventsBorrowingCompletePhysicalPlugin()
    {
        var material = Fixture.Material(Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x68, 0xF3))));
        // Both fields remain physically present, outside the shortened list's declared boundary.
        var bsp = Fixture.ParseBsp(material, listTrim: 8);
        var (dff, reason) = Fixture.ParseDff(material, listTrim: 8);
        AssertAlpha(bsp, 0, 0);
        AssertAlpha(dff, 0, 0);
        AssertFields(bsp, false);
        AssertFields(dff, false);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    /// <summary>The same plugin identity under a texture or atomic is never treated as material-owned alpha.</summary>
    /// <param name="owner">The non-material owner of the plugin.</param>
    [Theory]
    [InlineData("texture")]
    [InlineData("atomic")]
    public void NonMaterialPluginsDoNotSupplyAlpha(string owner)
    {
        var plugin = Fixture.Plugin(Fixture.Payload(0x68, 0xF3));
        var material = owner == "texture"
            ? Fixture.Material(Fixture.Texture(plugin), textured: true)
            : Fixture.Material(Fixture.Extension([]));
        var clump = Fixture.ParseClump(material, owner == "atomic" ? plugin : null);
        AssertAlpha(Assert.Single(Assert.Single(clump.Geometries).Materials), 0, 0);
        Assert.False(string.IsNullOrWhiteSpace(clump.NativePreviewUnsupportedReason));
        AssertAlpha(Fixture.ParseBsp(material), 0, 0);
    }

    /// <summary>Raw alpha survives a complete DFF envelope while its unsupported material library remains refused.</summary>
    [Fact]
    public void CompleteDffRetainsPluginRefusalAndRawFields()
    {
        var material = Fixture.Material(Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x44, 128))));
        var clump = Fixture.ParseClump(material);
        var original = Assert.Single(Assert.Single(clump.Geometries).Materials);
        AssertAlpha(original, 0x44, 128);
        Assert.Null(original.NeversoftMaterial);
        Assert.Equal("Unsupported Neversoft material library or payload extent.", clump.NativePreviewUnsupportedReason);
    }

    /// <summary>Original raw alpha is retained: the supported skater reaches its native program, while the bird remains refused.</summary>
    /// <param name="bird">Chooses the one-material bird or the skater's five- and six-material geometries.</param>
    /// <returns>The bounded original-file read, metadata and actual preparation assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealSourcesRetainRawAlphaAndSelectTheSupportedProgram(bool bird)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The one retained THPS3 fixture is unavailable.");
        var relative = bird ? "SKATE3/pre/SI/Models/bird_b/bird_b.skn" : "SKATE3/pre/cas_male/models/skater_m/skater_m.skn";
        var path = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(BuildName), relative);
        Assert.SkipWhen(!File.Exists(path), "The one retained THPS3 fixture is unavailable.");
        var bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        var expectedHash = bird ? "525BF6F0C6F216B4D483509FB2B9E3DC4836CAE30E1492C5A231471DBE6DA0BE"
            : "DB56BFBC17E0772E7B3C1DD03D9C0CE5863A2723C714525B325F6533779F99B6";
        Assert.Equal(expectedHash, Convert.ToHexString(SHA256.HashData(bytes)));
        var clump = RwDffFile.Parse(bytes);
        if (bird)
        {
            Assert.Single(Assert.Single(clump.Geometries).Materials);
        }
        else
        {
            Assert.Collection(clump.Geometries,
                first => Assert.Equal(5, first.Materials.Length),
                second => Assert.Equal(6, second.Materials.Length));
        }
        var expectedAlpha = bird ? (byte)0x44 : (byte)0;
        Assert.All(clump.Geometries, geometry =>
            Assert.All(geometry.Materials, material => AssertAlpha(material, expectedAlpha, 0)));
        Assert.SkipWhen(!File.Exists(Path.ChangeExtension(path, ".tex")), "The original texture companion is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = Path.GetFileName(path),
            OutputStem = "original-material",
            SourceKind = ModelSourceKind.RenderWareDff,
            CancellationToken = token
        });
        var admitted = DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, path, out var scene, out var reason, token);
        if (bird)
        {
            Assert.False(admitted);
            Assert.Null(scene);
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }
        else
        {
            Assert.Null(clump.NativePreviewUnsupportedReason);
            Assert.True(admitted, reason);
            Assert.NotNull(scene);
            Assert.True(DffPs2SkinSceneAdapter.UsesNativeRoute(scene));
            Assert.Equal(11, scene.Materials.Count);
            Assert.Empty(scene.Animations);
        }
    }

    /// <summary>DFF texture/color alpha policy remains unchanged by raw metadata; the established BSP GS blend policy remains active.</summary>
    /// <param name="forBsp">Whether the existing BSP material policy is selected.</param><param name="materialAlpha">Original color alpha.</param>
    /// <param name="pixelAlpha">Second source texel alpha.</param><param name="expected">The existing writer alpha classification.</param>
    [Theory]
    [InlineData(false, (byte)255, (byte)255, ModelAlphaMode.Opaque)]
    [InlineData(false, (byte)255, (byte)0, ModelAlphaMode.Mask)]
    [InlineData(false, (byte)255, (byte)128, ModelAlphaMode.Blend)]
    [InlineData(false, (byte)127, (byte)255, ModelAlphaMode.Blend)]
    [InlineData(true, (byte)255, (byte)255, ModelAlphaMode.Blend)]
    public void WriterRetainsOriginalAlphaClassification(bool forBsp, byte materialAlpha, byte pixelAlpha, ModelAlphaMode expected)
    {
        var extension = Fixture.Extension(Fixture.Plugin(Fixture.Payload(0x44, 128)));
        var bytes = Fixture.Material([.. Fixture.Texture(), .. extension], textured: true, alpha: materialAlpha);
        var material = forBsp ? Fixture.ParseBsp(bytes) : Fixture.ParseDff(bytes).Material;
        var document = new ModelDocument { Name = "alpha-policy" };
        var png = Fixture.Png(pixelAlpha);
        var index = RwGeometryWriter.AddRwMaterial(document, material, name =>
        {
            Assert.Equal("paint", name);
            return png;
        }, forBsp);
        var output = document.Materials[index];
        Assert.Equal(expected, output.AlphaMode);
        var metadata = Assert.IsType<RwGsAlphaRenderMetadata>(Assert.Single(output.NativeMetadata));
        Assert.Equal(0x44, metadata.GsAlpha);
        Assert.Equal(128, metadata.GsAlphaFix);
        Assert.NotNull(output.TextureIndex);
    }

    /// <summary>Checks retained source fields independently of newly observed plugin metadata.</summary>
    /// <param name="material">The actual parsed material.</param><param name="textured">Whether names are expected.</param>
    private static void AssertFields(RwMaterial material, bool textured)
    {
        Assert.Equal((0x12, 0x34, 0x56, 0xAB), ((int)material.R, (int)material.G, (int)material.B, (int)material.A));
        Assert.Equal(0.25f, material.Ambient);
        Assert.Equal(0.5f, material.Specular);
        Assert.Equal(0.75f, material.Diffuse);
        Assert.Equal(textured ? "paint" : null, material.TextureName);
        Assert.Equal(textured ? "mask" : null, material.MaskName);
    }

    /// <summary>Checks the exact raw source register bytes without imposing a new interpretation.</summary>
    /// <param name="material">The actual parsed material.</param><param name="alpha">Expected byte37.</param><param name="fix">Expected byte41.</param>
    private static void AssertAlpha(RwMaterial material, byte alpha, byte fix)
    {
        Assert.Equal(alpha, material.GsAlpha);
        Assert.Equal(fix, material.GsAlphaFix);
    }
}
