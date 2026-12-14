// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>The groups a custom skater's geometry is built from.</summary>
/// <param name="Head">The head group, such as "capforward".</param>
/// <param name="Upper">The upper-body group, such as "longsleve".</param>
/// <param name="Legs">The lower-body group, such as "baggypants".</param>
internal sealed record ThpsCreateGroups(string Head, string Upper, string Legs);

/// <summary>One built part: the source part it copies and its edited mesh.</summary>
/// <param name="Source">The sk2def part.</param>
/// <param name="Mesh">The mesh, with stitches renumbered for the built model and the weight applied.</param>
internal sealed record ThpsCreateBuiltPart(ThpsCreateSourcePart Source, PsxV4MeshBlock Mesh);

/// <summary>A built skater's 19 parts, in body-part order, with the seam stitches the builder added.</summary>
/// <param name="Parts">The parts, indexed by body part; stitched references number the sources in this order.</param>
/// <param name="WaistStitches">The pelvis-to-stomach seam vertices joined.</param>
/// <param name="NeckStitches">The chest-to-head seam vertices joined.</param>
internal sealed record ThpsCreateGeometry(IReadOnlyList<ThpsCreateBuiltPart> Parts, int WaistStitches, int NeckStitches);

/// <summary>Builds a custom skater's geometry the way THPS2's skater builder does.</summary>
/// <remarks>
///     <para>
///         MySkater's build (THPS2 CREATE.cpp, retail 0x80072E94) copies each shown sk2def part into a model slot:
///         pelvis, stomach, chest and head take slots 0 to 3 and the others follow in sk2def order. A stitched
///         reference names its source by counting stitch sources (type bit 1) across the models in order, so
///         PatchInternalStitches moves each reference by the difference between its source part's first source in
///         the build and in sk2def. CreateManualStitches then joins the pelvis to the stomach and the chest to the
///         head: it places both parts' sk2def vertices with frame 0 of sk2def's animation and, for every pair
///         closer than 10 on each axis, makes the first a source and the second a reference to it, moving the later
///         references up by one (InsertStitch, whose test against its running count this reproduces exactly).
///     </para>
///     <para>
///         The weight then scales every vertex that is neither a reference nor a sprite corner (type &amp; 0x12):
///         X and Z, and Y on the head, by ((weight·10 − 1000) · table[bodyPart] / 100 + 1000) / 1000, with the weight
///         clamped to 90..125. 0x800740E8 calls 0x800110F0 twice: first with the skater's build mode, which picks
///         that mode's table and, for mode 1 (child) and mode 2, replaces the weight with 120 and 250; then with mode
///         0 and the skater's weight. An ordinary skater therefore takes the ordinary table twice.
///     </para>
/// </remarks>
internal static class ThpsCreateGeometryBuilder
{
    private const int MatchDistance = 10;
    private const int MinimumWeight = 90;
    private const int MaximumWeight = 125;
    private const int ChildWeight = 120;
    private const int HeadWeight = 250;
    private const int SmatrixSize = 24;
    private const ushort Source = 1;
    private const ushort Reference = 2;
    private const ushort Unweighted = 0x12;

