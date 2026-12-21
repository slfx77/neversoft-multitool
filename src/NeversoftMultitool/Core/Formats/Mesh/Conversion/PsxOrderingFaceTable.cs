// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The ordering-table inputs of a PS1 document's primitives, kept beside the document rather than in its native
///     metadata, so the GLB and Blender writers and the present scene adapters see the document as before.
/// </summary>
/// <remarks>
///     The writer records each primitive it emits while the build's <see cref="PsxOrderingTable" /> is known; a
///     document without one has no entries (ordering not read). Entries are keyed by the primitive itself, so a layer
///     the parser rolls back leaves nothing a drawn primitive can reach. A primitive copied with another material is
///     a new key and has no entry.
/// </remarks>
internal sealed class PsxOrderingFaceTable
{
    private readonly ConditionalWeakTable<ModelPrimitive, PsxOrderingFaces> _faces = new();

    /// <summary>The build's ordering facts the entries were recorded with, or null when none was recorded.</summary>
    internal PsxOrderingTable? Table { get; private set; }

    /// <summary>
    ///     The level's two globals, from its trigger script once the parser reads it; <see cref="PsxOrderingBias.Unread" />
    ///     until then and for a document without one.
    /// </summary>
    internal PsxOrderingBias LevelBias { get; private set; } = PsxOrderingBias.Unread;

    /// <summary>Records the faces one primitive draws.</summary>
    /// <param name="table">The build's ordering facts.</param>
    /// <param name="primitive">The primitive just emitted.</param>
    /// <param name="faces">Its faces.</param>
    /// <exception cref="InvalidOperationException">The document's primitives were recorded with other facts.</exception>
    internal void Add(PsxOrderingTable table, ModelPrimitive primitive, PsxOrderingFaces faces)
    {
        if (Table is not null && Table != table)
        {
            throw new InvalidOperationException("One document's ordering faces come from one executable.");
        }

        Table = table;
        _faces.AddOrUpdate(primitive, faces);
    }

    /// <summary>The faces a primitive draws, or null when the writer recorded none for it.</summary>
    /// <param name="primitive">A primitive of the document.</param>
    /// <returns>The faces, or null.</returns>
    internal PsxOrderingFaces? Find(ModelPrimitive primitive) =>
        _faces.TryGetValue(primitive, out var faces) ? faces : null;

    /// <summary>Reads the level's globals from its trigger script; the parser calls this once it has the script.</summary>
    /// <param name="trigger">The level's trigger script, or null when it has none.</param>
    internal void ReadLevelGlobals(TrgFile? trigger, bool forNgage = false) =>
        LevelBias = PsxOrderingBias.Read(trigger, forNgage);

    /// <summary>A face's bias with the level's global put in where the face takes one.</summary>
    /// <param name="faces">The faces of a primitive.</param>
    /// <param name="face">The face's index in them.</param>
    /// <returns>The bias, or why it is not known.</returns>
    internal PsxFaceBias Resolve(PsxOrderingFaces faces, int face) => LevelBias.Resolve(faces.Biases[face]);

    /// <summary>Moves the recorded corners of a mesh's primitives, when the writer moves the mesh's positions.</summary>
    /// <param name="mesh">The mesh whose positions were moved.</param>
    /// <param name="offset">The vector added to each position.</param>
    internal void Translate(ModelMesh mesh, Vector3 offset)
    {
        foreach (var primitive in mesh.Primitives)
        {
            if (Find(primitive) is not { } faces)
            {
                continue;
            }

            var corners = (float[])faces.Corners.Clone();
            for (var value = 0; value < corners.Length; value += 3)
            {
                corners[value] += offset.X;
                corners[value + 1] += offset.Y;
                corners[value + 2] += offset.Z;
            }

            _faces.AddOrUpdate(primitive, faces with { Corners = corners });
        }
    }
}
