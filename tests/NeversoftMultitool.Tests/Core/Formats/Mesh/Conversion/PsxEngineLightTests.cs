using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Ground truth for the PS1 light rigs lifted out of the game binaries.
///     The engine lights a face in two GTE steps. <c>GetDynamicLighting</c>
///     runs <c>NCCS</c> per normal with the RGB register at white and stores
///     <c>min(0x7FFF, ambient + ColorMatrix x max(0, LightMatrix . N)) x 255/256</c>,
///     cut to steps of 32/4096; <c>ProcessPolys</c> then multiplies the face's
///     authored colour by that light with <c>DCPL</c> and saturates the product
///     at 255. The light itself is not clamped, so it can exceed 1.0.
///     Expectations below are hand-computed from the fixed-point table values
///     the decomp names, not read back from <see cref="PsxEngineLight" />.
/// </summary>
public sealed class PsxEngineLightTests
{
    // PS1 space is Y-DOWN: -Y faces up on screen, +Y faces down.
    private static readonly Vector3 FacingUp = new(0f, -1f, 0f);
    private static readonly Vector3 FacingDown = new(0f, 1f, 0f);
    private static readonly Vector3 FacingForward = new(0f, 0f, 1f);

    private static readonly string[] ExpectedPresetNames =
        ["item-default", "skater", "skater-mars", "spiderman-player"];

    private static readonly Vector3[] SampleNormals =
    [
        FacingUp, FacingDown, FacingForward,
        Vector3.Normalize(new Vector3(1f, 1f, 1f)),
        Vector3.Normalize(new Vector3(-1f, -1f, -1f))
    ];

    /// <summary>
    ///     Round-3 audit item 1 (fixed 2026-08-05): the skinned writer exports
    ///     the ATTACHMENT-RESOLVED normal, but the bake once lit the raw mesh's
    ///     vertex — so a stitched corner's baked colour disagreed with its
    ///     shipped NORMAL (~24% of vertices, 20–35% off; hamhead mean 33.6%).
    ///     The lit colour is a function of the normal and the authored colour,
    ///     so every vertex sharing a primitive, a normal and an authored colour
    ///     must share ONE lit colour. Every one of hamhead's 289 lit faces lights
    ///     each corner from its own normal (face flag 0x0008), so the exported
    ///     normal is the lit normal. The tolerance allows one 32/4096 step of the
    ///     stored light between normals that round to the same exported vector.
    /// </summary>
    [CorpusFact]
    public void BakedLight_IsAFunctionOfTheExportedNormalAndAuthoredColour_OnAStitchedCharacter()
    {
        var paths = new TestPaths();
        var path = paths.FindSampleFile(
            "Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", "hamhead.psx");
        Assert.SkipWhen(path == null, "SM2EE hamhead.psx sample not available");

        var lit = Primitives(Parse(path!, "item-default"));
        var authored = Primitives(Parse(path!, null));
        Assert.Equal(authored.Length, lit.Length);

        var conflicts = 0;
        var groups = 0;
        for (var primitive = 0; primitive < lit.Length; primitive++)
        {
            Assert.Equal(authored[primitive].Length, lit[primitive].Length);
            var byKey = new Dictionary<(int, int, int, int, int, int), Vector4>();
            for (var corner = 0; corner < lit[primitive].Length; corner++)
            {
                var vertex = lit[primitive][corner];
                var source = authored[primitive][corner].PsxPacketColor ?? authored[primitive][corner].Color;
                var key = (
                    (int)MathF.Round(vertex.Normal.X * 1000f),
                    (int)MathF.Round(vertex.Normal.Y * 1000f),
                    (int)MathF.Round(vertex.Normal.Z * 1000f),
                    (int)MathF.Round(source.X * 255f),
                    (int)MathF.Round(source.Y * 255f),
                    (int)MathF.Round(source.Z * 255f));
                var colour = vertex.PsxPacketColor ?? vertex.Color;
                if (byKey.TryGetValue(key, out var seen))
                {
                    if (Vector4.Distance(seen, colour) > 4f / 255f)
                    {
                        conflicts++;
                    }
                }
                else
                {
                    byKey[key] = colour;
                    groups++;
                }
            }
        }

        Assert.True(groups > 100, $"expected a real vertex population, saw {groups} groups");
        Assert.Equal(0, conflicts);
    }

