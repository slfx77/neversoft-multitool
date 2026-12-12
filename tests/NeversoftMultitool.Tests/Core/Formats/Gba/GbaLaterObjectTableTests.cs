using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins the level-object table THPS4 through American Sk8land share: a slot in
///     the collision header the surface and rail readers walk past, holding one
///     12-byte record per placed object.
/// </summary>
public sealed class GbaLaterObjectTableTests(TestPaths paths)
{
    /// <summary>build, levels carrying a table, total objects.</summary>
    public static TheoryData<string, int, int> Carts => new()
    {
        { "Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)", 8, 761 },
        { "Tony Hawk's Underground (2003-10-27, GBA - Final)", 10, 504 },
        { "Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", 7, 359 },
        { "Tony Hawk's American Sk8land (2005-10-18, GBA - Final)", 12, 169 }
    };

    private byte[]? Load(string build)
    {
        var path = paths.FindSampleFiles(build, "*.gba").FirstOrDefault();
        return path == null ? null : File.ReadAllBytes(path);
    }

    private static IEnumerable<(GbaLaterCollisionSurface.Grid Grid, IReadOnlyList<GbaLaterObjectTable.GbaLaterObject> Objects)>
        Levels(byte[] rom)
    {
        foreach (var level in GbaLaterLevelArt.FindLevels(rom))
        {
            var grid = GbaLaterCollisionSurface.TryLoad(rom, level.LevelRecordOffset);
            if (grid == null)
                continue;
            yield return (grid, GbaLaterObjectTable.Read(rom, grid));
        }
    }

    [CorpusTheory]
    [MemberData(nameof(Carts))]
    public void EveryLevelsObjectsLandInsideItsOwnGrid(string build, int levels, int objects)
    {
        var rom = Load(build);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");

        var withTable = 0;
        var total = 0;
        var lettersEverywhere = 0;
        var playable = 0;
        foreach (var (grid, placed) in Levels(rom!))
        {
            if (placed.Count == 0)
                continue;
            withTable++;
            total += placed.Count;
            Assert.All(placed, o =>
            {
                // The walk stops at the first record that leaves the grid, so a
                // returned record is in-grid by construction; assert it anyway,
                // because that is the property the table is located by.
                Assert.InRange(o.X, 0, grid.Width * GbaLaterObjectTable.RawUnitsPerCell - 1);
                Assert.InRange(o.Y, 0, grid.Height * GbaLaterObjectTable.RawUnitsPerCell - 1);
                Assert.InRange(o.CellX, 0, grid.Width - 1);
                Assert.InRange(o.CellY, 0, grid.Height - 1);
            });

            // Ids 0-9 travel together: a level that places any of them places all
            // ten. That is the shape of the two five-letter collectible words
            // these games' goal text names, though nothing here says which is which.
            var low = placed.Where(static o => o.Type <= 9).Select(static o => o.Type).ToHashSet();
            if (low.Count == 0)
                continue;
            playable++;
            if (low.SetEquals(Enumerable.Range(0, 10)))
                lettersEverywhere++;
        }

        Assert.Equal(levels, withTable);
        Assert.Equal(objects, total);
        Assert.True(playable > 0);
        Assert.Equal(playable, lettersEverywhere);
    }

    /// <summary>
    ///     The control: +0x24 is the table, not just any pointer that happens to
    ///     land on plausible bytes. Every other pointer in the header yields a
    ///     shorter walk, and the three the surface reader owns yield nothing.
    /// </summary>
    [CorpusFact]
    public void OnlyTheTablesOwnHeaderSlotWalksTheWholeTable()
    {
        var rom = Load("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)");
        Assert.SkipWhen(rom == null, "THUG2 ROM sample not available");

        var (grid, objects) = Levels(rom!).First(static level => level.Objects.Count > 0);
        Assert.NotEmpty(objects);

        var beaten = 0;
        for (var slot = 0x08; slot < 0x30; slot += 4)
        {
            if (slot == GbaLaterObjectTable.TableOffset)
                continue;
            var alternative = ReadAt(rom!, grid, slot);
            if (alternative >= objects.Count)
                beaten++;
        }

        Assert.Equal(0, beaten);
    }

