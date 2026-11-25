// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Cas;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Selected parts contribute a common hide mask, and each part owns its own triangle table.</summary>
internal sealed class Thps4PcCasOutfit
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Dictionary<string, Face[]> _parts;

    internal readonly record struct Face(uint Mesh, ushort A, ushort B, ushort C);

    private Thps4PcCasOutfit(uint removalMask, Dictionary<string, Face[]> parts) =>
        (RemovalMask, _parts) = (removalMask, parts);

    internal uint RemovalMask { get; }

    internal static Thps4PcCasOutfit Read(IEnumerable<string> casPaths, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        uint removalMask = 0;
        var sources = new Dictionary<string, CasPolyRemovalDocument>(Paths);
        foreach (var path in casPaths.Select(Path.GetFullPath).Distinct(Paths))
        {
            token.ThrowIfCancellationRequested();
            var part = CasPolyRemovalFile.Parse(File.ReadAllBytes(path), CasPolyRemovalPlatform.Xbox);
            removalMask |= part.RemovalMask;
            sources.Add(path, part);
        }

        var parts = new Dictionary<string, Face[]>(Paths);
        foreach (var (path, part) in sources)
        {
            var active = new HashSet<Face>();
            if (removalMask != 0)
            {
                foreach (CasXboxPolyRemovalEntry entry in part.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    if ((entry.Mask & removalMask) == 0) continue;
                    var indices = entry.VertexIndices;
                    if (indices[0] == indices[1] || indices[1] == indices[2] || indices[0] == indices[2])
                        throw new InvalidDataException($"'{path}' identifies a degenerate CAS triangle.");
                    active.Add(new Face(entry.MeshLoadOrder, indices[0], indices[1], indices[2]));
                }
            }
            parts.Add(path, active.ToArray());
        }
        return new Thps4PcCasOutfit(removalMask, parts);
    }

    internal int ActiveTriangleCount(string casPath) => FacesFor(casPath).Length;

    internal Thps4PcCasBinding? Bind(string casPath)
    {
        var faces = FacesFor(casPath);
        return faces.Length == 0 ? null : new Thps4PcCasBinding(faces);
    }

    private Face[] FacesFor(string casPath) =>
        _parts.TryGetValue(Path.GetFullPath(casPath), out var faces) ? faces :
            throw new InvalidDataException($"'{casPath}' is not a selected THPS4 Windows outfit part.");
}

/// <summary>Tracks application across a single skin read. The same outfit can be reused by another reader.</summary>
internal sealed class Thps4PcCasBinding
{
    private readonly ILookup<uint, Thps4PcCasOutfit.Face> _byMesh;
    private readonly HashSet<Thps4PcCasOutfit.Face> _matched = [];
    private readonly int _expected;

    internal Thps4PcCasBinding(Thps4PcCasOutfit.Face[] faces)
    {
        _expected = faces.Length;
        _byMesh = faces.ToLookup(face => face.Mesh);
    }

    internal ushort[] Apply(uint meshOrder, ushort[] strip, CancellationToken token)
    {
        if (!_byMesh.Contains(meshOrder)) return strip;
        // The Windows sidecar numbers only the vertices used by this mesh, in ascending sector-index order.
        // Translate its triangles before the neutral mesh compacts vertices into first-use order.
        var used = strip.Distinct().Order().ToArray();
        var targets = new Dictionary<(ushort, ushort, ushort), Thps4PcCasOutfit.Face>();
        foreach (var face in _byMesh[meshOrder])
        {
            if (face.A < used.Length && face.B < used.Length && face.C < used.Length)
                targets.Add((used[face.A], used[face.B], used[face.C]), face);
        }

        var middles = new List<int>();
        for (var i = 2; i < strip.Length && targets.Count > 0; i++)
        {
            token.ThrowIfCancellationRequested();
            // The game picks the first exact ordered triple within the mesh's unmodified strip.
            if (!targets.Remove((strip[i - 2], strip[i - 1], strip[i]), out var face)) continue;
            if (!_matched.Add(face))
                throw new InvalidDataException($"CAS triangle {face} resolves to multiple sectors.");
            middles.Add(i - 1);
        }
        if (middles.Count == 0) return strip;

        // Two extra copies of the middle index degenerate just this face and preserve winding on adjacent faces.
        var result = new ushort[checked(strip.Length + middles.Count * 2)];
        var start = 0;
        var destination = 0;
        foreach (var middle in middles)
        {
            var run = middle + 1 - start;
            strip.AsSpan(start, run).CopyTo(result.AsSpan(destination));
            destination += run;
            result[destination++] = strip[middle];
            result[destination++] = strip[middle];
            start = middle + 1;
        }
        strip.AsSpan(start).CopyTo(result.AsSpan(destination));
        return result;
    }

    internal void Complete()
    {
        if (_matched.Count != _expected)
            throw new InvalidDataException($"Resolved {_matched.Count} of {_expected} active CAS triangles in the selected skin.");
    }
}