    [Fact]
    public void DefaultRig_StoresTheHandComputedLightForUpDownAndForwardNormals()
    {
        // Up: light 2 is (0,-1,0), so each channel takes its row's second column.
        // R = (0x200 + 0x900) x 255/256 = 2805 -> 2784 after the 32-step cut;
        // G = (0x200 + 0xD00) -> 3825 -> 3808; B = (0x200 + 0x1000) -> 4590 -> 4576.
        Assert.Equal((2784, 3808, 4576), PsxEngineLight.Default.StoredLight(FacingUp));
        // Down: light 1 is (0,+1,0): R = 0x200 + 0x1000, G = 0x200 + 0x800, B = 0x200 + 0x200.
        Assert.Equal((4576, 2528, 992), PsxEngineLight.Default.StoredLight(FacingDown));
        // Forward: light 3 is (0,0,+1), whose column is 0x800 in every row.
        Assert.Equal((2528, 2528, 2528), PsxEngineLight.Default.StoredLight(FacingForward));
    }

    [Fact]
    public void DefaultRig_LightIsNotClampedAtOne()
    {
        // Blue on an up-facing surface is 4576/4096 = 1.117: brighter than the
        // authored colour, and only the product saturates.
        var lit = PsxEngineLight.Default.Evaluate(FacingUp);

        Assert.Equal(4576f / 4096f, lit.Z, 6);
        Assert.True(lit.Z > 1f);
        Assert.True(lit.Z > lit.X, "up-facing surfaces should read cool");
        Assert.True(PsxEngineLight.Default.Evaluate(FacingDown).X > 1f, "down-facing surfaces should read warm");
    }

    [Fact]
    public void Shade_MultipliesTheAuthoredColourByTheStoredLight()
    {
        // The reload leaves R's top bits in G's low bits and G's in B's, so up
        // reads IR = (2784, 3809, 4577): 200 x 2784 >> 12 = 135,
        // 200 x 3809 >> 12 = 185, 200 x 4577 >> 12 = 223.
        Assert.Equal(((byte)135, (byte)185, (byte)223),
            PsxEngineLight.Shade(200, 200, 200, PsxEngineLight.Default.StoredLight(FacingUp)));
        // Down reads IR = (4576, 2530, 993): 223, 123, 48.
        Assert.Equal(((byte)223, (byte)123, (byte)48),
            PsxEngineLight.Shade(200, 200, 200, PsxEngineLight.Default.StoredLight(FacingDown)));
        // Forward with an uneven colour, IR = (2528, 2529, 2529): 123, 79, 39.
        Assert.Equal(((byte)123, (byte)79, (byte)39),
            PsxEngineLight.Shade(200, 128, 64, PsxEngineLight.Default.StoredLight(FacingForward)));
    }

    [Fact]
    public void Shade_SaturatesTheProductWhereTheLightExceedsOne()
    {
        // 255 x 4577 >> 12 = 284, which the GPU colour cannot hold.
        Assert.Equal(((byte)173, (byte)237, (byte)255),
            PsxEngineLight.Shade(255, 255, 255, PsxEngineLight.Default.StoredLight(FacingUp)));
        // The same light brightens a colour below 255 without saturating it.
        var (_, _, blue) = PsxEngineLight.Shade(100, 100, 100, PsxEngineLight.Default.StoredLight(FacingUp));
        Assert.Equal((byte)111, blue);
    }

    [Fact]
    public void SkaterRig_IsMonochrome()
    {
        // Skater_DefaultLight repeats one row for R, G and B, so every normal
        // yields a neutral grey — this is the table long mislabelled here as a
        // "front-end preview light".
        foreach (var normal in new[] { FacingUp, FacingDown, FacingForward })
        {
            var lit = PsxEngineLight.Skater.Evaluate(normal);
            Assert.Equal(lit.X, lit.Y, 4);
            Assert.Equal(lit.Y, lit.Z, 4);
        }
    }

    [Fact]
    public void SkaterRig_IsBrightestFromAbove()
    {
        // 2944/4096 on light 2 (up-facing) against 640/4096 on light 1, over a
        // 2176/4096 ambient. Up-facing sums to 5120, x 255/256 = 5100, cut to
        // 5088 (1.24): the rig deliberately lights surfaces facing the key light
        // past their authored colour. Down-facing: 2816 -> 2805 -> 2784.
        var up = PsxEngineLight.Skater.Evaluate(FacingUp);
        var down = PsxEngineLight.Skater.Evaluate(FacingDown);

        Assert.Equal(5088f / 4096f, up.X, 6);
        Assert.Equal(2784f / 4096f, down.X, 6);
        Assert.True(up.X > down.X);
    }

