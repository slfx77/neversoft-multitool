// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Carries the corner sources of a PS1 v3 or v4 sprite primitive into a packet scene as two vertex streams.</summary>
/// <remarks>
///     <para>
///         A sprite primitive of a packet scene has four attributes: the packet colour and primitive flags every
///         packet primitive has, then the anchor (XYZ, with the corner's half-width in W) and the mate (XYZ, with one
///         in W) of each vertex, in the primitive's own space. The vertex positions stay the head-on bake, which
///         Shared's bounds, selection and collision read; the packet route draws from the two streams instead.
///     </para>
///     <para>
///         The expansion is established for v4 and for v3: Apocalypse's sprite handler is word for word
///         Spider-Man's, and its sprite vertices are the same 8-byte records. The stream semantics keep the names
///         they had when only v4 sprites were drawn.
///     </para>
/// </remarks>
internal static class PsxSpriteCornerStreams
{
    /// <summary>Identifies each vertex's anchor position, with its signed half-width as the fourth component.</summary>
    internal const string AnchorSemantic = "neversoft.psx.v4.sprite-anchor";

    /// <summary>Identifies each vertex's mate position, with one as the fourth component.</summary>
    internal const string MateSemantic = "neversoft.psx.v4.sprite-mate";

    /// <summary>The attributes of a sprite primitive: packet colour, primitive flags, anchor and mate.</summary>
    internal const int AttributeCount = 4;

    /// <summary>The anchor stream's place among the attributes.</summary>
    internal const int AnchorAttribute = 2;

    /// <summary>The mate stream's place among the attributes.</summary>
    internal const int MateAttribute = 3;

    private const int Components = 4;
    private const int TupleBytes = Components * sizeof(float);

    /// <summary>Whether a source revision's corner expansion is established: v3 and v4.</summary>
    /// <param name="revision">The source revision of a file or packet scene.</param>
    /// <returns>True for 3 and 4.</returns>
    internal static bool IsEstablishedRevision(ushort revision) => revision is 3 or 4;

    /// <summary>Whether an emitted primitive carries sprite corner sources.</summary>
    /// <param name="primitive">The emitted primitive.</param>
    /// <returns>True when the writer recorded what its vertices are expanded from.</returns>
    internal static bool HasSources(ModelPrimitive primitive) =>
        primitive.NativeMetadata.Exists(static metadata => metadata is PsxSpriteCornerMetadata);

    /// <summary>Whether a scene primitive declares the sprite streams by its attribute count.</summary>
    /// <param name="primitive">A packet scene's primitive.</param>
    /// <returns>True for four attributes; <see cref="Validate" /> then requires the exact streams.</returns>
    internal static bool IsDeclared(ScenePrimitive primitive) => primitive.Attributes.Count == AttributeCount;

    /// <summary>Checks that an emitted sprite primitive can be drawn by expanding every one of its vertices.</summary>
    /// <param name="primitive">The emitted primitive.</param>
    /// <param name="revision">The source revision of the packet scene being built.</param>
    /// <returns>A capability reason, or null for an ordinary primitive and for a complete v3 or v4 sprite primitive.</returns>
    /// <remarks>
    ///     The writer tags every primitive of a sprite mesh with the mesh's axis descriptor and records corner
    ///     sources only for a v3 or v4 file, so a primitive with that descriptor and no corner record either draws only
    ///     the mesh's ordinary positions or comes from a file of another revision. The record also carries the
    ///     writer's verdict on the item that draws the primitive, which covers a mesh of a file other than the
    ///     document's first.
    /// </remarks>
    internal static string? SourceReason(ModelPrimitive primitive, ushort revision)
    {
        var declared = primitive.NativeMetadata.OfType<PsxSpriteCornerMetadata>().ToArray();
        if (declared.Length == 0 &&
            !primitive.NativeMetadata.Exists(static metadata => metadata is PsxAxialBillboardMetadata))
        {
            return null;
        }

        if (!IsEstablishedRevision(revision))
        {
            return "Sprite corners are expanded only in a PSX v3 or v4 packet scene; this revision's sprites " +
                   "require their existing PSX presentation.";
        }

        if (declared.Length == 0)
        {
            return "A primitive of a sprite mesh has no record of what its corners are expanded from: it draws " +
                   "only the mesh's ordinary positions, or its file's revision is neither 3 nor 4. Both require the " +
                   "existing PSX presentation.";
        }

        if (declared.Length != 1)
        {
            return "A sprite primitive carries more than one record of what its corners are expanded from.";
        }

        if (declared[0].ItemRefusal is { } itemRefusal)
        {
            return itemRefusal;
        }

        var corners = declared[0].Corners;
        if (corners.Count != primitive.Vertices.Length)
        {
            return "A sprite primitive's corner sources must match its vertices one to one.";
        }

        for (var index = 0; index < corners.Count; index++)
        {
            if (corners[index] is not { } corner)
            {
                return $"Vertex {index} of a sprite primitive is an ordinary position; a primitive that mixes " +
                       "positions with sprite corners requires its existing PSX presentation.";
            }

            if (!IsFinite(corner.Anchor) || !IsFinite(corner.Mate) || !float.IsFinite(corner.HalfWidth) ||
                corner.Anchor == corner.Mate)
            {
                return $"Sprite corner {index} has no finite axis between its anchor and its mate.";
            }
        }

        return null;
    }

