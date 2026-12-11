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
            var layout = Layout(mesh.Primitives[start]);
            var end = start + 1;
            while (end < mesh.Primitives.Count && Layout(mesh.Primitives[end]) == layout)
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

    private static (int UvCount, bool HasWiiBasis) Layout(ModelPrimitive primitive) =>
        (primitive.WiiFourLayerUvs is not null ? 4 : primitive.SecondaryTexCoords is not null ? 2 : 1,
            primitive.WiiGxBasis is not null);
}
