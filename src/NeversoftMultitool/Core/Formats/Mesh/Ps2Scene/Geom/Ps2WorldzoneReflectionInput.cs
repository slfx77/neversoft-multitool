using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Physical signed V3_16 upload belonging to one fully identified slot-62 draw.</summary>
internal readonly record struct Ps2GeomReflectionLane(int Offset, int Count);

/// <summary>Original camera-independent inputs for the ordinary static THAW PS2 environment-map program.</summary>
internal sealed record Ps2WorldzoneReflectionInput(ReadOnlyMemory<Vector3> Normals, short UScale, short VScale)
{
    /// <summary>Original floating point leaf centre, before the retail position-row conversion.</summary>
    internal Vector3 Center { get; init; }

    /// <summary>The same mirror at another place.</summary>
    /// <param name="place">A rotation and a position.</param>
    internal Ps2WorldzoneReflectionInput Moved(Matrix4x4 place)
    {
        var normals = Normals.ToArray();
        for (var index = 0; index < normals.Length; index++)
        {
            normals[index] = Vector3.TransformNormal(normals[index], place);
        }

        return this with { Normals = normals, Center = Vector3.Transform(Center, place) };
    }

    internal static Ps2WorldzoneReflectionInput? Read(byte[] data, int nodeOffset, Ps2GeomReflectionLane? lane, int vertexCount)
    {
        if (lane is not { } source || source.Count != vertexCount || source.Count is < 3 or > 255 ||
            source.Offset < 0 || source.Offset > data.Length - source.Count * 6 ||
            nodeOffset < 0 || nodeOffset > data.Length - 0x50)
        {
            return null;
        }

        var node = data.AsSpan(nodeOffset, 0x50);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(node[0x1C..]);
        // The retail leaf path uses flag 0x08000000 to dispatch an alternate VU program.
        if ((flags & 0x08004002u) != 0x4002u)
        {
            return null;
        }

        var center = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(node),
            BinaryPrimitives.ReadSingleLittleEndian(node[4..]), BinaryPrimitives.ReadSingleLittleEndian(node[8..]));
        if (!float.IsFinite(center.X) || !float.IsFinite(center.Y) || !float.IsFinite(center.Z))
        {
            return null;
        }

        var normals = new Vector3[source.Count];
        for (var index = 0; index < normals.Length; index++)
        {
            var vertex = data.AsSpan(source.Offset + index * 6, 6);
            normals[index] = new Vector3(BinaryPrimitives.ReadInt16LittleEndian(vertex),
                BinaryPrimitives.ReadInt16LittleEndian(vertex[2..]),
                BinaryPrimitives.ReadInt16LittleEndian(vertex[4..])) / 32768f;
        }

        // Retail EE 0x1D1358 loads both signed halves of this leaf's packed reflection scale.
        return new Ps2WorldzoneReflectionInput(normals, BinaryPrimitives.ReadInt16LittleEndian(node[0x34..]),
            BinaryPrimitives.ReadInt16LittleEndian(node[0x36..])) { Center = center };
    }
}