    /// <summary>Copies a sprite primitive's corner sources in emitted vertex order.</summary>
    /// <param name="primitive">The emitted primitive, after <see cref="SourceReason" /> has accepted it.</param>
    /// <param name="revision">The source revision of the packet scene being built.</param>
    /// <param name="token">Cancels each corner copy.</param>
    /// <returns>The anchor stream then the mate stream, or no stream for a primitive without corner sources.</returns>
    /// <exception cref="InvalidDataException">A vertex of a sprite primitive has no corner source.</exception>
    internal static SceneAttributeStream[] Copy(ModelPrimitive primitive, ushort revision, CancellationToken token)
    {
        if (!IsEstablishedRevision(revision) ||
            primitive.NativeMetadata.OfType<PsxSpriteCornerMetadata>().FirstOrDefault() is not { } metadata)
        {
            return [];
        }

        var count = primitive.Vertices.Length;
        if (metadata.Corners.Count != count)
        {
            throw new InvalidDataException("A PS1 sprite primitive lost the sources of its corners.");
        }

        var anchors = new byte[checked(count * TupleBytes)];
        var mates = new byte[checked(count * TupleBytes)];
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            var corner = metadata.Corners[index] ??
                         throw new InvalidDataException("A PS1 sprite corner lost its anchor and mate.");
            Write(anchors.AsSpan(index * TupleBytes), corner.Anchor, corner.HalfWidth);
            Write(mates.AsSpan(index * TupleBytes), corner.Mate, 1f);
        }

        return
        [
            new SceneAttributeStream("sprite-anchor", AnchorSemantic, SceneAttributeDomain.Vertex,
                SceneAttributeComponentType.Float32, Components, count, anchors),
            new SceneAttributeStream("sprite-mate", MateSemantic, SceneAttributeDomain.Vertex,
                SceneAttributeComponentType.Float32, Components, count, mates)
        ];
    }

    /// <summary>Validates a scene primitive's two sprite streams before native resource acquisition.</summary>
    /// <param name="primitive">A packet scene's primitive with four attributes.</param>
    /// <param name="token">Cancels corner validation.</param>
    /// <exception cref="InvalidDataException">
    ///     The third and fourth attributes are not the complete anchor and mate streams, or a corner has no finite
    ///     axis.
    /// </exception>
    internal static void Validate(ScenePrimitive primitive, CancellationToken token)
    {
        var count = primitive.Vertices.Count;
        if (primitive.Attributes.Count != AttributeCount ||
            !HasLayout(primitive.Attributes[AnchorAttribute], AnchorSemantic, count) ||
            !HasLayout(primitive.Attributes[MateAttribute], MateSemantic, count))
        {
            throw new InvalidDataException(
                "A PS1 sprite primitive requires complete Float32 sprite-anchor and sprite-mate streams after its packet streams.");
        }

        var anchors = primitive.Attributes[AnchorAttribute];
        var mates = primitive.Attributes[MateAttribute];
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            var anchor = Read(anchors.GetTupleBytes(index));
            var mate = Read(mates.GetTupleBytes(index));
            if (!IsFinite(anchor) || !IsFinite(mate) || mate.W is not 1f ||
                new Vector3(anchor.X, anchor.Y, anchor.Z) == new Vector3(mate.X, mate.Y, mate.Z))
            {
                throw new InvalidDataException(
                    "A PS1 sprite corner requires a finite anchor, half-width and mate, with the anchor apart from the mate.");
            }
        }
    }

    /// <summary>Checks the exact unconverted Float32 layout the sprite input slots read.</summary>
    private static bool HasLayout(SceneAttributeStream stream, string semantic, int count) =>
        stream.Semantic == semantic && stream.Domain == SceneAttributeDomain.Vertex &&
        stream.ComponentType == SceneAttributeComponentType.Float32 && stream.Components == Components &&
        stream.Count == count && stream.ByteStride == TupleBytes && !stream.Normalized &&
        stream.ColorSpace == SceneColorSpace.Unknown && stream.ColorSpaceProvenance == SceneValueProvenance.Unknown &&
        stream.ColorSpaceEvidence is null;

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFinite(Vector4 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);

    private static Vector4 Read(ReadOnlySpan<byte> bytes) => new(
        BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
        BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]), BinaryPrimitives.ReadSingleLittleEndian(bytes[12..]));

    private static void Write(Span<byte> destination, Vector3 position, float fourth)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination, position.X);
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], position.Y);
        BinaryPrimitives.WriteSingleLittleEndian(destination[8..], position.Z);
        BinaryPrimitives.WriteSingleLittleEndian(destination[12..], fourth);
    }
}
