// SPDX-License-Identifier: 0BSD
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The ordering-table inputs of every triangle a PS1 level draws, placed in the level, so the packet route paints
///     faces in the order the console's ordering table does.
/// </summary>
/// <remarks>
///     <para>
///         The engine sorts every face into one of 4096 entries by the largest camera depth of its corners plus its
///         bias, paints the entries far to near, and within an entry paints the later submission first: a later list,
///         a later object, a later face (findings C2-C5). The sky is the last submission at depth 0x7FFF, its layers
///         painted in registration order and each layer's faces from its last face to its first (B4). A face's key is
///         therefore its entry, then its rank in submission order; the face with the smaller key is
///         painted later and covers the other. <see cref="Depth" /> turns a key into a depth value whose order is the
///         key's, so a depth test of strictly less keeps exactly the face the painter keeps on top.
///     </para>
///     <para>
///         A face whose biased depth passes the table's reach (0x3FFF) shares the last entry on the console, where the
///         game's camera never leaves such faces in view. The viewer's camera can stand outside the level, and one
///         shared entry would then paint the whole level by submission order alone, so such a face takes one of
///         <see cref="FarEntries" /> entries behind the table, by the logarithm of its depth, and the sky, painted first
///         within the console's last entry, takes <see cref="BackgroundEntry" /> behind them all. Within the table's
///         reach every key is the console's.
///     </para>
///     <para>
///         Each triangle has one record of <see cref="RecordWords" /> words: its face's four corners in the level
///         (x, y, z, then a word), the words being the bias in raw depth units, the rank, and the flags
///         (<see cref="BackgroundFlag" />). Both triangles of a quad share the face's record. A bias the files do not
///         prove is taken as 0 and named in <see cref="Notes" />.
///     </para>
/// </remarks>
internal sealed class PsxSceneOrdering
{
    /// <summary>The words of one triangle's record.</summary>
    internal const int RecordWords = 16;

    /// <summary>The rank bits of a key; the entry sits above them.</summary>
    internal const int RankBits = 17;

    /// <summary>The flag of a background face, whose depth is 0x7FFF whatever its corners.</summary>
    internal const uint BackgroundFlag = 1;

    /// <summary>The entries behind the table for faces past its reach.</summary>
    internal const int FarEntries = 3967;

    /// <summary>The entry of a background face at the table's last entry: behind every far entry, and the largest
    /// entry whose key's depth stays below one.</summary>
    internal const uint BackgroundEntry = PsxOrderingTable.EntryCount + FarEntries;

    /// <summary>The largest biased depth the table resolves.</summary>
    internal const int TableReach = 0x3FFF;

    /// <summary>The far entries one doubling of depth spans.</summary>
    internal const float FarEntriesPerDoubling = 256;

    // The bit pattern of the smallest normal float: every key maps above it, so no depth is denormal.
    private const uint SmallestNormal = 0x00800000;

    private readonly Dictionary<(int Node, int Mesh, int Primitive), int> _first;

    private PsxSceneOrdering(uint[] records, Dictionary<(int, int, int), int> first, float depthScale,
        PsxOrderingTable table, IReadOnlyList<string> notes)
    {
        Records = records;
        _first = first;
        DepthScale = depthScale;
        Table = table;
        Notes = notes;
    }

    /// <summary>Every triangle's record, <see cref="RecordWords" /> words each.</summary>
    internal uint[] Records { get; }

    /// <summary>The raw depth units per level unit: the level file's translation divisor.</summary>
    internal float DepthScale { get; }

    /// <summary>The build's ordering-table rule.</summary>
    internal PsxOrderingTable Table { get; }

    /// <summary>Whether a negative biased depth goes to entry 0 (else to the last entry, as Apocalypse's build does).</summary>
    internal bool ClampsNegativeDepth => Table.ClampsNegativeDepth;

    /// <summary>What the order takes on trust, worded for the Not drawn list; empty when nothing is.</summary>
    internal IReadOnlyList<string> Notes { get; }

    /// <summary>The number of triangles with a record.</summary>
    internal int TriangleCount => Records.Length / RecordWords;

    /// <summary>The first record of one placed primitive's triangles.</summary>
    /// <param name="node">The node that places the mesh.</param>
    /// <param name="mesh">The mesh.</param>
    /// <param name="primitive">The primitive within the mesh.</param>
    /// <returns>The index of its first triangle's record, or null when it has none.</returns>
    internal int? FirstRecord(int node, int mesh, int primitive) =>
        _first.TryGetValue((node, mesh, primitive), out var first) ? first : null;

