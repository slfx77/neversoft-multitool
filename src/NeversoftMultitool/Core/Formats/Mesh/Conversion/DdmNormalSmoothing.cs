using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Calculates the existing DDM material-local normal votes from unchanged source vertices.</summary>
internal sealed class DdmNormalSmoothing
{
    private readonly Dictionary<(int X, int Y, int Z), Vector3>[] _normals;

    /// <summary>Retains one shared lookup per material group and its original primitive associations.</summary>
    private DdmNormalSmoothing(Dictionary<(int X, int Y, int Z), Vector3>[] normals)
    {
        _normals = normals;
    }

    /// <summary>Matches native material merging and complete-vertex welding without changing source indices or normals.</summary>
    /// <param name="mesh">The original mesh before either export or direct-preview smoothing.</param>
    /// <param name="materialCount">The document material count; invalid indices share the native fallback material.</param>
    /// <param name="cancellationToken">Cancels primitive grouping, corner aggregation and normal normalization.</param>
    /// <returns>Material-local averaged normals; positions without a valid average retain their authored normals.</returns>
    /// <exception cref="OperationCanceledException">Calculation was canceled.</exception>
    internal static DdmNormalSmoothing Create(ModelMesh mesh, int materialCount, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        cancellationToken.ThrowIfCancellationRequested();
        var groups = new Dictionary<int, List<int>>();
        for (var primitiveIndex = 0; primitiveIndex < mesh.Primitives.Count; primitiveIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var materialIndex = mesh.Primitives[primitiveIndex].MaterialIndex;
            var key = (uint)materialIndex < (uint)materialCount ? materialIndex : -1;
            if (!groups.TryGetValue(key, out var primitives))
            {
                primitives = [];
                groups.Add(key, primitives);
            }
            primitives.Add(primitiveIndex);
        }

        var normals = new Dictionary<(int X, int Y, int Z), Vector3>[mesh.Primitives.Count];
        foreach (var group in groups.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Native MeshBuilder combines primitives with the same material and welds
            // complete vertex values before the normal smoother counts its votes.
            var unique = new HashSet<ModelVertex>();
            var sums = new Dictionary<(int X, int Y, int Z), (Vector3 Sum, int Count)>();
            foreach (var primitiveIndex in group)
            {
                var primitive = mesh.Primitives[primitiveIndex];
                for (var corner = 0; corner < primitive.Indices.Length; corner++)
                {
                    if ((corner & 1023) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    var vertex = primitive.Vertices[primitive.Indices[corner]];
                    if (!unique.Add(vertex))
                    {
                        continue;
                    }
                    var key = SmoothingPosition(vertex.Position);
                    sums.TryGetValue(key, out var vote);
                    sums[key] = (vote.Sum + vertex.Normal, vote.Count + 1);
                }
            }
            var averages = new Dictionary<(int X, int Y, int Z), Vector3>();
            foreach (var (key, vote) in sums)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var length = vote.Sum.Length();
                if (vote.Count > 1 && length > 0.001f)
                {
                    averages.Add(key, vote.Sum / length);
                }
            }
            foreach (var primitiveIndex in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                normals[primitiveIndex] = averages;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new DdmNormalSmoothing(normals);
    }

    /// <summary>Finds an average for an original primitive and position; false preserves the source normal unchanged.</summary>
    internal bool TryGetNormal(int primitiveIndex, Vector3 position, out Vector3 normal) =>
        _normals[primitiveIndex].TryGetValue(SmoothingPosition(position), out normal);

    /// <summary>Uses the native smoother's 1/1024-unit groups and midpoint-to-even rounding.</summary>
    private static (int X, int Y, int Z) SmoothingPosition(Vector3 position) =>
        ((int)MathF.Round(position.X * 1024f), (int)MathF.Round(position.Y * 1024f),
            (int)MathF.Round(position.Z * 1024f));
}
