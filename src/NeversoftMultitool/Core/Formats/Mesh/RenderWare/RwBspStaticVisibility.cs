using System.Buffers.Binary;
using System.Numerics;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Media.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Camera submission for the retail static WORLD chain rendered by SLUS-20013 at 0x10D570.</summary>
internal sealed class RwBspStaticVisibility
{
    private readonly Bounds3[] _sectorBounds;

    private RwBspStaticVisibility(Bounds3[] sectorBounds) => _sectorBounds = sectorBounds;

    /// <summary>Number of physical left leaves. The terminal right leaf is an empty sentinel.</summary>
    internal int SectorCount => _sectorBounds.Length;

    /// <summary>Validates the stored child declarations against their actual bounded chunks, in constant space.</summary>
    internal static int CountChainLeaves(ReadOnlySpan<byte> plane)
    {
        var count = 0;
        var cursor = 0;
        while (true)
        {
            if (!RenderWareChunkReader.TryReadChunk(plane, ref cursor, plane.Length, out var structure, out var fields) ||
                structure.Type != RwChunkReader.RW_STRUCT || fields.Length != 24 ||
                BinaryPrimitives.ReadInt64LittleEndian(fields) != 0 ||
                BinaryPrimitives.ReadInt32LittleEndian(fields[8..]) != 1 ||
                BinaryPrimitives.ReadInt64LittleEndian(fields[16..]) != 0 ||
                !RenderWareChunkReader.TryReadChunk(plane, ref cursor, plane.Length, out var left, out _) ||
                left.Type != RwChunkReader.RW_ATOMIC_SECTION ||
                !RenderWareChunkReader.TryReadChunk(plane, ref cursor, plane.Length, out var right, out var next) ||
                cursor != plane.Length)
                return 0;

            count++;
            // Foundry uses X=0, split=0 and zero plane extents. No camera-distance ordering is performed.
            var rightIsWorld = BinaryPrimitives.ReadInt32LittleEndian(fields[12..]);
            if (rightIsWorld == 1 && right.Type == RwChunkReader.RW_ATOMIC_SECTION) return count;
            if (rightIsWorld != 0 || right.Type != RwChunkReader.RW_PLANE_SECTION) return 0;
            // Every right child ends at the same outer boundary; its first nested chunk follows its header.
            cursor -= next.Length;
        }
    }

    internal static RwBspStaticVisibility? TryCreate(RenderWareWorldHeader header, int count, List<RwBspSection> sections)
    {
        if (count == 0 || count != header.PlaneSectorCount || sections.Count - 1 != count ||
            sections.Count != header.AtomicSectorCount || header.LeadingWord != 0 || header.InverseOrigin != Vector3.Zero)
            return null;

        var sentinel = sections[^1];
        if (sentinel.Vertices.Length != 0 || sentinel.Triangles.Length != 0 ||
            sentinel.AuthoredBounds is not { } empty || empty.Minimum != Vector3.Zero || empty.Maximum != Vector3.Zero)
            return null;

        var bounds = new Bounds3[count];
        for (var i = 0; i < sections.Count; i++)
        {
            // Other maps can have LOD families or sector suppression flags that depend on render mode.
            if (sections[i].AuthoredBounds is not { } box || sections[i].RenderInfo is not { LodDistance: 0, Flags: 0 })
                return null;
            if (i < count) bounds[i] = box;
        }
        return new RwBspStaticVisibility(bounds);
    }

    /// <summary>Returns frustum-overlapping sectors in the same FIFO order as the game's camera callback.</summary>
    internal IReadOnlyList<int> VisibleSectors(CameraFrame camera, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(camera);
        return VisibleSectors(camera.ViewProjection, cancellationToken);
    }

    internal IReadOnlyList<int> VisibleSectors(Matrix4x4 viewProjection, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Row-vector Direct3D homogeneous clip volume: -w <= x,y <= w, 0 <= z <= w.
        var m = viewProjection;
        var x = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var y = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var z = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var w = new Vector4(m.M14, m.M24, m.M34, m.M44);
        ReadOnlySpan<Vector4> planes = [w + x, w - x, w + y, w - y, z, w - z];
        var visible = new List<int>();
        for (var i = 0; i < _sectorBounds.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Intersects(_sectorBounds[i], planes)) visible.Add(i);
        }
        return visible;
    }

    private static bool Intersects(Bounds3 box, ReadOnlySpan<Vector4> planes)
    {
        // 0x12AF98 supplies the eight authored corners; 0x10D800 selects the extreme corner for each plane.
        // Strict outside comparison admits boundary contacts and sectors crossing a plane.
        foreach (var p in planes)
        {
            var x = p.X >= 0 ? box.Maximum.X : box.Minimum.X;
            var y = p.Y >= 0 ? box.Maximum.Y : box.Minimum.Y;
            var z = p.Z >= 0 ? box.Maximum.Z : box.Minimum.Z;
            if ((double)p.X * x + (double)p.Y * y + (double)p.Z * z + p.W < 0) return false;
        }
        return true;
    }
}
