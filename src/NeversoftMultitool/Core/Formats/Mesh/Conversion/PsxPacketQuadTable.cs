// SPDX-License-Identifier: 0BSD
using System.Runtime.CompilerServices;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Which triangles of each PS1 primitive are the two halves of one quad, kept beside the document like
///     <see cref="PsxOrderingFaceTable" />, so the GLB and Blender writers and the present scene adapters see the
///     document as before.
/// </summary>
/// <remarks>
///     <para>
///         The writer emits a triangle face as (v0, v2, v1) and a quad as (v0, v2, v1) then (v1, v2, v3), each
///         triangle with three vertices of its own, and drops a degenerate triangle whole
///         (<see cref="ModelDocumentGeometryAdapter.AddTriangle" />). A quad that kept both triangles is recorded as
///         <see cref="QuadFirst" /> then <see cref="QuadSecond" />; one that kept a single triangle as
///         <see cref="QuadAlone" />, without saying which half it kept.
///     </para>
///     <para>
///         The N-Gage port draws an opaque textured quad as one polygon (<see cref="NgageLevelFaces" />), which needs
///         this; nothing else reads it. A primitive whose recorded faces do not cover its triangles one to one gets no
///         entry, so a reader refuses it instead of the writer failing an export.
///     </para>
/// </remarks>
internal sealed class PsxPacketQuadTable
{
    /// <summary>A triangle face.</summary>
    internal const byte Triangle = 0;

    /// <summary>The first triangle of a quad, (v0, v2, v1); the next triangle is its <see cref="QuadSecond" />.</summary>
    internal const byte QuadFirst = 1;

    /// <summary>The second triangle of a quad, (v1, v2, v3).</summary>
    internal const byte QuadSecond = 2;

    /// <summary>The one triangle a quad kept when the writer dropped its other half as degenerate.</summary>
    internal const byte QuadAlone = 3;

    /// <summary>A face that added a triangle count no rule above explains; its primitive gets no entry.</summary>
    private const byte Unexplained = 0xFF;

    private readonly ConditionalWeakTable<ModelPrimitive, byte[]> _roles = new();

    /// <summary>Records the triangles one face added to the primitive being built.</summary>
    /// <param name="roles">The primitive's roles so far, in triangle order.</param>
    /// <param name="quad">Whether the face is a quad.</param>
    /// <param name="emittedTriangles">How many triangles the face added: none, one, or two for a quad.</param>
    internal static void Record(List<byte> roles, bool quad, int emittedTriangles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        switch (quad, emittedTriangles)
        {
            case (_, 0):
                return;
            case (false, 1):
                roles.Add(Triangle);
                return;
            case (true, 1):
                roles.Add(QuadAlone);
                return;
            case (true, 2):
                roles.Add(QuadFirst);
                roles.Add(QuadSecond);
                return;
            default:
                roles.Add(Unexplained);
                return;
        }
    }

    /// <summary>Keeps the roles of a primitive the writer just added.</summary>
    /// <param name="primitive">The primitive, or null when its faces emitted no triangle.</param>
    /// <param name="roles">The roles <see cref="Record" /> collected for it.</param>
    internal void Attach(ModelPrimitive? primitive, List<byte> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        if (primitive is null || primitive.TriangleCount != roles.Count || roles.Contains(Unexplained))
        {
            return;
        }

        _roles.AddOrUpdate(primitive, roles.ToArray());
    }

    /// <summary>The roles of a primitive's triangles, or null when the writer recorded none for it.</summary>
    /// <param name="primitive">A primitive of the document.</param>
    /// <returns>One role per triangle, or null.</returns>
    internal byte[]? Find(ModelPrimitive primitive) => _roles.TryGetValue(primitive, out var roles) ? roles : null;
}
