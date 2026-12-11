// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Collision;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Composes the Havok child of an exact Project 8 or Proving Ground scene occurrence.</summary>
internal static class ConsoleHavokLevelCollision
{
    private const uint HavokLevelType = 0x8A20E0F8;

    internal static bool IsCandidate(AssetSource source) =>
        source is ArchiveAssetSource xen && (IsP8XenCandidate(xen) || IsProvingGroundXenCandidate(xen)) ||
        source is FileSystemAssetSource expanded && P8XenParkSource.FindExpandedPackage(expanded.FileSystemPath) is { } package &&
        IsXenCollisionPackage(package) ||
        source.EntryName.EndsWith(".mdl.ps3", StringComparison.OrdinalIgnoreCase) && (source switch
        {
            ArchiveAssetSource archive => P8Ps3ParkSource.TryGetPark(archive.Backend.ArchivePath, out _, out _),
            FileSystemAssetSource file => P8Ps3ParkSource.FindPrimaryPackage(file.FileSystemPath) is not null,
            _ => false
        }) || IsProvingGroundPs3Candidate(source);

    internal static bool HasSupportedCompanion(AssetSource source, CancellationToken token) => Read(source, token) is not null;

    internal static bool TryPopulate(ModelDocument document, AssetSource source, float scale, CancellationToken token)
    {
        var overrides = (document.NativeSource as XbxSceneNativeSource)?.TrainingCollisionOverrides;
        if (Read(source, token, overrides is { Count: > 0 } ? overrides : null) is not { } collision)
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

    private static (string Name, HavokCollisionFile.Surface[] Surfaces)? Read(AssetSource source, CancellationToken token,
        IReadOnlyDictionary<uint, Matrix4x4?>? trainingOverrides = null)
    {
        try
        {
            if (source is ArchiveAssetSource xen)
            {
                if (IsP8XenCandidate(xen))
                {
                    return P8XenParkSource.IsMain(xen, token) ? ReadCompanion(xen, token) : null;
                }
                if (IsProvingGroundXenCandidate(xen))
                {
                    return ReferenceEquals(ProvingGroundXenParkSource.FindMain(xen.Backend, token)?.Entry, xen.Entry)
                        ? ReadCompanion(xen, token) : null;
                }
            }
            if (IsProvingGroundPs3Candidate(source))
            {
                using var provingGround = ProvingGroundPs3ParkSource.TryOpen(source, token);
                return provingGround is null ? null : ReadCompanion(provingGround.OriginalMain, token);
            }
            if (source is FileSystemAssetSource file && P8XenParkSource.FindExpandedPackage(file.FileSystemPath) is { } package &&
                IsXenCollisionPackage(package))
            {
                var original = P8XenParkSource.TryOpenExpanded(file, token);
                using var owner = original?.Backend.FileSystem;
                return original is null ? null : ReadCompanion(original, token);
            }
            using var park = P8Ps3ParkSource.TryOpen(source, token);
            return park is null ? null : ReadCompanion(park.OriginalMain, token, trainingOverrides);
        }
        catch (Exception error) when (CollisionOverlayResolver.IsOptionalCollisionFailure(error)
                                      && ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            return null;
        }
    }

    private static bool IsP8XenCandidate(ArchiveAssetSource source) =>
        source.EntryName.EndsWith(".mdl.xen", StringComparison.OrdinalIgnoreCase) &&
        IsXenCollisionPackage(source.Backend.ArchivePath);

    private static bool IsProvingGroundXenCandidate(ArchiveAssetSource source) =>
        source.EntryName.EndsWith(".scn.xen", StringComparison.OrdinalIgnoreCase) &&
        ProvingGroundXenParkSource.IsPackage(source.Backend.ArchivePath);

    private static bool IsProvingGroundPs3Candidate(AssetSource source) =>
        source.EntryName.EndsWith(".scn.ps3", StringComparison.OrdinalIgnoreCase) && (source switch
        {
            ArchiveAssetSource archive => ProvingGroundPs3ParkSource.TryGetRegion(archive.Backend.ArchivePath, out _, out _),
            FileSystemAssetSource file => ProvingGroundPs3ParkSource.FindPackages(file.FileSystemPath).Count > 0,
            _ => false
        });

    private static bool IsXenCollisionPackage(string path) => Path.GetFileName(path).ToLowerInvariant() is
            "z_skateshop.pak.xen" or "z_cretepark.pak.xen" or "z_citypark.pak.xen" or "z_ghetto.pak.xen";

    private static (string Name, HavokCollisionFile.Surface[] Surfaces)? ReadCompanion(
        ArchiveAssetSource original, CancellationToken token,
        IReadOnlyDictionary<uint, Matrix4x4?>? trainingOverrides = null)
    {
        var owner = original.Entry;
        var candidates = original.Backend.Entries.Where(entry =>
            entry.PakTypeHash == HavokLevelType && entry.PakParentChecksum == owner.PakFullNameChecksum &&
            entry.PakAssetChecksum == owner.PakAssetChecksum && entry.PakNameChecksum == owner.PakNameChecksum)
            .Take(2).ToArray();
        if (candidates is not [{ PakFlags: 0, InCompanion: false, Size: > 0 } entry])
        {
            return null;
        }
        if (trainingOverrides is not null && entry.PakFullNameChecksum != 0xE0C6BA7A)
        {
            return null;
        }
        var companion = new ArchiveAssetSource(original.Backend, entry);
        return (companion.EntryName, HavokCollisionFile.Read(companion, token, trainingOverrides));
    }
}