    /// <summary>Whether a document holds a park's semi-transparent faces split for ordering.</summary>
    /// <param name="document">The parsed document.</param>
    /// <returns>True when a mesh carries <see cref="PsxParkOrderingFace" />.</returns>
    internal static bool HasParkFaces(ModelDocument document) =>
        document.Meshes.Any(static mesh => mesh.NativeMetadata.OfType<PsxParkOrderingFace>().Any());

    /// <summary>Says why a document's faces cannot be ordered, or null when every drawn triangle has its inputs.</summary>
    /// <param name="document">The parsed level, or its subset.</param>
    /// <param name="token">Cancels the traversal.</param>
    /// <returns>The reason, or null.</returns>
    internal static string? SourceReason(ModelDocument document, CancellationToken token = default, bool forNgage = false)
    {
        if (document.NativeSource is not PsxNativeSource { OrderingFaces.Table: not null } native)
        {
            return "the build's ordering-table rule was not read";
        }
        if (native.IsNgageOrdering != forNgage)
        {
            return "the ordering-table inputs belong to a different raster route";
        }
        for (var node = 0; node < document.Nodes.Count; node++)
        {
            token.ThrowIfCancellationRequested();
            if (document.Nodes[node].MeshIndex is not { } mesh || (uint)mesh >= (uint)document.Meshes.Count)
            {
                continue;
            }
            foreach (var primitive in document.Meshes[mesh].Primitives)
            {
                if (primitive.TriangleCount != 0 && native.OrderingFaces.Find(primitive) is null)
                {
                    return string.Create(CultureInfo.InvariantCulture,
                        $"the ordering inputs of {document.Nodes[node].Name} were not recorded");
                }
            }
        }
        return null;
    }

