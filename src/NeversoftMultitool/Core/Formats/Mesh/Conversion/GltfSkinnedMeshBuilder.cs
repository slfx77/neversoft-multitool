using System.Collections;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Retains triangles whose coincident local positions can separate under skinning.
///     SharpGLTF's triangle builder rejects equal positions without considering weights.
///     Its point builder provides the same vertex preprocessing and full-vertex deduplication.
///     One ordered triangle list per material retains interleaved ordinary/coincident faces;
///     the reader below exposes only triangles, never temporary point topology.
/// </summary>
internal sealed class GltfSkinnedMeshBuilder<TMaterial>(string name) :
    MeshBuilder<VertexPositionNormal, TMaterial, VertexJoints4>(name), IMeshBuilder<MaterialBuilder>
    where TMaterial : struct, IVertexMaterial
{
    private readonly Dictionary<
        PrimitiveBuilder<MaterialBuilder, VertexPositionNormal, TMaterial, VertexJoints4>,
        List<(int A, int B, int C)>> _skinnedTriangles = [];

    private IPrimitiveReader<MaterialBuilder>[] _primitiveReaders = [];

    IReadOnlyCollection<IPrimitiveReader<MaterialBuilder>> IMeshBuilder<MaterialBuilder>.Primitives =>
        _primitiveReaders;

    bool IMeshBuilder<MaterialBuilder>.IsEmpty => _primitiveReaders.Length == 0;

    // This is an export-only view. Callers must append complete skinned triangles,
    // not mutate the underlying point topology through the general builder API.
    IPrimitiveBuilder IMeshBuilder<MaterialBuilder>.UsePrimitive(MaterialBuilder material, int primitiveVertexCount)
    {
        throw new NotSupportedException("Use AddSkinnedTriangle to preserve skin-aware triangle topology.");
    }

    IMorphTargetBuilder IMeshBuilder<MaterialBuilder>.UseMorphTarget(int index)
    {
        throw new NotSupportedException("This skinned export adapter does not support morph targets.");
    }

    IMeshBuilder<MaterialBuilder> IMeshBuilder<MaterialBuilder>.Clone(
        Func<MaterialBuilder, MaterialBuilder> materialCloneCallback)
    {
        // These are already-preprocessed vertices. Do not normalize or quantize them again.
        var clone = new GltfSkinnedMeshBuilder<TMaterial>(Name)
        {
            Extras = Extras?.DeepClone(),
            VertexPreprocessor = null
        };
        foreach (var source in _primitiveReaders)
        {
            var material = materialCloneCallback is null ? source.Material : materialCloneCallback(source.Material);
            if (material is null)
            {
                continue;
            }

            var target = clone.UsePrimitive(material);
            foreach (var (a, b, c) in source.Triangles)
            {
                clone.AddSkinnedTriangle(target,
                    (VertexBuilder<VertexPositionNormal, TMaterial, VertexJoints4>)source.Vertices[a],
                    (VertexBuilder<VertexPositionNormal, TMaterial, VertexJoints4>)source.Vertices[b],
                    (VertexBuilder<VertexPositionNormal, TMaterial, VertexJoints4>)source.Vertices[c]);
            }
        }

        clone.VertexPreprocessor = VertexPreprocessor;
        return clone;
    }

    internal PrimitiveBuilder<MaterialBuilder, VertexPositionNormal, TMaterial, VertexJoints4> UsePrimitive(
        MaterialBuilder material)
    {
        return base.UsePrimitive(material, 1);
    }

    internal bool AddSkinnedTriangle(
        PrimitiveBuilder<MaterialBuilder, VertexPositionNormal, TMaterial, VertexJoints4> primitive,
        VertexBuilder<VertexPositionNormal, TMaterial, VertexJoints4> a,
        VertexBuilder<VertexPositionNormal, TMaterial, VertexJoints4> b,
        VertexBuilder<VertexPositionNormal, TMaterial, VertexJoints4> c)
    {
        if (!ReferenceEquals(primitive.Mesh, this) || primitive.VerticesPerPrimitive != 1)
        {
            throw new ArgumentException("The vertex store must belong to this skinned mesh.", nameof(primitive));
        }

        // Match the stock triangle builder: preprocess every corner before any
        // vertex insertion or degeneracy check, including its rejection/throw order.
        var preprocessor = VertexPreprocessor;
        if (preprocessor != null &&
            (!preprocessor.PreprocessVertex(ref a) ||
             !preprocessor.PreprocessVertex(ref b) ||
             !preprocessor.PreprocessVertex(ref c)))
        {
            return false;
        }

        // Equal positions with equal influences can never separate in any pose.
        // Different normals, UVs or colours alone do not make such an edge drawable.
        if (!CanSeparate(a, b) || !CanSeparate(b, c) || !CanSeparate(c, a))
        {
            return false;
        }

        int ia, ib, ic;
        // AddPoint must not preprocess these already-canonical vertices twice.
        // Like MeshBuilder itself, this private export builder is not thread-safe.
        VertexPreprocessor = null;
        try
        {
            ia = primitive.AddPoint(a);
            ib = primitive.AddPoint(b);
            ic = primitive.AddPoint(c);
        }
        finally
        {
            VertexPreprocessor = preprocessor;
        }

        if (!_skinnedTriangles.TryGetValue(primitive, out var triangles))
        {
            triangles = [];
            _skinnedTriangles.Add(primitive, triangles);
            _primitiveReaders = ReadPrimitives().ToArray();
        }

        triangles.Add((ia, ib, ic));
        return true;
    }

    private static bool CanSeparate(
        VertexBuilder<VertexPositionNormal, TMaterial, VertexJoints4> a,
        VertexBuilder<VertexPositionNormal, TMaterial, VertexJoints4> b)
    {
        return a.Geometry.Position != b.Geometry.Position || !a.Skinning.Equals(b.Skinning);
    }

    private IEnumerable<IPrimitiveReader<MaterialBuilder>> ReadPrimitives()
    {
        foreach (var primitive in Primitives)
        {
            if (_skinnedTriangles.TryGetValue(primitive, out var triangles))
            {
                yield return new SkinnedTriangleReader(primitive, triangles);
            }
        }
    }

    private sealed class SkinnedTriangleReader(
        IPrimitiveReader<MaterialBuilder> vertices,
        IReadOnlyList<(int A, int B, int C)> triangles) : IPrimitiveReader<MaterialBuilder>
    {
        public Type VertexType => vertices.VertexType;
        public MaterialBuilder Material => vertices.Material;
        public int VerticesPerPrimitive => 3;
        public IReadOnlyList<IVertexBuilder> Vertices => vertices.Vertices;
        public IReadOnlyList<IPrimitiveMorphTargetReader> MorphTargets => vertices.MorphTargets;
        public IReadOnlyList<int> Points => [];
        public IReadOnlyList<(int A, int B)> Lines => [];
        public IReadOnlyList<(int A, int B, int C)> Triangles => triangles;

        public IReadOnlyList<(int A, int B, int C, int? D)> Surfaces { get; } = new TriangleSurfaceList(triangles);

        public IReadOnlyList<int> GetIndices()
        {
            var indices = new int[triangles.Count * 3];
            for (var i = 0; i < triangles.Count; i++)
            {
                indices[i * 3] = triangles[i].A;
                indices[i * 3 + 1] = triangles[i].B;
                indices[i * 3 + 2] = triangles[i].C;
            }

            return indices;
        }
    }

    private sealed class TriangleSurfaceList(IReadOnlyList<(int A, int B, int C)> triangles)
        : IReadOnlyList<(int A, int B, int C, int? D)>
    {
        public int Count => triangles.Count;

        public (int A, int B, int C, int? D) this[int index]
        {
            get
            {
                var triangle = triangles[index];
                return (triangle.A, triangle.B, triangle.C, null);
            }
        }

        public IEnumerator<(int A, int B, int C, int? D)> GetEnumerator()
        {
            return triangles.Select(static triangle => (triangle.A, triangle.B, triangle.C, (int?)null)).GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