    /// <summary>Builds the geometry for the chosen groups.</summary>
    /// <param name="model">sk2def.psx.</param>
    /// <param name="parts">sk2def.psh's parts.</param>
    /// <param name="groups">The chosen head, upper-body and lower-body groups.</param>
    /// <param name="weightTables">The executable's per-body-part weight percentages, one table per build mode.</param>
    /// <param name="weight">The skater's weight byte.</param>
    /// <param name="buildMode">The skater's build mode: 0 ordinary, 1 child, 2 the head-only table.</param>
    /// <exception cref="ThpsCreateAssemblyException">The choice does not give one part per body part, or a stitch fails.</exception>
    internal static ThpsCreateGeometry Build(PsxV4RawModel model, IReadOnlyList<ThpsCreateSourcePart> parts,
        ThpsCreateGroups groups, IReadOnlyList<IReadOnlyList<short>> weightTables, int weight, int buildMode)
    {
        if ((uint)buildMode >= (uint)weightTables.Count)
        {
            throw new ThpsCreateAssemblyException($"Build mode {buildMode} has no weight table.");
        }

        var slots = Slots(parts, groups);
        var meshes = new PsxV4MeshBlock[slots.Length];
        for (var slot = 0; slot < slots.Length; slot++)
        {
            meshes[slot] = model.Meshes[slots[slot].Index].Clone();
            meshes[slot].Flags &= unchecked((ushort)~0x20);
        }

        RenumberInternalStitches(model, parts, slots, meshes);
        var transforms = model.Chunk(PsxMeshFile.HierChunkV1Tag) ??
            throw new ThpsCreateAssemblyException("sk2def.psx has no frame to place its seams with.");
        var waist = Stitch(model, transforms, slots, meshes, 0, 1);
        var neck = Stitch(model, transforms, slots, meshes, 2, 3);
        var clamped = Math.Clamp(weight, MinimumWeight, MaximumWeight);
        var first = buildMode switch
        {
            1 => ChildWeight,
            2 => HeadWeight,
            _ => clamped
        };
        foreach (var (mode, passWeight) in new[] { (buildMode, first), (0, clamped) })
        {
            for (var slot = 0; slot < slots.Length; slot++)
            {
                Weigh(meshes[slot], slots[slot].BodyPart, weightTables[mode][slots[slot].BodyPart], passWeight);
            }
        }

        return new ThpsCreateGeometry(InBodyPartOrder(slots, meshes), waist, neck);
    }

    private static ThpsCreateSourcePart[] Slots(IReadOnlyList<ThpsCreateSourcePart> parts, ThpsCreateGroups groups)
    {
        var slots = new ThpsCreateSourcePart?[ThpsCreateSourceParts.BodyPartCount];
        var next = ThpsCreateSourceParts.ReservedSlots.Length;
        foreach (var part in parts.Where(part => IsShown(part, groups)))
        {
            var reserved = Array.FindIndex(ThpsCreateSourceParts.ReservedSlots,
                name => part.Name.Contains(name, StringComparison.Ordinal));
            var slot = reserved >= 0 ? reserved : next++;
            if (slot >= slots.Length || slots[slot] is not null || part.BodyPart < 0)
            {
                throw new ThpsCreateAssemblyException($"The chosen groups show more than one part for slot {slot}.");
            }

            slots[slot] = part;
        }

        if (slots.Any(static part => part is null) ||
            slots.Select(static part => part!.BodyPart).Distinct().Count() != slots.Length)
        {
            throw new ThpsCreateAssemblyException("The chosen groups do not show exactly one part per body part.");
        }

        return [.. slots.Select(static part => part!)];
    }

    private static bool IsShown(ThpsCreateSourcePart part, ThpsCreateGroups groups) =>
        ThpsCreateSourceParts.Shows(part, groups.Head, ThpsCreateSourceParts.HeadSuffixes) ||
        ThpsCreateSourceParts.Shows(part, groups.Upper, ThpsCreateSourceParts.TorsoSuffixes) ||
        ThpsCreateSourceParts.Shows(part, groups.Legs, ThpsCreateSourceParts.LegSuffixes) ||
        ThpsCreateSourceParts.Shows(part, ThpsCreateSourceParts.BoardGroup, ThpsCreateSourceParts.BoardSuffixes);