    [CorpusTheory]
    [MemberData(nameof(Carts))]
    public void TheMarkersRideTheSurfaceBehindADefaultOffGroup(string build, int levels, int objects)
    {
        _ = (levels, objects);
        var rom = Load(build);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");

        var carve = GbaLevelCarver.Carve(rom!);
        var record = carve[0].Data;
        var offset = GbaLevelCarver.FindRecordOffset(rom!, record);
        var document = Convert(rom!, record, offset, null);

        var group = GbaLevels.Group(document, GbaLaterObjectMarkers.GroupId);
        Assert.False(group.DefaultEnabled);
        Assert.False(group.IsEnabled);
        Assert.StartsWith("Level objects (", group.Label, StringComparison.Ordinal);

        Assert.DoesNotContain(document.Scenes[0].RootNodeIndices,
            index => document.Nodes[index].Name.StartsWith(GbaLaterObjectMarkers.MeshPrefix, StringComparison.Ordinal));
        var enabled = Convert(rom!, record, offset, new Dictionary<string, bool>
        {
            [GbaLaterObjectMarkers.GroupId] = true
        });
        Assert.Contains(enabled.Scenes[0].RootNodeIndices,
            index => enabled.Nodes[index].Name.StartsWith(GbaLaterObjectMarkers.MeshPrefix, StringComparison.Ordinal));

        var meshes = document.Meshes
            .Where(static mesh => mesh.Name.StartsWith("object__type_", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(meshes);
        // One octahedron per object: eight triangles, six vertices.
        Assert.All(meshes, mesh =>
        {
            var triangles = mesh.Primitives.Sum(static primitive => primitive.TriangleCount);
            Assert.Equal(0, triangles % 8);
            Assert.Equal(triangles / 8 * 6, mesh.Primitives.Sum(static p => p.Vertices.Length));
        });

        // Every marker stands over the level's own footprint. The tolerance is one
        // whole cell because the surface omits its out-of-bounds cells, so the
        // drawn mesh is smaller than the grid an object is allowed to sit in.
        const float cell = (float)(GbaLevelArtProjection.WorldUnitsPerCell * GbaLevelGeometryWriter.Scale);
        var surface = document.Meshes.First(mesh =>
            !mesh.Name.StartsWith("object__", StringComparison.Ordinal)
            && !mesh.Name.StartsWith("rails__", StringComparison.Ordinal));
        var corners = surface.Primitives.SelectMany(static p => p.Vertices).ToList();
        var minX = corners.Min(static v => v.Position.X);
        var maxX = corners.Max(static v => v.Position.X);
        var minZ = corners.Min(static v => v.Position.Z);
        var maxZ = corners.Max(static v => v.Position.Z);
        Assert.All(meshes.SelectMany(static m => m.Primitives).SelectMany(static p => p.Vertices), vertex =>
        {
            Assert.InRange(vertex.Position.X, minX - cell, maxX + cell);
            Assert.InRange(vertex.Position.Z, minZ - cell, maxZ + cell);
        });
    }

    private static int ReadAt(byte[] rom, GbaLaterCollisionSurface.Grid grid, int slot)
    {
        var address = BitConverter.ToUInt32(rom, grid.HeaderOffset + slot);
        if (address < 0x08000000 || address - 0x08000000 >= (uint)rom.Length)
            return 0;
        var at = (int)(address - 0x08000000);
        var count = 0;
        for (var i = 0; i < 512; i++)
        {
            var o = at + i * GbaLaterObjectTable.RecordBytes;
            if (o + GbaLaterObjectTable.RecordBytes > rom.Length)
                break;
            var x = BitConverter.ToUInt16(rom, o + 4);
            var y = BitConverter.ToUInt16(rom, o + 6);
            var pad = BitConverter.ToUInt16(rom, o + 10);
            if (pad != 0 || x >= grid.Width * GbaLaterObjectTable.RawUnitsPerCell
                         || y >= grid.Height * GbaLaterObjectTable.RawUnitsPerCell)
            {
                break;
            }

            count++;
        }

        return count;
    }

    private static ModelDocument Convert(
        byte[] rom, byte[] record, int offset, IReadOnlyDictionary<string, bool>? overrides)
    {
        var native = new GbaLevelNativeSource(record, rom, offset, "level", "");
        var document = ModelDocument.CreateNative("level", ModelSourceKind.GbaLevel, native);
        GbaLevelGeometryWriter.Populate(document, native, overrides);
        return document;
    }
}
