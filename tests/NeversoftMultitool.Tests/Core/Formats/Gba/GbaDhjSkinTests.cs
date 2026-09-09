using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins the Downhill Jam rider skin: the resource paired with each model, the
///     LZSS stream that closes on exactly one palette and one page, and the split
///     between the colours a skin owns and the ones it does not.
/// </summary>
public sealed class GbaDhjSkinTests(TestPaths paths)
{
    private string? RomPath => paths.FindSampleFile(
        "Tony Hawk's Downhill Jam (2006-11-7, GBA - Final)",
        "Tony Hawk's Downhill Jam (USA).gba");

    private (byte[] Rom, IReadOnlyList<GbaDhjModel.ModelInfo> Models)? Load()
    {
        var path = RomPath;
        if (path == null)
        {
            return null;
        }

        var rom = File.ReadAllBytes(path);
        return (rom, GbaDhjModel.FindModels(rom));
    }

    private static string Sha(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    [Fact]
    public void EverySkinClosesOnOnePaletteAndOnePageAndAShuffledPayloadClosesOnNone()
    {
        var loaded = Load();
        Assert.SkipWhen(loaded == null, "Downhill Jam GBA ROM sample not available");
        var (rom, models) = loaded.Value;
        Assert.Equal(24, models.Count);

        var skins = models.Select(model => GbaDhjSkin.TryRead(rom, model)).ToList();
        Assert.All(skins, Assert.NotNull);
        Assert.All(skins, skin =>
        {
            Assert.Equal(GbaDhjSkin.PaletteEntries, skin!.Palette.Length);
            Assert.Equal(GbaDhjSkin.PageSize * GbaDhjSkin.PageSize, skin.Page.Length);
            // The decoder reaches the end of the payload bar the pad bytes...
            Assert.InRange(skin.PayloadBytes - skin.ConsumedBytes, 0, 3);
            // ...and index 0, the key colour the rasterizer skips, is never a
            // texel: the page uses 1..46 of the 48 colours the skin carries.
            Assert.DoesNotContain((byte)0, skin.Page);
            Assert.True(skin.Page.Max() < GbaDhjSkin.ColoursUsed);
        });

        // The control: the same bytes in a different order close on none of the
        // 24, so "expands to exactly 0x600 consuming its payload" is a real gate
        // rather than something any byte string satisfies.
        var closed = 0;
        for (var index = 0; index < models.Count; index++)
        {
            var skin = skins[index]!;
            var resource = GbaDhjResources.Read(rom)[skin.ResourceIndex];
            var payload = rom.AsSpan(resource.DataOffset + 4, resource.Size - 4).ToArray();
            var random = new Random(index);
            for (var i = payload.Length - 1; i > 0; i--)
            {
                var j = random.Next(i + 1);
                (payload[i], payload[j]) = (payload[j], payload[i]);
            }

            if (GbaDhjSkin.TryDecodePayload(payload, out _, out _, out _))
            {
                closed++;
            }
        }

        Assert.Equal(0, closed);
    }

    /// <summary>
    ///     Model 19 is the live oracle: its decoded page reproduced the frame-4800
    ///     RAM capture at IWRAM <c>0x03005AF4</c> byte for byte once the loader's
    ///     128 marker is added to every texel.
    /// </summary>
    [Fact]
    public void TheLiveOracleModelsSkinIsExactAndTheSkinsAreSharedAsTheirClassSays()
    {
        var loaded = Load();
        Assert.SkipWhen(loaded == null, "Downhill Jam GBA ROM sample not available");
        var (rom, models) = loaded.Value;

        var skin = GbaDhjSkin.TryRead(rom, models[19]);
        Assert.NotNull(skin);
        Assert.Equal(0x10F + 2 * 19, skin.ResourceIndex);
        Assert.Equal(
            "bed761859de96fbcee59defaaeb4d3ccded38cf70b84d2ef0cd76cd6b444c0ac", Sha(skin.Page));

        var skins = models.Select(model => GbaDhjSkin.TryRead(rom, model)!).ToList();
        var digests = skins.Select(s => Sha(s.Page)).ToList();
        // Each pro has his own skin; the create-a-skater bodies share one per
        // class - eight bodies on one, six on the other.
        Assert.Equal(10, digests.Take(10).Distinct().Count());
        Assert.Single(digests.Skip(10).Take(8).Distinct());
        Assert.Single(digests.Skip(18).Distinct());
        Assert.Equal(12, digests.Distinct().Count());
    }

    /// <summary>
    ///     The 48 colours a skin owns are its own; everything above them is a grey
    ///     ramp identical in all 24 files, so no face may take a colour from there.
    /// </summary>
    [Fact]
    public void OnlyTheFirstFortyEightColoursBelongToTheSkin()
    {
        var loaded = Load();
        Assert.SkipWhen(loaded == null, "Downhill Jam GBA ROM sample not available");
        var (rom, models) = loaded.Value;
        var skins = models.Select(model => GbaDhjSkin.TryRead(rom, model)!).ToList();

        var tails = skins
            .Select(skin => Sha(skin.Palette.Skip(GbaDhjSkin.ColoursUsed)
                .SelectMany(BitConverter.GetBytes).ToArray()))
            .Distinct()
            .ToList();
        Assert.Single(tails);

        // It is a ramp: one grey level per eight entries, every channel equal.
        var tail = skins[0].Palette;
        for (var i = GbaDhjSkin.ColoursUsed; i < GbaDhjSkin.PaletteEntries; i++)
        {
            var (r, g, b) = GbaDhjSkin.ToRgb(tail[i]);
            Assert.Equal(r, g);
            Assert.Equal(g, b);
        }

        Assert.All(skins, skin =>
        {
            Assert.NotNull(skin.OwnedColour(GbaDhjSkin.ColoursUsed - 1));
            Assert.Null(skin.OwnedColour(GbaDhjSkin.ColoursUsed));
            Assert.Null(skin.OwnedColour(63));
        });

        // The pros' palettes are complete but for the key; a create-a-skater body
        // leaves nine slots as pure keys for the profile to fill at load.
        Assert.Equal(
            [1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9],
            skins.Select(static skin => skin.KeySlotCount));
    }

    /// <summary>
    ///     What the engine's own face consumer at ARM <c>0x08000C0C</c> does with
    ///     the shade byte: bit 7 clear draws through the page, and bit 7 set forms
    ///     a six-bit palette index from bits 0-4 and bit 6.
    /// </summary>
    [Fact]
    public void TheShadeByteSplitsFacesIntoTexturedAndFlatExactlyAsTheEngineReadsIt()
    {
        var loaded = Load();
        Assert.SkipWhen(loaded == null, "Downhill Jam GBA ROM sample not available");
        var (rom, models) = loaded.Value;

        var textured = 0;
        var flat = 0;
        var unbound = 0;
        var unboundModels = new List<int>();
        foreach (var model in models)
        {
            var before = unbound;
            foreach (var face in GbaDhjModel.ReadFaces(rom, model))
            {
                var (kind, value) = GbaDhjModelGeometryWriter.MaterialKeyOf(face, true);
                switch (kind)
                {
                    case 1:
                        textured++;
                        break;
                    case 2:
                        flat++;
                        if (value >= GbaDhjSkin.ColoursUsed)
                        {
                            unbound++;
                        }

                        break;
                    default:
                        Assert.Fail($"a skinned model has no diagnostic faces, got kind {kind}");
                        break;
                }
            }

            if (unbound > before)
            {
                unboundModels.Add(model.Index);
            }
        }

        Assert.Equal(151, textured);
        Assert.Equal(2423, flat);
        // Thirty-six faces across three pros index past the skin's own colours.
        Assert.Equal(36, unbound);
        Assert.Equal([4, 5, 9], unboundModels);

        // Without a skin every face keeps its authored group, which is what the
        // export falls back to when the pairing does not close.
        Assert.All(GbaDhjModel.ReadFaces(rom, models[0]), face =>
            Assert.Equal((0, face.Group), GbaDhjModelGeometryWriter.MaterialKeyOf(face, false)));
    }

    /// <summary>
    ///     A skin is only accepted for the model it is paired with: the pairing is
    ///     positional, so shifting it by one must be refused rather than decoded.
    /// </summary>
    [Fact]
    public void TheModelSkinPairingIsCheckedAgainstTheModelsOwnRecord()
    {
        var loaded = Load();
        Assert.SkipWhen(loaded == null, "Downhill Jam GBA ROM sample not available");
        var (rom, models) = loaded.Value;

        var resources = GbaDhjResources.Read(rom);
        Assert.Equal(341, resources.Count);
        Assert.All(models, model =>
        {
            var record = resources[GbaDhjSkin.ModelResourceBase + 2 * model.Index];
            Assert.Equal(GbaDhjResources.RawKind, record.Kind);
            Assert.Equal(model.HeaderOffset - GbaDhjSkin.ModelHeaderInJbog, record.DataOffset);
        });

        // A model paired against its neighbour's resource pair fails the check.
        var shifted = models[5] with { Index = 6 };
        Assert.Null(GbaDhjSkin.TryRead(rom, shifted));
    }
}