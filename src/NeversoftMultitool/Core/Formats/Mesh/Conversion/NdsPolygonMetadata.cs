// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies the material word and display-list polygon identities for native DS level drawing.</summary>
internal static class NdsPolygonMetadata
{
    internal const string PolygonAttrProperty = "nmt.nds.polygonAttr";
    internal const string DisplayListProperty = "nmt.nds.displayList";
    internal const string OrdinalSemantic = "nmt.nds.polygonOrdinal";

    internal static string MaterialExtras(NdsLevelSurface surface)
    {
        var metadata = new JsonObject { [PolygonAttrProperty] = surface.Material.PolygonAttr };
        if (surface.DisplayListIndex is { } index)
        {
            metadata[DisplayListProperty] = index;
        }
        return SceneJson.Serialize(metadata);
    }

    internal static IReadOnlyList<SceneAttributeStream> VertexOrdinals(ModelPrimitive primitive, CancellationToken token)
    {
        if (primitive.NdsPolygonOrdinals is not { } polygons)
        {
            return [];
        }
        var indices = primitive.Indices;
        if (indices.Length != primitive.Vertices.Length || indices.Length != polygons.Length * 3)
        {
            throw new InvalidDataException("Nintendo DS polygon ordinals require the original triangle-corner vertices.");
        }

        var data = new byte[checked(indices.Length * sizeof(uint))];
        for (var i = 0; i < indices.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            if (indices[i] != i)
            {
                throw new InvalidDataException("Nintendo DS polygon ordinals cannot be attached to regrouped vertices.");
            }
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * sizeof(uint)), polygons[i / 3]);
        }
        return [new SceneAttributeStream("GX polygon ordinal", OrdinalSemantic, SceneAttributeDomain.Vertex,
            SceneAttributeComponentType.UInt32, 1, indices.Length, data)];
    }
}
