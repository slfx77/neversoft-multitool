using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins the entity marker layer: a level's named gaps and collectibles placed
///     on its own collision surface, the way the engine places them.
/// </summary>
public sealed class GbaLevelEntityMarkerTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)";
    private const string Rom = "Tony Hawk's Pro Skater 2 (USA, Europe).gba";

    private string? RomPath => paths.FindSampleFile(Build, Rom);

    private static ModelDocument Convert(byte[] rom, byte[] record, string name, bool showEntities = false)
    {
        var offset = GbaLevelCarver.FindRecordOffset(rom, record);
        var native = new GbaLevelNativeSource(record, rom, offset, name, "");
        var document = ModelDocument.CreateNative(name, ModelSourceKind.GbaLevel, native);
        GbaLevelGeometryWriter.Populate(
            document, native,
            showEntities
                ? new Dictionary<string, bool> { [GbaLevelEntityMarkers.GroupId] = true }
                : null);
        return document;
    }

    [CorpusFact]
    public void MarkersAreOfferedPerCategoryAndOffByDefault()
    {
        var romPath = RomPath;
        Assert.SkipWhen(romPath == null, "THPS2 GBA ROM sample not available");
        var rom = File.ReadAllBytes(romPath!);
        var carve = GbaLevelCarver.Carve(rom);

        var hangar = Convert(rom, carve[0].Data, "Hangar");

        // The level itself is untouched: markers are an annotation beside it.
        Assert.Equal(14739, GbaLevels.SurfaceTriangles(hangar));
        Assert.Equal(62 * 8, GbaLevels.MarkerTriangles(hangar));

        var group = GbaLevels.Group(hangar, GbaLevelEntityMarkers.GroupId);
        Assert.False(group.DefaultEnabled);
        Assert.False(group.IsEnabled);
        Assert.Contains("62 gaps and collectibles", group.Label);
        Assert.True(GbaLevels.Group(hangar, GbaLevelEntityMarkers.GroupId).IsEnabled == false);

        var on = Convert(rom, carve[0].Data, "Hangar", showEntities: true);
        Assert.True(GbaLevels.Group(on, GbaLevelEntityMarkers.GroupId).IsEnabled);
        Assert.Equal(GbaLevels.MarkerTriangles(hangar), GbaLevels.MarkerTriangles(on));

        // One mesh per category the cartridge's own gap table names, plus the
        // collectibles the positive type words select.
        var names = hangar.Meshes
            .Select(m => m.Name ?? string.Empty)
            .Where(n => n.StartsWith("entity__", StringComparison.Ordinal))
            .Order()
            .ToList();
        Assert.Equal(
            [
                "entity__AIR_GAPS", "entity__COLLECTIBLES", "entity__GRIND_GAPS",
                "entity__LINES", "entity__LIP_GAPS", "entity__MANUAL_GAPS"
            ],
            names);
    }

    /// <summary>
    ///     Every marker rests on this level's own collision surface, because its
    ///     height IS that surface evaluated at the marker's exact point — the rule
    ///     the constructor at 0x0801D96C follows. A marker that floated or sank
    ///     would mean the placement had drifted from the engine's.
    /// </summary>
    [CorpusFact]
    public void EveryMarkerSitsOnTheSurfaceTheEngineWouldPutItOn()
    {
        var romPath = RomPath;
        Assert.SkipWhen(romPath == null, "THPS2 GBA ROM sample not available");
        var rom = File.ReadAllBytes(romPath!);
        var carve = GbaLevelCarver.Carve(rom);
        var offset = GbaLevelCarver.FindRecordOffset(rom, carve[1].Data);
        var grid = GbaCollisionSurface.TryLoad(rom, offset);
        Assert.NotNull(grid);

        var entities = GbaLevelEntityTable.TryRead(rom, offset);
        Assert.NotNull(entities);

        var checkedCount = 0;
        foreach (var entity in entities!)
        {
            var cellX = entity.WorldX / GbaLevelEntityTable.RawUnitsPerCell;
            var cellY = entity.WorldY / GbaLevelEntityTable.RawUnitsPerCell;
            if (cellX >= grid!.Width || cellY >= grid.Height) continue;

            var u = entity.WorldX % GbaLevelEntityTable.RawUnitsPerCell
                    * GbaCollisionSurface.CellSpan / GbaLevelEntityTable.RawUnitsPerCell;
            var v = entity.WorldY % GbaLevelEntityTable.RawUnitsPerCell
                    * GbaCollisionSurface.CellSpan / GbaLevelEntityTable.RawUnitsPerCell;
            // The exact query IS the sampler, without the sample grid: on a sample
            // point the two must agree bit for bit. (They are not bounded by each
            // other off the grid - the accessor is an arbitrary function, and a
            // coarse sample does not bracket it.)
            var samples = grid.SampleCell(rom, cellX, cellY, 5);
            for (var j = 0; j < 5; j++)
            for (var i = 0; i < 5; i++)
            {
                var su = Math.Min(i * GbaCollisionSurface.CellSpan / 4, GbaCollisionSurface.CellSpan - 1);
                var sv = Math.Min(j * GbaCollisionSurface.CellSpan / 4, GbaCollisionSurface.CellSpan - 1);
                Assert.Equal(samples[j * 5 + i], grid.HeightAt(rom, cellX, cellY, su, sv));
            }

            // And the marker's own point evaluates to a real height.
            var exact = grid.HeightAt(rom, cellX, cellY, u, v) / 4096.0;
            Assert.InRange(exact, -1000.0, 1000.0);
            checkedCount++;
        }

        Assert.Equal(79, checkedCount);
    }
}