    /// <summary>PatchInternalStitches: moves each reference from sk2def's source numbering to the build's.</summary>
    private static void RenumberInternalStitches(PsxV4RawModel model, IReadOnlyList<ThpsCreateSourcePart> parts,
        ThpsCreateSourcePart[] slots, PsxV4MeshBlock[] meshes)
    {
        var sourceStart = new int[parts.Count];
        var built = new bool[parts.Count];
        var buildStart = new int[parts.Count];
        for (int part = 0, count = 0; part < parts.Count; part++)
        {
            sourceStart[part] = count;
            count += Sources(model.Meshes[part]);
        }

        for (int slot = 0, count = 0; slot < slots.Length; slot++)
        {
            built[slots[slot].Index] = true;
            buildStart[slots[slot].Index] = count;
            count += Sources(model.Meshes[slots[slot].Index]);
        }

        foreach (var mesh in meshes)
        {
            for (var index = 0; index < mesh.VertexCount; index++)
            {
                var vertex = mesh.Vertex(index);
                if ((vertex.Type & Reference) == 0)
                {
                    continue;
                }

                // The game's search: the last part before the first one whose start exceeds the number, counting
                // only a built candidate as found.
                int target = 0, next = 0;
                while (next < parts.Count && !(built[target] && vertex.Y < sourceStart[next]))
                {
                    target = next++;
                }

                if (!built[target])
                {
                    throw new ThpsCreateAssemblyException("A stitch names a part the chosen groups do not show.");
                }

                var moved = vertex.Y + buildStart[target] - sourceStart[target];
                mesh.SetVertex(index, vertex with { Y = checked((short)moved) });
            }
        }
    }

    /// <summary>CreateManualStitches for the parts in slots <paramref name="first" /> and <paramref name="second" />.</summary>
    private static int Stitch(PsxV4RawModel model, byte[] frames, ThpsCreateSourcePart[] slots, PsxV4MeshBlock[] meshes,
        int first, int second)
    {
        var sourceJ = model.Meshes[slots[first].Index];
        var sourceK = model.Meshes[slots[second].Index];
        var transformJ = Transform(frames, slots[first].Index);
        var transformK = Transform(frames, slots[second].Index);
        var joined = 0;
        for (var j = 0; j < sourceJ.VertexCount; j++)
        {
            var placedJ = Place(transformJ, sourceJ.Vertex(j));
            for (var k = 0; k < sourceK.VertexCount; k++)
            {
                var placedK = Place(transformK, sourceK.Vertex(k));
                if (Math.Abs(placedJ.X - placedK.X) < MatchDistance && Math.Abs(placedJ.Y - placedK.Y) < MatchDistance &&
                    Math.Abs(placedJ.Z - placedK.Z) < MatchDistance)
                {
                    Insert(meshes, first, j, second, k);
                    joined++;
                }
            }
        }

        return joined;
    }

    /// <summary>InsertStitch: makes vertex j of slot a a source and vertex k of slot b a reference to it.</summary>
    private static void Insert(PsxV4MeshBlock[] meshes, int a, int j, int b, int k)
    {
        var stitch = meshes[a].Vertex(j);
        var ghost = meshes[b].Vertex(k);
        if ((stitch.Type & Reference) != 0 || (ghost.Type & Source) != 0)
        {
            throw new ThpsCreateAssemblyException("A seam stitch would join a reference or reuse a source.");
        }

        var wasSource = (stitch.Type & Source) != 0;
        var index = 0;
        var found = false;
        for (var slot = 0; slot < meshes.Length; slot++)
        {
            var mesh = meshes[slot];
            for (var v = 0; v < mesh.VertexCount; v++)
            {
                found |= slot == a && v == j;
                var vertex = mesh.Vertex(v);
                if ((vertex.Type & Source) != 0)
                {
                    index += found ? 0 : 1;
                }
                else if ((vertex.Type & Reference) != 0 && vertex.Y >= index && !wasSource)
                {
                    mesh.SetVertex(v, vertex with { Y = checked((short)(vertex.Y + 1)) });
                }
            }
        }

        meshes[a].SetVertex(j, stitch with { Type = (ushort)(stitch.Type | Source) });
        meshes[b].SetVertex(k, new PsxV4Vertex(0, checked((short)index), 0, (ushort)(ghost.Type | Reference)));
        meshes[b].ClearNormalZ(k);
    }

    /// <summary>Frame 0 of the 0x2A animation for bone <paramref name="bone" />: rotation rows and translation.</summary>
    private static short[] Transform(byte[] chunk, int bone)
    {
        var frame = chunk.Length >= 12 ? BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(4)) : uint.MaxValue;
        var offset = frame + ((long)bone * SmatrixSize);
        if (offset > chunk.Length - SmatrixSize)
        {
            throw new ThpsCreateAssemblyException($"sk2def.psx has no frame-0 transform for part {bone}.");
        }

