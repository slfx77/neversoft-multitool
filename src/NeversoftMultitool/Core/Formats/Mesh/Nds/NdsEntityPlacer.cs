using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     Places a level's gameplay entities into a composited document — the
///     S-K-A-T-E letters, the trick orbs, the pedestrians and props its
///     <c>.prp</c> names.
///     An entity is its own one-piece model set, so drawing it is one more geometry
///     file moved into place. For Sk8land's pickups and NPCs the game supplies
///     a ground-adjusted origin, a source-Z yaw and a level-selected light rig.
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
        var collision = (document.NativeSource as NdsLevelNativeSource)?.Collision;
        bool isDownhillJam = collision is { Version: 3 } && IsDownhillJamMainGob(container);
        var lights = (collision is { Version: 1 } || isDownhillJam) && NdsSetNames.Hash(levelName) == levelIdA
            ? ReadLights(container, levelName, cancellationToken) : null;
        if (isDownhillJam && lights is { UsesDefaultRig: false })
            lights = null;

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
            var pose = isDownhillJam
                ? NdsPlacedPose.ResolveDownhillJamBarrel(placement.DownhillJamBarrel, collision)
                : NdsPlacedPose.ResolveSk8land(placement.Sk8land, collision);
            var groups = pose is { } authored && lights is not null &&
                lights.TrySelect(authored.X, authored.Y, authored.Z, out var slots)
                ? NdsGxInterpreter.RunLevel(bytes, geometry, new NdsGxPlacedLighting(slots, authored.Basis))
                : NdsGxInterpreter.RunLevel(bytes, geometry);
            var before = document.Meshes.Count;
            NdsGeometryWriter.PopulateNdsGeometry(
                document, geometry, groups, textures.For(entry, groups),
                namePrefix: $"entity_{placement.ModelName}_{placed:D3}_",
                resourceNamePrefix: "entity__");

            // The writer emits in the file's own space; the placement moves it,
            // through the same Z-up to Y-up basis the writer uses for positions.
            var offset = pose?.Offset ?? new Vector3(
                placement.Position.X, placement.Position.Z, -placement.Position.Y);
            for (var m = before; m < document.Meshes.Count; m++)
            {
                foreach (var vertices in document.Meshes[m].Primitives.Select(static primitive => primitive.Vertices))
                {
                    for (var v = 0; v < vertices.Length; v++)
                    {
                        var vertex = vertices[v];
                        vertices[v] = vertex with
                        {
                            Position = (pose?.Rotate(vertex.Position) ?? vertex.Position) + offset,
                            Normal = pose?.Rotate(vertex.Normal) ?? vertex.Normal
                        };
                    }
                }
            }

            placed++;
        }

        return placed;
    }

    private static bool IsDownhillJamMainGob(IArchiveFileSystem container)
    {
        if (container.Type != ArchiveAssetType.Gob || container.Parent is not { Type: ArchiveAssetType.Nds } cartridge ||
            cartridge.FindByPath("vvobj/generated/gob/main.gob") is not { } gob ||
            !string.Equals(container.DisplayPath, $"{cartridge.DisplayPath}::{gob.FullName}", StringComparison.Ordinal) ||
            cartridge.FindByPath("_system/header.bin") is not { } entry)
            return false;

        try
        {
            var header = cartridge.ReadEntry(entry);
            return header.Length > 0x1e && header[0x1e] == 0 &&
                   header.AsSpan(0, 16).SequenceEqual("DOWNHILL JAMAWKE"u8);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return false;
        }
    }

    internal static NdsLevelLights? ReadLights(IArchiveFileSystem container, string setName, CancellationToken token)
    {
        var name = setName + ".lights";
        var crc = GobNames.Hash(@".\" + name);
        ArchiveEntry? source = null;
        foreach (var entry in container.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Crc != crc) continue;
            if (source is not null) return null;
            source = entry;
        }
        if (source is null) return null;
        try
        {
            return NdsLevelLights.TryRead(container.ReadEntry(source), out var lights) ? lights : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return null;
        }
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
