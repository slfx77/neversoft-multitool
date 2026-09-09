using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins THPS4's rider texture page, rebuilt the way the engine composites
///     it: nine outfit slots of whole-page RLE parts, a prefix-summed palette
///     base seeded at 160, and a transparent-keyed copy at base - 1.
/// </summary>
public sealed class GbaThps4RiderTexturePageTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)";
    private const string Rom = "Tony Hawk's Pro Skater 4 (USA, Europe).gba";

    private byte[]? Load()
    {
        var path = paths.FindSampleFile(Build, Rom);
        return path == null ? null : File.ReadAllBytes(path);
    }

    /// <summary>
    ///     The size array and the seed tile the OBJ palette exactly, and the
    ///     option arrays are the shape the walker reads.
    /// </summary>
    [CorpusFact]
    public void TheSizesTileThePaletteAndTheSlotsHoldTheirOptions()
    {
        var rom = Load();
        Assert.SkipWhen(rom == null, "THPS4 GBA ROM sample not available");

        Assert.Equal([24, 8, 16, 16, 8, 24, 72], GbaThps4RiderTexturePage.PaletteSizes(rom));
        Assert.Equal(
            [160, 184, 192, 208, 224, 232, 160],
            Enumerable.Range(0, 7).Select(part => GbaThps4RiderTexturePage.PaletteBase(rom, part)));

        // Parts 0-5 end exactly where the OBJ palette does.
        Assert.Equal(256,
            GbaThps4RiderTexturePage.PaletteBase(rom, 5) + GbaThps4RiderTexturePage.PaletteSizes(rom)[5]);

        Assert.Equal(
            [12, 14, 15, 27, 4, 5, 6, 15, 36],
            Enumerable.Range(0, GbaThps4RiderTexturePage.SlotCount)
                .Select(slot => GbaThps4RiderTexturePage.OptionCount(rom, slot)));
        Assert.Equal(190, GbaThps4RiderTexturePage.DeckEntryCount(rom));
    }

    /// <summary>
    ///     Every part stream in the cartridge is one whole page, and each part's
    ///     highest texel index is exactly its palette size — the closure that ties
    ///     the size array to the art rather than to a guess.
    /// </summary>
    [CorpusFact]
    public void EveryPartIsAWholePageWhoseTexelsFillExactlyItsPaletteWindow()
    {
        var rom = Load();
        Assert.SkipWhen(rom == null, "THPS4 GBA ROM sample not available");

        var entries = new HashSet<GbaThps4RiderTexturePage.PartEntry>();
        var partsById = new Dictionary<int, int>();
        var decalsById = new Dictionary<int, int>();
        for (var slot = 0; slot < GbaThps4RiderTexturePage.SlotCount; slot++)
        {
            for (var i = 0; i < GbaThps4RiderTexturePage.OptionCount(rom, slot); i++)
            {
                var option = GbaThps4RiderTexturePage.ReadOption(rom, slot, i);
                Assert.NotNull(option);
                foreach (var part in option.Value.Parts)
                {
                    entries.Add(part);
                    partsById[part.PartId] = partsById.GetValueOrDefault(part.PartId) + 1;
                }

                foreach (var decal in option.Value.Decals)
                {
                    entries.Add(decal);
                    decalsById[decal.PartId] = decalsById.GetValueOrDefault(decal.PartId) + 1;
                }
            }
        }

        // The parts list carries the body, the decals list the small overlays.
        Assert.Equal([0, 1, 2, 3, 4], partsById.Keys.Order());
        Assert.Equal([8, 9, 10, 11], decalsById.Keys.Order());
        Assert.Equal(202, entries.Count);

        var sizes = GbaThps4RiderTexturePage.PaletteSizes(rom);
        var highest = new Dictionary<int, int>();
        foreach (var entry in entries)
        {
            var pixels = GbaThps4RiderTexturePage.TryReadPartPixels(rom, entry.Art);
            Assert.NotNull(pixels);
            Assert.Equal(GbaRiderPage.Size * GbaRiderPage.Size, pixels.Length);
            highest[entry.PartId] = Math.Max(highest.GetValueOrDefault(entry.PartId), pixels.Max());
        }

        foreach (var part in partsById.Keys)
        {
            Assert.Equal(sizes[part], highest[part]);
        }

        Assert.Equal(1, highest[8]);
        Assert.Equal(1, highest[9]);
        Assert.Equal(4, highest[10]);
        Assert.Equal(4, highest[11]);
    }

    /// <summary>
    ///     The oracle a wrong page cannot pass: the rider's own authored texture
    ///     coordinates must land on painted texels. A page built from a single
    ///     part leaves most of them in holes.
    /// </summary>
    [CorpusFact]
    public void TheRidersOwnTexelsLandOnThePaintedPage()
    {
        var rom = Load();
        Assert.SkipWhen(rom == null, "THPS4 GBA ROM sample not available");

        var complex = GbaThps4RiderModel.TryLocate(rom);
        Assert.NotNull(complex);
        var faces = GbaThps4RiderModel.ReadFaces(complex.Rider);
        var texels = faces.SelectMany(f => new[] { f.T0, f.T1, f.T2 })
            .Select(t => (X: Math.Min(t.U / 4, GbaRiderPage.Size - 1), Y: Math.Min(t.V / 4, GbaRiderPage.Size - 1)))
            .ToArray();

        var page = GbaThps4RiderTexturePage.TryBuildRider(rom);
        Assert.NotNull(page);
        Assert.Equal([0, 1, 2, 3, 5], page.Value.Parts.Select(p => p.PartId).Order());

        static double Coverage(GbaRiderPage page, (int X, int Y)[] texels)
        {
            return texels.Count(t => page.Indices[t.Y * GbaRiderPage.Size + t.X] != 0) / (double)texels.Length;
        }

        var full = Coverage(page.Value, texels);
        Assert.InRange(full, 0.97, 1.0);

        // Control: the same rider on a page carrying only its first part.
        var option = GbaThps4RiderTexturePage.ReadOption(rom, GbaThps4RiderTexturePage.OutfitSlot, 0)!.Value;
        var single = GbaThps4RiderTexturePage.TryBuild(rom, option.Parts.Take(1), [])!.Value;
        Assert.True(Coverage(single, texels) < 0.6, "a one-part page should leave the rider mostly in holes");

        // Every painted texel's index sits inside its own part's palette window.
        foreach (var part in page.Value.Parts)
        {
            var size = GbaThps4RiderTexturePage.PaletteSizes(rom)[part.PartId];
            foreach (var pixel in part.Pixels)
            {
                if (pixel == 0)
                {
                    continue;
                }

                Assert.InRange(pixel + part.PaletteBase - 1, part.PaletteBase, part.PaletteBase + size - 1);
            }
        }

        // The palette is real colour, not a wash: the five parts' windows are filled.
        Assert.True(page.Value.Palette.Count(c => c != 0) >= 80);
    }

    [CorpusFact]
    public void TheRiderExportsWithThePageAttachedAndTheOtherModelsDoNot()
    {
        var rom = Load();
        Assert.SkipWhen(rom == null, "THPS4 GBA ROM sample not available");

        var complex = GbaThps4RiderModel.TryLocate(rom);
        Assert.NotNull(complex);

        var document = Export(rom, complex, 0);
        Assert.Single(document.Textures);
        Assert.All(document.Materials, m =>
        {
            Assert.NotNull(m.TextureIndex);
            Assert.DoesNotContain("_debug", m.Name, StringComparison.Ordinal);
        });

        var other = Export(rom, complex, 1);
        Assert.Empty(other.Textures);
        Assert.All(other.Materials, m => Assert.EndsWith("_debug", m.Name, StringComparison.Ordinal));
    }

    private static ModelDocument Export(byte[] rom, GbaThps4RiderModel.Complex complex, int model)
    {
        var record = rom.AsSpan(
            complex.DirectoryOffset + model * GbaThps4RiderModel.DirectoryRecordSize,
            GbaThps4RiderModel.DirectoryRecordSize).ToArray();
        var native = new GbaThps4RiderNativeSource(record, rom);
        var document = ModelDocument.CreateNative("rider", ModelSourceKind.GbaModel, native);
        GbaThps4RiderGeometryWriter.Populate(document, native);
        return document;
    }
}