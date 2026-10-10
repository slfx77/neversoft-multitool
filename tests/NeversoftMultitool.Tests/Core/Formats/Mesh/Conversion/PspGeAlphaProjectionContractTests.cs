using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Real source-to-viewer metadata witnesses. Portable BLEND must retain, not
///     pretend to execute, the separate PSP test consumed by the browser/Blender.
///     Pixel coverage and floating-point boundaries are tested by the consumers.
/// </summary>
public sealed class PspGeAlphaProjectionContractTests(TestPaths paths)
{
    [Theory]
    [InlineData("Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)",
        "models/gameobjects/projectiles/shrimp/shrimp.mdl.psp",
        "5F2641C9B6D64AFFE8C4D7AB10D25012B45CF6FEC2480F05814240F3842F542F", 150u, 5, 0)]
    [InlineData("Tony Hawk's Project 8 (2006-10-15, PSP - Final)",
        "pak/multiplayer/multiplayer.pak/00011D90.mdl",
        "406E45C0D66344C46C7FBBEDA8EC1BDCBE6DDD403B1B9F789CB29961588736C1", 198u, 2, 6)]
    [InlineData("Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)",
        "pak/multiplayer/multiplayer.pak/00011D90.mdl",
        "406E45C0D66344C46C7FBBEDA8EC1BDCBE6DDD403B1B9F789CB29961588736C1", 198u, 2, 6)]
    public void AuthoredCombinedTests_RetainTheirRawBoundaryAndPortableBlendFallback(
        string build, string relative, string sha256, uint reference, int testedDraws, int opaqueDraws)
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "PSP sample builds unavailable");
        var path = Path.Combine(paths.SampleBuildsDir!, build, "PSP_GAME", "USRDIR", "datap", relative);
        Assert.SkipWhen(!File.Exists(path), "PSP alpha witness unavailable: " + relative);
        var sourceBytes = File.ReadAllBytes(path);
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(sourceBytes)));
        var native = PspGeMeshFile.Parse(sourceBytes);
        var states = native.Scene.Materials.ToDictionary(material => material.Checksum,
            material => Assert.IsType<PspGeMaterialInfo>(material.PspGe));
        var draws = native.Scene.Sectors.SelectMany(sector => sector.Meshes)
            .Select(mesh => states[mesh.MaterialChecksum]).ToArray();
        Assert.Equal(testedDraws, draws.Count(IsCombined));
        Assert.Equal(opaqueDraws, draws.Count(state => state is { AlphaBlendEnable: 0, AlphaTestEnable: 0 }));
        Assert.Equal(testedDraws + opaqueDraws, draws.Length);
        Assert.All(draws.Where(IsCombined), state => Assert.Equal(0xFF0007u | (reference << 8), state.AlphaTest));

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = Path.GetFileName(path),
            OutputStem = "alpha-witness",
            SourceKind = ModelSourceKind.XbxScene
        });
        var combined = document.Materials.Where(material => material.NativeMetadata
            .OfType<PspGeMaterialRenderMetadata>().Any(metadata => IsCombined(metadata.State))).ToArray();
        Assert.NotEmpty(combined);
        foreach (var material in combined)
        {
            Assert.Equal(ModelAlphaMode.Blend, material.AlphaMode);
            var metadata = Assert.Single(material.NativeMetadata.OfType<PspGeMaterialRenderMetadata>());
            Assert.True(metadata.AlphaTestUnapplied); // Describes standard glTF, not the native-aware consumer.
            Assert.False(metadata.BlendUnapplied);
            Assert.True(metadata.BaseTextureBound);
        }

        var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        Assert.True(triangles > 0);
        using var json = JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes, 12)));
        var emitted = json.RootElement.GetProperty("materials").EnumerateArray().ToArray();
        var tested = 0;
        foreach (var material in emitted)
        {
            var extras = material.GetProperty("extras");
            var state = extras.GetProperty("neversoftPspGeMaterial");
            Assert.Equal("psp_ge_material", state.GetProperty("kind").GetString());
            if (state.GetProperty("alphaBlendEnable").GetUInt32() != 1)
            {
                Assert.False(material.TryGetProperty("alphaMode", out var mode)
                             && mode.GetString() != "OPAQUE");
                Assert.False(state.GetProperty("alphaTestUnapplied").GetBoolean());
                continue;
            }

            tested++;
            Assert.Equal("BLEND", material.GetProperty("alphaMode").GetString());
            Assert.False(material.TryGetProperty("alphaCutoff", out _));
            Assert.Equal(1u, state.GetProperty("alphaTestEnable").GetUInt32());
            Assert.Equal(0x32u, state.GetProperty("blend").GetUInt32());
            Assert.Equal(0xFF0007u | (reference << 8), state.GetProperty("alphaTest").GetUInt32());
            Assert.True(state.GetProperty("alphaTestUnapplied").GetBoolean());
            Assert.False(extras.TryGetProperty("neversoftPspGeAlphaTestProjection", out _));
            Assert.True(extras.TryGetProperty(PspGeMipChainExport.MaterialKey, out _));
        }

        Assert.True(tested > 0);
    }

    private static bool IsCombined(PspGeMaterialInfo state)
    {
        return state is
        { AlphaBlendEnable: 1, Blend: 0x32, AlphaTestEnable: 1, AlphaTest: { } test }
               && (test & 7) == 7 && ((test >> 16) & 255) == 255;
    }
}