    [Fact]
    public void NegativeIntensitiesClampInsteadOfDarkening()
    {
        // GTE lm=1 clamps each light's contribution at zero, so a normal facing
        // away from every light lands on pure ambient rather than going
        // negative: 2176 x 255/256 = 2167, cut to 2144.
        var lit = PsxEngineLight.Skater.Evaluate(new Vector3(0f, 0f, -1f));

        Assert.Equal(2144f / 4096f, lit.X, 6);
        Assert.True(lit.X > 0f);
    }

    [Fact]
    public void EveryStoredChannelIsAThirtyTwoStepWithinTheGteRange()
    {
        foreach (var (_, light) in PsxEngineLight.Presets)
        {
            foreach (var normal in SampleNormals)
            {
                var (r, g, b) = light.StoredLight(normal);
                foreach (var channel in new[] { r, g, b })
                {
                    Assert.InRange(channel, 0, 0x7FE0);
                    Assert.Equal(0, channel % 32);
                }

                Assert.Equal(1f, light.Evaluate(normal).W);
            }
        }
    }

    /// <summary>
    ///     Static items take the default rig only when the game's executable
    ///     carries it: Apocalypse's does not, and a port or a file with no
    ///     executable found has no profile to prove it.
    /// </summary>
    [Fact]
    public void StaticItemsTakeTheDefaultRigOnlyWhereTheExecutableCarriesIt()
    {
        var withRig = new PsxEngineProfile(6, true);
        var withoutRig = new PsxEngineProfile(null, false);
        Assert.Same(PsxEngineLight.Default, PsxEngineLight.ForStaticItems(FileOf(4, PsxMeshFormatRevision.NeversoftV4), withRig));
        Assert.Same(PsxEngineLight.Default, PsxEngineLight.ForStaticItems(FileOf(3, PsxMeshFormatRevision.NeversoftV3), withRig));
        Assert.Null(PsxEngineLight.ForStaticItems(FileOf(4, PsxMeshFormatRevision.NeversoftV4), PsxEngineProfile.Unknown));
        Assert.Null(PsxEngineLight.ForStaticItems(FileOf(3, PsxMeshFormatRevision.ApocalypseV3), withoutRig));
        Assert.Null(PsxEngineLight.ForStaticItems(FileOf(6, PsxMeshFormatRevision.NeversoftV6), withRig));
        Assert.Null(PsxEngineLight.ForStaticItems(FileOf(6, PsxMeshFormatRevision.NeversoftV6), PsxEngineProfile.Unknown));
    }

    [Fact]
    public void PresetLookupIsCaseInsensitiveAndRejectsUnknownNames()
    {
        Assert.Same(PsxEngineLight.Default, PsxEngineLight.FromName("item-default"));
        Assert.Same(PsxEngineLight.Default, PsxEngineLight.FromName("ITEM-DEFAULT"));
        Assert.Same(PsxEngineLight.Skater, PsxEngineLight.FromName(" skater "));
        Assert.Same(PsxEngineLight.SkaterMars, PsxEngineLight.FromName("skater-mars"));

        // Unknown and empty both mean "no named rig" rather than a silent
        // fallback to some rig the asset may not use.
        Assert.Null(PsxEngineLight.FromName("nonsense"));
        Assert.Null(PsxEngineLight.FromName(null));
        Assert.Null(PsxEngineLight.FromName("   "));
    }

    [Fact]
    public void PresetsOnlyContainRigsTheDecompNames()
    {
        // Guard against someone adding an address-only rig: every preset must
        // have a known SELECTOR — named by the decomp, or traced to the code
        // that assigns it. Spider-Man's 0x80098E00/E40 are deliberately absent:
        // nothing in the binary references them.
        Assert.Equal(
            ExpectedPresetNames,
            PsxEngineLight.Presets.Keys.OrderBy(static key => key, StringComparer.Ordinal));
    }

    private static ModelDocument Parse(string path, string? preset)
    {
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = "hamhead.psx",
            OutputStem = "hamhead",
            SourceKind = ModelSourceKind.Psx,
            PsxLightPreset = preset
        });
    }

    private static ModelVertex[][] Primitives(ModelDocument document)
    {
        return document.Meshes
            .SelectMany(static mesh => mesh.Primitives)
            .Select(static primitive => primitive.Vertices)
            .ToArray();
    }

    private static PsxMeshFile FileOf(ushort version, PsxMeshFormatRevision revision)
    {
        return new PsxMeshFile
        {
            Version = version,
            FormatRevision = revision,
            Objects = [],
            Meshes = [],
            MeshNameHashes = [],
            TextureHashes = []
        };
    }
}
