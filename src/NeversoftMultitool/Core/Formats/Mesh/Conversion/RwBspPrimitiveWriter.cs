using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Writes consecutive faces of one material, splitting wherever the usable UV layout changes.</summary>
/// <param name="vertexColorAsCoverage">
///     The material adds or subtracts: each vertex colour's strength moves into its alpha
///     (<see cref="RwGeometryWriter.AsBlendCoverage" />).
/// </param>
internal sealed class RwBspPrimitiveWriter(ModelMesh mesh, int sourceMaterial, int materialIndex,
    NativeRenderMetadata? metadata = null, bool vertexColorAsCoverage = false)
{
    private readonly List<ModelVertex> _vertices = [];
    private readonly List<int> _indices = [];
    private readonly List<Vector2> _secondary = [];
    private readonly Dictionary<(RwBspSection Sector, int Point), int> _submittedPoints = [];
    private bool _hasSecondary;
    private int _run;

    internal void AddBatch(RwBspDrawBatch batch, CancellationToken token)
    {
        var sector = batch.Sector;
        for (var corner = 0; corner < batch.TriangleCorners.Length; corner += 3)
        {
            token.ThrowIfCancellationRequested();
            var a = batch.GetVertexIndex(corner);
            var b = batch.GetVertexIndex(corner + 1);
            var c = batch.GetVertexIndex(corner + 2);
            SelectLayout(sector, a, b, c);
            AddSubmittedPoint(sector, a);
            AddSubmittedPoint(sector, b);
            AddSubmittedPoint(sector, c);
        }
    }

    internal void AddLegacyTriangle(RwBspSection sector, RwTriangle triangle)
    {
        var a = RwBspGeometryWriter.MakeRwBspVertex(sector, triangle.V0);
        var b = RwBspGeometryWriter.MakeRwBspVertex(sector, triangle.V1);
        var c = RwBspGeometryWriter.MakeRwBspVertex(sector, triangle.V2);
        if (ModelDocumentGeometryAdapter.IsDegenerate(a.Position, b.Position, c.Position))
            return;

        // Compatibility geometry keeps a separate vertex for each emitted face corner.
        SelectLayout(sector, triangle.V0, triangle.V1, triangle.V2);
        _indices.Add(AddVertex(sector, triangle.V0, a));
        _indices.Add(AddVertex(sector, triangle.V1, b));
        _indices.Add(AddVertex(sector, triangle.V2, c));
    }

    internal void Flush()
    {
        if (_indices.Count == 0) return;
        var name = _run == 0 ? $"mat_{sourceMaterial:D3}" : $"mat_{sourceMaterial:D3}_{_run:D3}";
        var primitive = ModelDocumentGeometryAdapter.AddPrimitive(mesh, name, materialIndex, _vertices, _indices,
            secondaryTexCoords: _hasSecondary ? _secondary.ToArray() : null);
        if (metadata is not null) primitive!.NativeMetadata.Add(metadata);
        _run++;
        _vertices.Clear();
        _indices.Clear();
        _secondary.Clear();
        _submittedPoints.Clear();
    }

    private void SelectLayout(RwBspSection sector, int a, int b, int c)
    {
        var hasSecondary = sector.SecondaryUVs is { } uv && HasFinitePoint(uv, a) &&
            HasFinitePoint(uv, b) && HasFinitePoint(uv, c);
        if (_hasSecondary == hasSecondary) return;
        Flush();
        _hasSecondary = hasSecondary;
    }

    private static bool HasFinitePoint(Vector2[] uv, int index) =>
        (uint)index < uv.Length && float.IsFinite(uv[index].X) && float.IsFinite(uv[index].Y);

    private void AddSubmittedPoint(RwBspSection sector, int point)
    {
        // A BinMesh index addresses a sector-local source point, including its UV seams.
        var identity = (sector, point);
        if (!_submittedPoints.TryGetValue(identity, out var index))
        {
            index = AddVertex(sector, point, RwBspGeometryWriter.MakeRwBspVertex(sector, point));
            _submittedPoints.Add(identity, index);
        }
        _indices.Add(index);
    }

    private int AddVertex(RwBspSection sector, int point, ModelVertex vertex)
    {
        var index = _vertices.Count;
        _vertices.Add(vertexColorAsCoverage
            ? vertex with { Color = RwGeometryWriter.AsBlendCoverage(vertex.Color) }
            : vertex);
        if (_hasSecondary) _secondary.Add(sector.SecondaryUVs![point]);
        return index;
    }
}
