// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Collision;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Composes the collision child of an exact Project 8 PS3 scene occurrence.</summary>
internal static class P8Ps3HavokLevelCollision
{
    private const uint HavokLevelType = 0x8A20E0F8;

    internal static bool IsCandidate(AssetSource source) =>
        source.EntryName.EndsWith(".mdl.ps3", StringComparison.OrdinalIgnoreCase) && (source switch
        {
            ArchiveAssetSource archive => P8Ps3ParkSource.TryGetPark(archive.Backend.ArchivePath, out _, out _),
            FileSystemAssetSource file => P8Ps3ParkSource.FindPrimaryPackage(file.FileSystemPath) is not null,
            _ => false
        });

    internal static bool HasSupportedCompanion(AssetSource source, CancellationToken token) => Read(source, token) is not null;

    internal static bool TryPopulate(ModelDocument document, AssetSource source, float scale, CancellationToken token)
    {
        if (Read(source, token) is not { } collision)
        {
            return false;
        }

        const string name = CollisionGeometryWriter.OverlayName;
        var vertices = new List<ModelVertex>();
        var indices = new List<int>();
        foreach (var surface in collision.Surfaces)
        {
            var offset = vertices.Count;
            foreach (var position in surface.Vertices)
            {
                token.ThrowIfCancellationRequested();
                vertices.Add(new ModelVertex(position * scale, Vector3.UnitY, Vector4.One, Vector2.Zero));
            }
            foreach (var index in surface.Indices)
            {
                indices.Add(offset + index);
            }
        }

        var mesh = new ModelMesh { Name = name };
        if (ModelDocumentGeometryAdapter.AddPrimitive(mesh, name, document.Materials.Count, vertices, indices) is null)
        {
            return false;
        }
        token.ThrowIfCancellationRequested();
        document.Materials.Add(new RenderMaterial
        {
            Name = name,
            BaseColor = CollisionGeometryWriter.OverlayColor,
            AlphaMode = ModelAlphaMode.Blend,
            DoubleSided = true,
            Unlit = true
        });
        ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh);
        document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(collision.Name, collision.Surfaces.Length, indices.Count / 3)
        {
            HavokSpheres = collision.Surfaces.Select(static surface => surface.Sphere).OfType<HavokCollisionSphere>().ToArray(),
            HavokCapsules = collision.Surfaces.Select(static surface => surface.Capsule)
                .OfType<HavokCollisionCapsule>().ToArray(),
            HavokShapeScale = scale
        });
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        return true;
    }

    internal static bool IsOverlay(ModelDocument document, ModelPrimitive primitive, RenderMaterial material) =>
        primitive.Name == CollisionGeometryWriter.OverlayName && material.Name == CollisionGeometryWriter.OverlayName &&
        material is { TextureIndex: null, AlphaMode: ModelAlphaMode.Blend, DoubleSided: true, Unlit: true } &&
        material.BaseColor == CollisionGeometryWriter.OverlayColor && material.NativeMetadata.Count == 0 &&
        document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>().ToArray() is [var overlay] &&
        overlay.TriangleCount == primitive.TriangleCount;

    private static (string Name, HavokCollisionFile.Surface[] Surfaces)? Read(AssetSource source, CancellationToken token)
    {
        try
        {
            using var park = P8Ps3ParkSource.TryOpen(source, token);
            if (park is null)
            {
                return null;
            }
            var original = park.OriginalMain;
            var owner = original.Entry;
            var candidates = original.Backend.Entries.Where(entry =>
                entry.PakTypeHash == HavokLevelType && entry.PakParentChecksum == owner.PakFullNameChecksum &&
                entry.PakAssetChecksum == owner.PakAssetChecksum && entry.PakNameChecksum == owner.PakNameChecksum)
                .Take(2).ToArray();
            if (candidates is not [{ PakFlags: 0, InCompanion: false, Size: > 0 } entry])
            {
                return null;
            }
            var companion = new ArchiveAssetSource(original.Backend, entry);
            return (companion.EntryName, HavokCollisionFile.Read(companion, token));
        }
        catch (Exception error) when (CollisionOverlayResolver.IsOptionalCollisionFailure(error)
                                      && ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            return null;
        }
    }
}
