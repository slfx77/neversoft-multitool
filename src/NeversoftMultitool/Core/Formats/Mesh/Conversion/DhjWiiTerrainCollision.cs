// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Collision;
using ConsoleScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Joins a Wii zone's exact COL and GX members for authored static terrain collision.</summary>
internal static class DhjWiiTerrainCollision
{
    internal static void Append(ModelDocument document, ArchiveAssetSource source, ConsoleScene scene, string zone,
        IReadOnlySet<uint> terrain, IReadOnlySet<uint> levelObjects, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var collisionType = Key.HashLower(".col");
        var logicalName = $"worlds\\worldzones\\{zone}\\{zone}.col";
        var asset = Key.HashLower(logicalName);
        var matches = source.Backend.Entries
            .Where(entry => entry.PakAssetChecksum == asset)
            .Take(2).ToArray();
        if (matches is not [var member] || member.PakTypeHash != collisionType || member.InCompanion
            || member.PakParentChecksum != source.Entry.PakAssetChecksum)
        {
            throw new InvalidDataException($"Missing or ambiguous Wii zone collision member '{logicalName}'.");
        }

        var collision = NgcColFile.Parse(source.Backend.ReadEntryBytes(member));
        var positions = scene.NgcPositionPools?.StaticPositions
            ?? throw new InvalidDataException($"Wii zone '{zone}' has no global GX position pool.");
        var (objects, triangles) = CheckTerrain(collision, positions, zone, terrain, levelObjects, token);
        if (triangles == 0)
        {
            return;
        }

        // The retail initializer at 8003931C assigns Scene.EngineScene.PositionPool to each COL object.
        // The file's declared vertex count sums per-object references and can exceed the actual GX pool.
        var binding = new NgcCollisionPositionBinding(NgcCollisionPositionPoolKind.StaticScene, positions, triangles);
        var added = NgcCollisionGeometryWriter.Populate(document, collision, binding,
            asOverlay: true, includedObjects: terrain);
        document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(logicalName, objects, added));
        document.NativeMetadata.Add(new NgcCollisionRenderMetadata(logicalName, binding.PoolKind.ToString(), objects, added));
    }

    private static (int Objects, int Triangles) CheckTerrain(NgcColScene collision, Vector3[] positions, string zone,
        IReadOnlySet<uint> terrain, IReadOnlySet<uint> levelObjects, CancellationToken token)
    {
        var objects = 0;
        var triangles = 0;
        foreach (var obj in collision.Objects)
        {
            token.ThrowIfCancellationRequested();
            if (obj.Faces.Length == 0 || levelObjects.Contains(obj.Checksum))
            {
                continue;
            }
            if (!terrain.Contains(obj.Checksum))
            {
                throw new InvalidDataException($"Wii zone '{zone}' cannot classify collision object {obj.Checksum:X8}.");
            }
            objects++;
            foreach (var face in obj.Faces)
            {
                if (!TryReadPosition(face.V0, positions, obj, collision, out var a)
                    || !TryReadPosition(face.V1, positions, obj, collision, out var b)
                    || !TryReadPosition(face.V2, positions, obj, collision, out var c))
                {
                    throw new InvalidDataException(
                        $"Wii zone '{zone}' collision object {obj.Checksum:X8} does not match its original GX positions.");
                }
                if (!ModelDocumentGeometryAdapter.IsDegenerate(a, b, c))
                {
                    triangles++;
                }
            }
        }
        return (objects, triangles);
    }

    private static bool TryReadPosition(int index, Vector3[] positions, NgcColObject obj, NgcColScene collision,
        out Vector3 position)
    {
        position = default;
        if ((uint)index >= (uint)positions.Length)
        {
            return false;
        }
        position = positions[index];
        return NgcCollisionBindingResolver.IsInsideAuthoredBounds(position, obj.BBoxMin, obj.BBoxMax)
            && NgcCollisionBindingResolver.IsInsideAuthoredBounds(position, collision.SceneBoundsMin, collision.SceneBoundsMax);
    }
}