        var matrix = new short[12];
        for (var i = 0; i < matrix.Length; i++)
        {
            matrix[i] = BinaryPrimitives.ReadInt16LittleEndian(chunk.AsSpan((int)offset + (i * 2)));
        }

        return matrix;
    }

    /// <summary>RotTrans of a loaded vertex: a reference loads as (number·8, 0, Z).</summary>
    private static (long X, long Y, long Z) Place(short[] m, PsxV4Vertex vertex)
    {
        long x = (vertex.Type & Reference) != 0 ? (short)(vertex.Y << 3) : vertex.X;
        long y = (vertex.Type & Reference) != 0 ? 0 : vertex.Y;
        long z = vertex.Z;
        return (m[9] + (((m[0] * x) + (m[1] * y) + (m[2] * z)) >> 12),
            m[10] + (((m[3] * x) + (m[4] * y) + (m[5] * z)) >> 12),
            m[11] + (((m[6] * x) + (m[7] * y) + (m[8] * z)) >> 12));
    }

    private static void Weigh(PsxV4MeshBlock mesh, int bodyPart, int percent, int weight)
    {
        var factor = ((((weight * 10) - 1000) * percent) / 100) + 1000;
        for (var index = 0; index < mesh.VertexCount; index++)
        {
            var vertex = mesh.Vertex(index);
            if ((vertex.Type & Unweighted) != 0)
            {
                continue;
            }

            mesh.SetVertex(index, vertex with
            {
                X = unchecked((short)(vertex.X * factor / 1000)),
                Y = bodyPart == ThpsCreateSourceParts.Head ? unchecked((short)(vertex.Y * factor / 1000)) : vertex.Y,
                Z = unchecked((short)(vertex.Z * factor / 1000))
            });
        }
    }

    /// <summary>Orders the parts by body part and renumbers every reference to count sources in that order.</summary>
    private static ThpsCreateBuiltPart[] InBodyPartOrder(ThpsCreateSourcePart[] slots, PsxV4MeshBlock[] meshes)
    {
        var sources = new List<(int Slot, int Vertex)>();
        for (var slot = 0; slot < meshes.Length; slot++)
        {
            for (var v = 0; v < meshes[slot].VertexCount; v++)
            {
                if ((meshes[slot].Vertex(v).Type & Source) != 0)
                {
                    sources.Add((slot, v));
                }
            }
        }

        var order = Enumerable.Range(0, slots.Length).OrderBy(slot => slots[slot].BodyPart).ToArray();
        var numbers = new Dictionary<(int Slot, int Vertex), int>();
        foreach (var slot in order)
        {
            for (var v = 0; v < meshes[slot].VertexCount; v++)
            {
                if ((meshes[slot].Vertex(v).Type & Source) != 0)
                {
                    numbers[(slot, v)] = numbers.Count;
                }
            }
        }

        foreach (var mesh in meshes)
        {
            for (var v = 0; v < mesh.VertexCount; v++)
            {
                var vertex = mesh.Vertex(v);
                if ((vertex.Type & Reference) == 0)
                {
                    continue;
                }

                if (vertex.Type != Reference || (uint)vertex.Y >= (uint)sources.Count)
                {
                    throw new ThpsCreateAssemblyException("A stitched reference has no source in the built skater.");
                }

                mesh.SetVertex(v, vertex with { Y = (short)numbers[sources[vertex.Y]] });
            }
        }

        return [.. order.Select(slot => new ThpsCreateBuiltPart(slots[slot], meshes[slot]))];
    }

    private static int Sources(PsxV4MeshBlock mesh)
    {
        var count = 0;
        for (var v = 0; v < mesh.VertexCount; v++)
        {
            count += mesh.Vertex(v).Type & Source;
        }

        return count;
    }
}
