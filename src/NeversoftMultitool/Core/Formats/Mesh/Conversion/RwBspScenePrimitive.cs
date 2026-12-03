using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies one original WORLD draw. Vertex identity is the sector vertex index, including at UV seams.</summary>
internal static class RwBspScenePrimitive
{
    internal const int PackedNormalAttribute = 0;
    internal const int SecondaryUvAttribute = 1;

    internal static void ValidateChannels(RwBspDrawBatch batch)
    {
        var sector = batch.Sector;
        var pointCount = sector.Vertices.Length;
        if (sector.Normals?.Length != pointCount || sector.PackedNormals?.Length != pointCount ||
            sector.Colors?.Length != pointCount || sector.UVs?.Length != pointCount || sector.SecondaryUVs?.Length != pointCount)
            throw new InvalidDataException($"Sector {batch.SectorIndex} lacks its packed normals, prelight colors, or two UV sets.");
        if (sector.UVs.Any(static uv => !float.IsFinite(uv.X) || !float.IsFinite(uv.Y)))
            throw new InvalidDataException($"Sector {batch.SectorIndex} has nonfinite primary texture coordinates.");
    }

    internal static ScenePrimitive Create(RwBspDrawBatch batch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateChannels(batch);
        var sector = batch.Sector;
        var pointCount = sector.Vertices.Length;
        var corners = batch.TriangleCorners.Span;
        var indices = new int[corners.Length];
        var localIndices = new Dictionary<int, int>();
        var points = new List<int>();
        for (var i = 0; i < corners.Length; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            var point = batch.GetVertexIndex(i);
            if (!localIndices.TryGetValue(point, out var local))
            {
                local = points.Count;
                localIndices.Add(point, local);
                points.Add(point);
            }
            indices[i] = local;
        }

        var vertices = new SceneVertex[points.Count];
        var uv1 = new Vector2[points.Count];
        var finiteSecondaryUvs = true;
        var uvBytes = new byte[checked(points.Count * 8)];
        var normalBytes = new byte[checked(points.Count * 4)];
        for (var i = 0; i < points.Count; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            var point = points[i];
            var color = sector.Colors![point];
            vertices[i] = new SceneVertex(sector.Vertices[point], sector.Normals![point],
                new Vector4(color.R, color.G, color.B, color.A) / 255f, sector.UVs![point]);
            uv1[i] = sector.SecondaryUVs![point];
            finiteSecondaryUvs &= float.IsFinite(uv1[i].X) && float.IsFinite(uv1[i].Y);
            BinaryPrimitives.WriteUInt32LittleEndian(uvBytes.AsSpan(i * 8), BitConverter.SingleToUInt32Bits(uv1[i].X));
            BinaryPrimitives.WriteUInt32LittleEndian(uvBytes.AsSpan(i * 8 + 4), BitConverter.SingleToUInt32Bits(uv1[i].Y));
            var normal = sector.PackedNormals![point];
            normalBytes[i * 4] = unchecked((byte)normal.X);
            normalBytes[i * 4 + 1] = unchecked((byte)normal.Y);
            normalBytes[i * 4 + 2] = unchecked((byte)normal.Z);
            normalBytes[i * 4 + 3] = normal.FourthLane;
        }

        return new ScenePrimitive($"sector_{batch.SectorIndex}_batch_{batch.BatchIndex}", vertices, indices,
            batch.Source.MaterialIndex, SceneColorEncoding.UnsignedByteNormalized,
            additionalTextureCoordinates: finiteSecondaryUvs ? [new SceneTextureCoordinates(uv1, token)] : null)
        {
            PointIndices = new ScenePointIndices(pointCount, points, sourceDomainId: $"sector_{batch.SectorIndex}"),
            Attributes =
            [
                new SceneAttributeStream("packed-normal", "neversoft.world.packed-normal", SceneAttributeDomain.Vertex,
                    SceneAttributeComponentType.UInt8, 4, points.Count, normalBytes),
                // Some UV0-only sectors leave arbitrary IEEE-754 words in the second UV stream.
                new SceneAttributeStream("secondary-uv-bits", "neversoft.world.uv1", SceneAttributeDomain.Vertex,
                    SceneAttributeComponentType.UInt32, 2, points.Count, uvBytes)
            ]
        };
    }
}
