using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class RigidUvLayout
{
    internal static VertexBuilder<VertexPositionNormal, TMaterial, VertexEmpty> MakeVertex<TMaterial>(
        ModelPrimitive primitive, int index) where TMaterial : struct, IVertexMaterial
    {
        var vertex = primitive.Vertices[index];
        return new(new VertexPositionNormal(vertex.Position, vertex.Normal), MakeMaterial<TMaterial>(primitive, index));
    }

    internal static TMaterial MakeMaterial<TMaterial>(ModelPrimitive primitive, int index)
        where TMaterial : struct, IVertexMaterial
    {
        var vertex = primitive.Vertices[index];
        TMaterial material = default;
        material.SetColor(0, vertex.Color);
        material.SetTexCoord(0, vertex.TexCoord);
        if (material.MaxTextCoords > 1)
            material.SetTexCoord(1, primitive.SecondaryTexCoords![index]);
        return material;
    }

    internal static IEnumerable<ModelMesh> GetRuns(ModelMesh mesh)
    {
        for (var start = 0; start < mesh.Primitives.Count;)
        {
            var hasSecond = mesh.Primitives[start].SecondaryTexCoords is not null;
            var end = start + 1;
            while (end < mesh.Primitives.Count && (mesh.Primitives[end].SecondaryTexCoords is not null) == hasSecond)
                end++;

            if (start == 0 && end == mesh.Primitives.Count)
            {
                yield return mesh;
                yield break;
            }
            var run = new ModelMesh { Name = mesh.Name };
            run.NativeMetadata.AddRange(mesh.NativeMetadata);
            run.Primitives.AddRange(mesh.Primitives.GetRange(start, end - start));
            yield return run;
            start = end;
        }
    }
}
