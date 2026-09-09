using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     Places a level's gameplay entities into a composited document — the
///     S-K-A-T-E letters, the trick orbs, the pedestrians and props its
///     <c>.prp</c> names.
///     An entity is its own one-piece model set, so drawing it is one more geometry
///     file moved into place. The rotation the record also carries is NOT applied:
///     the values are whole degrees, but which axis they turn about is
///     unestablished, and a wrong axis reads worse than none.
/// </summary>
internal static class NdsEntityPlacer
{
    public static int Place(
        ModelDocument document,
        IArchiveFileSystem container,
        NdsTextureLookup textures,
        NdsModelNames naming,
        uint levelIdA,
        CancellationToken cancellationToken)
    {
        if (!naming.Sets.TryGetValue(levelIdA, out var levelName))
        {
            return 0;
        }

        var dataName = NdsLevelEntities.DataFileFor(levelName);
        if (dataName == null)
        {
            return 0;
        }

        var dataEntry = container.FindByPath(dataName);
        if (dataEntry == null)
        {
            return 0;
        }

        byte[] data;
        try
        {
            data = container.ReadEntry(dataEntry);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return 0;
        }

        var placements = NdsLevelEntities.Parse(data, naming.Sets.Keys.ToHashSet());
        if (placements.Count == 0)
        {
            return 0;
        }

        var placed = 0;
        var cache = new Dictionary<uint, (ArchiveEntry Entry, byte[] Data, NdsGeometryFile File)?>();
        foreach (var placement in placements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!cache.TryGetValue(placement.SetId, out var model))
            {
                cache[placement.SetId] = model = Load(container, placement.SetId);
            }

            if (model == null)
            {
                continue;
            }

            var (entry, bytes, geometry) = model.Value;
            var groups = NdsGxInterpreter.Run(bytes, geometry);
            var before = document.Meshes.Count;
            NdsGeometryWriter.PopulateNdsGeometry(
                document, geometry, groups, textures.For(entry, groups),
                namePrefix: $"entity_{placement.ModelName}_{placed:D3}_",
                resourceNamePrefix: "entity__");

            // The writer emits in the file's own space; the placement moves it,
            // through the same Z-up to Y-up basis the writer uses for positions.
            var offset = new Vector3(
                placement.Position.X, placement.Position.Z, -placement.Position.Y);
            for (var m = before; m < document.Meshes.Count; m++)
            {
                foreach (var vertices in document.Meshes[m].Primitives.Select(static primitive => primitive.Vertices))
                {
                    for (var v = 0; v < vertices.Length; v++)
                    {
                        vertices[v] = vertices[v] with
                        {
                            Position = vertices[v].Position + offset
                        };
                    }
                }
            }

            placed++;
        }

        return placed;
    }

    private static (ArchiveEntry, byte[], NdsGeometryFile)? Load(
        IArchiveFileSystem container, uint idA)
    {
        // A gameplay entity is its own one-piece set, keyed by the same id twice.
        var entry = container.FindByPath(NdsModelSet.GeometryName(idA, idA)[2..]);
        if (entry == null)
        {
            return null;
        }

        try
        {
            var bytes = container.ReadEntry(entry);
            return NdsGeometryFile.TryParseValidated(bytes, out var geometry)
                ? (entry, bytes, geometry)
                : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }
}
