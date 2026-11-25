using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class GltfSkinnedTriangles
{
    internal static int Add<TMaterial>(GltfSkinnedMeshBuilder<TMaterial> mesh,
        PrimitiveBuilder<MaterialBuilder, VertexPositionNormal, TMaterial, VertexJoints4> target,
        ModelPrimitive primitive, Func<ModelPrimitive, int, TMaterial> makeMaterial)
        where TMaterial : struct, IVertexMaterial
    {
        if (primitive.SecondaryTexCoords is { } uvs && uvs.Length != primitive.Vertices.Length)
        {
            throw new InvalidDataException($"Mesh primitive '{primitive.Name}' has an incomplete second UV set.");
        }

        var influences = primitive.Skin!.Influences;
        var vertexCount = (uint)primitive.Vertices.Length;
        var triangles = 0;
        for (var i = 0; i < primitive.Indices.Length; i += 3)
        {
            var a = primitive.Indices[i];
            var b = primitive.Indices[i + 1];
            var c = primitive.Indices[i + 2];
            if ((uint)a >= vertexCount || (uint)b >= vertexCount || (uint)c >= vertexCount)
            {
                continue;
            }

            if (mesh.AddSkinnedTriangle(target, Vertex(a), Vertex(b), Vertex(c)))
            {
                triangles++;
            }
        }
        return triangles;

        VertexBuilder<VertexPositionNormal, TMaterial, VertexJoints4> Vertex(int index)
        {
            var vertex = primitive.Vertices[index];
            var weights = influences[index];
            var joints = new VertexJoints4((weights.Joint0, weights.Weight0), (weights.Joint1, weights.Weight1),
                (weights.Joint2, weights.Weight2), (weights.Joint3, weights.Weight3));
            return new(new VertexPositionNormal(vertex.Position, vertex.Normal), makeMaterial(primitive, index), joints);
        }
    }
}