    /// <summary>Places every drawn triangle's ordering inputs.</summary>
    /// <param name="document">The parsed level, or its subset with mesh-less placeholders.</param>
    /// <param name="reason">Why the level cannot be ordered, or null on success.</param>
    /// <param name="token">Cancels the traversal.</param>
    /// <returns>The ordering, or null with <paramref name="reason" />.</returns>
    internal static PsxSceneOrdering? TryCreate(ModelDocument document, out string? reason,
        CancellationToken token = default, bool forNgage = false)
    {
        reason = SourceReason(document, token, forNgage);
        if (reason is not null)
        {
            return null;
        }
        var native = (PsxNativeSource)document.NativeSource!;
        var table = native.OrderingFaces.Table!;
        var bases = PsxSceneOrderingRanks.Bases(document, native, token, out var rankCount);
        if (rankCount > 1 << RankBits)
        {
            reason = string.Create(CultureInfo.InvariantCulture,
                $"its {rankCount} submissions exceed the {1 << RankBits} the route keys");
            return null;
        }
        var worlds = WorldMatrices(document);
        var records = new List<uint>();
        var first = new Dictionary<(int, int, int), int>();
        var unknownBiases = 0;
        var spriteFaces = 0;
        for (var node = 0; node < document.Nodes.Count; node++)
        {
            token.ThrowIfCancellationRequested();
            if (document.Nodes[node].MeshIndex is not { } mesh || (uint)mesh >= (uint)document.Meshes.Count)
            {
                continue;
            }
            var (rankBase, background) = bases[node];
            var primitives = document.Meshes[mesh].Primitives;
            for (var index = 0; index < primitives.Count; index++)
            {
                if (native.OrderingFaces.Find(primitives[index]) is not { } faces)
                {
                    continue;
                }
                first[(node, mesh, index)] = records.Count / RecordWords;
                spriteFaces += faces.DepthNotRead is null ? 0 : faces.RawFaces.Length;
                foreach (var face in faces.TriangleFaces)
                {
                    var bias = native.OrderingFaces.Resolve(faces, face);
                    unknownBiases += bias.IsKnown ? 0 : 1;
                    AddRecord(records, faces, face, worlds[node], bias.IsKnown ? bias.Units : 0,
                        checked((uint)(rankBase + faces.RawFaces[face])), background);
                }
            }
        }
        var notes = new List<string>();
        if (unknownBiases != 0)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture,
                $"Ordering: {unknownBiases} triangles take a bias the level's files do not prove; they are ordered with bias 0"));
        }
        if (spriteFaces != 0)
        {
            notes.Add("Ordering: sprite faces are ordered by their head-on corners (the depth the game stores for a " +
                "sprite corner was not read)");
        }
        return new PsxSceneOrdering(records.ToArray(), first, native.File.TranslationDivisor, table, notes);
    }

    /// <summary>Computes the key the route's pixel stage computes for one record.</summary>
    /// <param name="record">The record's words.</param>
    /// <param name="eye">The camera position in the level.</param>
    /// <param name="forward">The camera's unit forward axis.</param>
    /// <returns>The entry above <see cref="RankBits" />, then the rank.</returns>
    internal uint Key(ReadOnlySpan<uint> record, Vector3 eye, Vector3 forward)
    {
        var bias = unchecked((int)record[3]);
        if ((record[11] & BackgroundFlag) != 0)
        {
            var background = (uint)Table.Entry(PsxOrderingTable.BackgroundDepth, bias);
            return (background == PsxOrderingTable.LastEntry ? BackgroundEntry : background) << RankBits | record[7];
        }
        var reach = float.MinValue;
        for (var corner = 0; corner < 4; corner++)
        {
            var position = new Vector3(BitConverter.UInt32BitsToSingle(record[corner * 4]),
                BitConverter.UInt32BitsToSingle(record[corner * 4 + 1]),
                BitConverter.UInt32BitsToSingle(record[corner * 4 + 2]));
            reach = MathF.Max(reach, MathF.Floor(Vector3.Dot(position - eye, forward) * DepthScale));
        }
        var depth = PsxOrderingTable.Depth(reach);
        var entry = depth + bias < 0 || reach + bias <= TableReach
            ? (uint)Table.Entry(depth, bias)
            : FarEntry(reach + bias);
        return entry << RankBits | record[7];
    }

    /// <summary>The entry behind the table of a biased depth past its reach.</summary>
    /// <param name="biased">The face's largest corner depth plus its bias, over <see cref="TableReach" />.</param>
    /// <returns>An entry from <see cref="PsxOrderingTable.EntryCount" /> on, at most the last far entry.</returns>
    internal static uint FarEntry(float biased) => (uint)(PsxOrderingTable.EntryCount +
        MathF.Min(FarEntries - 1, MathF.Floor(MathF.Log2(biased / (TableReach + 1)) * FarEntriesPerDoubling)));

    /// <summary>The depth value of a key: increasing with the key, normal, and below one.</summary>
    /// <param name="key">An entry and rank from <see cref="Key" />.</param>
    /// <returns>The value the route writes as the pixel's depth.</returns>
    internal static float Depth(uint key) => BitConverter.UInt32BitsToSingle(SmallestNormal + key);

    /// <summary>Appends one triangle's record: its face's corners placed in the level and its three words.</summary>
    private static void AddRecord(List<uint> records, PsxOrderingFaces faces, int face, Matrix4x4 world, int bias,
        uint rank, bool background)
    {
        for (var corner = 0; corner < 4; corner++)
        {
            var offset = face * PsxOrderingFaces.CornerValues + corner * 3;
            var placed = Vector3.Transform(
                new Vector3(faces.Corners[offset], faces.Corners[offset + 1], faces.Corners[offset + 2]), world);
            records.Add(BitConverter.SingleToUInt32Bits(placed.X));
            records.Add(BitConverter.SingleToUInt32Bits(placed.Y));
            records.Add(BitConverter.SingleToUInt32Bits(placed.Z));
            records.Add(corner switch
            {
                0 => unchecked((uint)bias),
                1 => rank,
                2 => background ? BackgroundFlag : 0,
                _ => 0
            });
        }
    }

    /// <summary>Places every node in the level by walking down from the scene roots.</summary>
    /// <param name="document">The document.</param>
    /// <returns>Each node's world matrix; a node no scene reaches keeps its own transform.</returns>
    private static Matrix4x4[] WorldMatrices(ModelDocument document)
    {
        var worlds = document.Nodes.Select(static node => node.Transform).ToArray();
        var placed = new bool[worlds.Length];
        var pending = new Stack<(int Node, Matrix4x4 Parent)>();
        foreach (var root in document.Scenes.SelectMany(static scene => scene.RootNodeIndices))
        {
            pending.Push((root, Matrix4x4.Identity));
        }
        while (pending.TryPop(out var item))
        {
            if ((uint)item.Node >= (uint)worlds.Length || placed[item.Node])
            {
                continue;
            }
            placed[item.Node] = true;
            worlds[item.Node] = document.Nodes[item.Node].Transform * item.Parent;
            foreach (var child in document.Nodes[item.Node].ChildNodeIndices)
            {
                pending.Push((child, worlds[item.Node]));
            }
        }
        return worlds;
    }
}
