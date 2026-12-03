using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>One rigid startup atomic in its original vertex space, with its BinMesh strip expanded in kick order.</summary>
internal sealed record RwBspStartupDraw(Thps3Ps2ParkProp Prop, RwGeometry Geometry, Matrix4x4 LocalToWorld,
    ReadOnlyMemory<int> TriangleIndices, RwMaterial Material, RwNeversoftMaterialPass Slot, RwPs2NativeTexture Raster,
    RwBspStartupLightSelection? Lights)
{
    /// <summary>Returns the selected clumps in QB node order. Submission order and lighting belong to the rigid pipeline.</summary>
    internal static IReadOnlyList<RwBspStartupDraw> Prepare(RenderWareBspNativeSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (source.StartupProps.Count == 0)
        {
            return [];
        }

        var (textures, reason) = source.TextureDictionary?.Decode(token) ??
            throw new InvalidDataException("Missing original Foundry startup-prop texture dictionary.");
        if (reason is not null)
        {
            throw new InvalidDataException(reason);
        }

        var rasters = textures.ToLookup(texture => texture.Name, StringComparer.OrdinalIgnoreCase);
        var keys = new HashSet<uint>();
        var draws = new RwBspStartupDraw[source.StartupProps.Count];
        for (var i = 0; i < draws.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var prop = source.StartupProps[i];
            if (!keys.Add(prop.NameChecksum) || prop.NameChecksum != Key.HashLower(prop.Name) ||
                prop.Clump.FreshPs2Metadata?.CatalogKey != prop.NameChecksum)
            {
                throw new InvalidDataException($"Ambiguous Foundry startup clump identity for '{prop.Name}'.");
            }

            draws[i] = ReadAtomic(prop, rasters, SelectLights(source.StartupLighting, prop.IgnoredLights), token);
        }

        return Array.AsReadOnly(draws);
    }

    private static RwBspStartupDraw ReadAtomic(Thps3Ps2ParkProp prop, ILookup<string, RwPs2NativeTexture> rasters,
        RwBspStartupLightSelection? lights, CancellationToken token)
    {
        var clump = prop.Clump;
        if (clump.SourceLibraryId != 0x310 || clump.NativePreviewUnsupportedReason is not null ||
            clump.FreshPs2Metadata is not { HasInactiveFrameCatalog: false } ||
            clump.Frames is not [{ ParentIndex: -1 } frame] ||
            clump.Atomics is not [{ FrameIndex: 0, GeometryIndex: 0, Flags: 5, SkinData: null }] ||
            clump.Geometries is not [{ Flags: 0x7D, SourceMorphTargetCount: 1 } geometry])
        {
            throw new InvalidDataException($"Unsupported Foundry startup atomic in '{prop.Name}'.");
        }

        var count = geometry.Vertices.Length;
        if (count == 0 || geometry.Normals?.Length != count || geometry.Colors?.Length != count ||
            geometry.UVs?.Length != count || geometry.Materials is not [var material] ||
            geometry.SourceBinMesh is not { Flags: 1, Meshes: [{ MaterialIndex: 0 }] } ||
            geometry.NeversoftGeometry is not { IncomingMask: 0, TriangleMasks.IsEmpty: true, BoneHashes.IsEmpty: true })
        {
            throw new InvalidDataException($"Incomplete rigid geometry or unsupported BinMesh in '{prop.Name}'.");
        }

        // Some barrel faces have opposite winding in the editable triangle list. Match the occurrences
        // by material and vertex identity, then keep the orientation of the serialized draw strip.
        if (!RwBinMeshTopology.TryMap(geometry, out var corners, out var why, true, token) || corners[0].Length == 0)
        {
            throw new InvalidDataException($"Invalid startup strip in '{prop.Name}': {why}");
        }
        var indices = corners[0];
        for (var i = 0; i < indices.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var corner = indices[i];
            var triangle = geometry.Triangles[corner / 3];
            indices[i] = (corner % 3) switch { 0 => triangle.V0, 1 => triangle.V1, _ => triangle.V2 };
        }

        if (material.NeversoftMaterial is not { PassHeader0: 1, PassHeader1: 1,
                Slot0: { Texture: { Flags0: 0, Flags1: 0, AnimationFlags: 0 } texture } slot,
                Slot1: { Texture: null, GsAlpha: 0 } } ||
            string.IsNullOrEmpty(texture.Name) || !string.IsNullOrEmpty(texture.MaskName) ||
            !string.IsNullOrEmpty(material.MaskName) || !string.Equals(texture.Name, material.TextureName, StringComparison.Ordinal) ||
            texture.Sampler != material.TextureSampler || texture.Plugin != material.NeversoftTexture)
        {
            throw new InvalidDataException($"Unresolved slot-zero texture on Foundry startup prop '{prop.Name}'.");
        }
        var matches = rasters[texture.Name].Take(2).ToArray();
        if (matches is not [var raster] || !string.Equals(raster.Name, texture.Name, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Missing or ambiguous original Foundry prop raster '{texture.Name}'.");
        }

        return new RwBspStartupDraw(prop, geometry, frame.LocalTransform * prop.Placement, indices, material, slot, raster, lights);
    }

    private static RwBspStartupLightSelection? SelectLights(Thps3Ps2ParkLighting? setup, IReadOnlyList<int>? ignored)
    {
        if (setup is null || ignored is null)
        {
            return null;
        }

        var mask = 0;
        for (var slot = 0; slot < setup.Directions.Count; slot++)
        {
            if (setup.Directions[slot].Active)
            {
                mask |= 1 << slot;
            }
        }

        // The retail clump wrapper resets each slot from the setup mask minus the prop's list.
        // The separate ambient wrapper is controlled by the -1 entry.
        var ambientEnabled = true;
        foreach (var slot in ignored)
        {
            if (slot == -1)
            {
                ambientEnabled = false;
            }
            else if (slot >= 0 && slot < setup.Directions.Count)
            {
                mask &= ~(1 << slot);
            }
            else
            {
                return null;
            }
        }

        return new RwBspStartupLightSelection(setup, mask, ambientEnabled);
    }
}

/// <summary>The authored global light setup and the selection applied for one rigid atomic.</summary>
internal readonly record struct RwBspStartupLightSelection(Thps3Ps2ParkLighting Setup, int DirectionalMask, bool AmbientEnabled);
