// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Preserves the original PS1 packet domain independently of the portable linear fallback colors.</summary>
internal static class PsxV3PacketAttributes
{
    /// <summary>Identifies normalized byte packet RGBA without a transfer-function conversion.</summary>
    internal const string ColorSemantic = "neversoft.psx.v3.packet-color";
    /// <summary>Identifies authored textured, Gouraud and packet-valid flags in that order.</summary>
    internal const string FlagsSemantic = "neversoft.psx.v3.primitive-flags";

    private static string ColorSemanticFor(ushort revision) => revision == 4 ? "neversoft.psx.v4.packet-color" : ColorSemantic;
    private static string FlagsSemanticFor(ushort revision) => revision == 4 ? "neversoft.psx.v4.primitive-flags" : FlagsSemantic;

    /// <summary>Copies complete packet domains in exact emitted corner order.</summary>
    /// <param name="primitive">The admitted original primitive.</param>
    /// <param name="revision">The source revision identifying the retained packet attributes.</param>
    /// <param name="token">Cancels each corner copy.</param>
    /// <returns>
    ///     Packet color at attribute zero and primitive flags at attribute one; for a v3 or v4 sprite primitive, the
    ///     corner anchors and mates of <see cref="PsxSpriteCornerStreams" /> at attributes two and three.
    /// </returns>
    internal static SceneAttributeStream[] Copy(ModelPrimitive primitive, ushort revision, CancellationToken token)
    {
        var count = primitive.Vertices.Length;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, SceneAttributeStream.DefaultMaximumCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, SceneAttributeStream.DefaultMaximumBytes / 16);
        var colors = new byte[checked(count * 16)];
        var flags = new byte[checked(count * 12)];
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            var vertex = primitive.Vertices[index];
            var color = vertex.PsxPacketColor ?? throw new InvalidDataException("A PS1 packet corner lost its packet color.");
            Write(colors.AsSpan(index * 16), color.X, color.Y, color.Z, color.W);
            Write(flags.AsSpan(index * 12), vertex.PsxPrimitiveFlags.X, vertex.PsxPrimitiveFlags.Y,
                vertex.PsxPrimitiveFlags.Z);
        }
        return
        [
            new SceneAttributeStream("packet-color", ColorSemanticFor(revision), SceneAttributeDomain.Vertex,
                SceneAttributeComponentType.Float32, 4, count, colors),
            new SceneAttributeStream("primitive-flags", FlagsSemanticFor(revision), SceneAttributeDomain.Vertex,
                SceneAttributeComponentType.Float32, 3, count, flags),
            .. PsxSpriteCornerStreams.Copy(primitive, revision, token)
        ];
    }

    // Original PS1 integer texel addresses have already been mapped to half-texel centres.
    // An address past the image draws the image again where the GPU texture window can repeat it: Spider-Man
    // symblob.psx maps one 64-texel image from texel 15 to texel 79 around a closed surface. Past an image of
    // any other size the address may refer to adjacent VRAM page data.
    internal static bool IsAddressable(Vector2 uv, (int Width, int Height) image, bool repeatU, bool repeatV) =>
        (uv.X is > 0 and < 1 || (repeatU && float.IsFinite(uv.X) && RepeatsInTextureWindow(image.Width))) &&
        (uv.Y is > 0 and < 1 || (repeatV && float.IsFinite(uv.Y) && RepeatsInTextureWindow(image.Height)));

    // The window masks texel addresses in steps of eight texels, up to the 256-texel page.
    private static bool RepeatsInTextureWindow(int size) => size is 8 or 16 or 32 or 64 or 128 or 256;

    /// <summary>Recognizes complete opaque packet bytes and supported per-face flags without substituting portable colors.</summary>
    /// <param name="color">The original normalized packet color.</param>
    /// <param name="flags">The textured, Gouraud and packet-valid declarations.</param>
    /// <param name="textured">Whether the original emitted material binds a prepared image.</param>
    /// <returns>True for the strict unlit opaque packet domain.</returns>
    internal static bool IsSupported(Vector4? color, Vector3 flags, bool textured) =>
        color is { } value && IsComponent(value.X) && IsComponent(value.Y) && IsComponent(value.Z) && value.W is 1f &&
        flags.X == (textured ? 1f : 0f) && flags.Y is 0f or 1f && flags.Z is 1f;

    /// <summary>
    ///     Distinguishes flat colour words whose fourth byte leaves the GPU command the face flags select from Gouraud
    ///     palette indices, without guessing unknown modes.
    /// </summary>
    /// <param name="face">The original source face.</param>
    /// <param name="palette">The original optional normalized RGBs palette.</param>
    /// <returns>True only for complete ordinary modulated polygon declarations.</returns>
    /// <remarks>
    ///     ProcessPolys loads a flat face's colour word into the GTE, whose depth cue keeps the word's fourth byte as
    ///     the packet's command byte, and the tag writer ORs in the command the face flags select and, for a
    ///     semi-transparent face, the ABE bit. THPS1 (final 0x80087668, prototype 0x800556D8) and Apocalypse
    ///     (0x80082188) only OR. The THPS2 prototype (0x8009A084) clears the byte first, as the THPS2 final, THPS3,
    ///     THPS4, Spider-Man and Spider-Man 2 executables do, but its ProcessPolysFast only ORs (0x8009CDAC). A
    ///     byte holding no bit outside that command, zero included, so draws the command the flags select in each of
    ///     these builds: THPS1's skvans_t stores zero on all 149 of its faces.
    /// </remarks>
    internal static bool HasSupportedSourcePacket(PsxFace face, Vector4[]? palette)
    {
        var textureBits = face.Flags & PsxFaceFlags.TexturePayload;
        if (textureBits is not (0 or PsxFaceFlags.TexturePayload) ||
            face.IsQuad != ((face.Flags & PsxFaceFlags.TriangleBit) == 0) ||
            face.IsGouraud != ((face.Flags & PsxFaceFlags.Gouraud) != 0))
        {
            return false;
        }
        if (!face.IsGouraud)
        {
            // The face flag decides semi-transparency; such a face may store its command with or without the ABE bit.
            // A raw-texture bit, or the ABE bit on an opaque face, would change the draw where the byte is ORed.
            var command = 0x20 | (face.IsQuad ? 8 : 0) | (face.IsTextured ? 4 : 0) | (face.IsSemiTransparent ? 2 : 0);
            return (face.Mode & ~command) == 0;
        }
        // The fourth byte is the fourth RGBs index for Gouraud quads, not GPU raw-texture or ABE bits.
        return HasPaletteEntry(palette, face.R) && HasPaletteEntry(palette, face.G) &&
            HasPaletteEntry(palette, face.B) && (!face.IsQuad || HasPaletteEntry(palette, face.Mode));
    }

    /// <summary>Validates the separately owned streams before native resource acquisition.</summary>
    /// <param name="primitive">The immutable corner and triangle domain.</param>
    /// <param name="textured">Whether its retained material binds an image.</param>
    /// <param name="image">The bound image's size in texels; unused when untextured.</param>
    /// <param name="repeatU">Whether the bound sampler repeats across the image's width.</param>
    /// <param name="repeatV">Whether the bound sampler repeats across the image's height.</param>
    /// <param name="revision">The source revision declaring the expected packet attributes.</param>
    /// <param name="token">Cancels corner and triangle validation.</param>
    /// <remarks>
    ///     A v3 or v4 primitive may carry four attributes, and then only as a sprite primitive: its third and fourth
    ///     must be exactly the streams <see cref="PsxSpriteCornerStreams.Validate" /> accepts. A primitive of an
    ///     animated scene may carry a third, its surface-effect stream, which
    ///     <see cref="PsxPacketSurfaceEffects.ValidateAttribute" /> checks against the scene's table.
    /// </remarks>
    internal static void Validate(ScenePrimitive primitive, bool textured, (int Width, int Height) image, bool repeatU,
        bool repeatV, ushort revision, CancellationToken token)
    {
        var sprite = PsxSpriteCornerStreams.IsEstablishedRevision(revision) && PsxSpriteCornerStreams.IsDeclared(primitive);
        if (sprite)
        {
            PsxSpriteCornerStreams.Validate(primitive, token);
        }
        var surface = !sprite && PsxPacketSurfaceEffects.IsDeclared(primitive);
        if ((primitive.Attributes.Count != (surface ? 3 : 2) && !sprite) ||
            !HasLayout(primitive.Attributes[0], ColorSemanticFor(revision), 4, primitive.Vertices.Count) ||
            !HasLayout(primitive.Attributes[1], FlagsSemanticFor(revision), 3, primitive.Vertices.Count))
        {
            throw new InvalidDataException("The PS1 packet route requires complete Float32 packet-color and primitive-flag streams.");
        }
        var colors = primitive.Attributes[0];
        var flags = primitive.Attributes[1];
        for (var index = 0; index < primitive.Vertices.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (revision == 4 && textured &&
                !IsAddressable(primitive.Vertices[index].TexCoord, image, repeatU, repeatV))
            {
                throw new InvalidDataException("PSX v4 packet UVs exceed the resolved texture rectangle.");
            }
            if (!IsSupported(ReadColor(colors.GetTupleBytes(index)), ReadFlags(flags.GetTupleBytes(index)), textured))
            {
                throw new InvalidDataException("The PS1 packet color or textured/Gouraud/valid declaration is unsupported.");
            }
        }
        if (primitive.Indices.Count % 3 != 0)
        {
            throw new InvalidDataException("The PS1 packet route requires complete triangles.");
        }
        for (var index = 0; index < primitive.Indices.Count; index += 3)
        {
            token.ThrowIfCancellationRequested();
            var first = primitive.Indices[index];
            var second = primitive.Indices[index + 1];
            var third = primitive.Indices[index + 2];
            if ((uint)first >= (uint)colors.Count || (uint)second >= (uint)colors.Count || (uint)third >= (uint)colors.Count)
            {
                throw new InvalidDataException("A PS1 packet triangle refers outside its original corner domain.");
            }
            var firstFlags = flags.GetTupleBytes(first);
            if (!firstFlags.SequenceEqual(flags.GetTupleBytes(second)) || !firstFlags.SequenceEqual(flags.GetTupleBytes(third)) ||
                (ReadFlags(firstFlags).Y is 0f &&
                 (!colors.GetTupleBytes(first).SequenceEqual(colors.GetTupleBytes(second)) ||
                  !colors.GetTupleBytes(first).SequenceEqual(colors.GetTupleBytes(third)))))
            {
                throw new InvalidDataException("A PS1 packet triangle requires uniform primitive flags and a single color when flat-shaded.");
            }
        }
    }

    /// <summary>Checks the exact unconverted Float32 vertex layout expected by the declared native input slot.</summary>
    /// <param name="stream">The owned attribute descriptor.</param>
    /// <param name="semantic">The required application interpretation.</param>
    /// <param name="components">The exact component count per corner.</param>
    /// <param name="count">The original corner count.</param>
    /// <returns>True only for complete tightly packed source tuples without inferred color conversion.</returns>
    private static bool HasLayout(SceneAttributeStream stream, string semantic, int components, int count) =>
        stream.Semantic == semantic && stream.Domain == SceneAttributeDomain.Vertex &&
        stream.ComponentType == SceneAttributeComponentType.Float32 && stream.Components == components &&
        stream.Count == count && stream.ByteStride == components * 4 && !stream.Normalized &&
        stream.ColorSpace == SceneColorSpace.Unknown && stream.ColorSpaceProvenance == SceneValueProvenance.Unknown &&
        stream.ColorSpaceEvidence is null;

    /// <summary>Recognizes finite normalized packet components without clamping.</summary>
    /// <param name="value">The source component.</param>
    /// <returns>True for an unchanged value in the inclusive unit domain.</returns>
    private static bool IsComponent(float value) => float.IsFinite(value) && value is >= 0 and <= 1;

    /// <summary>Requires an actual opaque palette entry instead of the compatibility writer's missing-index fallback.</summary>
    /// <param name="palette">The original RGBs palette.</param>
    /// <param name="index">The original source index.</param>
    /// <returns>True only for a present finite opaque entry.</returns>
    private static bool HasPaletteEntry(Vector4[]? palette, byte index) => palette is not null && index < palette.Length &&
        IsComponent(palette[index].X) && IsComponent(palette[index].Y) && IsComponent(palette[index].Z) && palette[index].W is 1f;

    /// <summary>Reads one validated packed packet-color tuple without converting its components.</summary>
    /// <param name="bytes">The complete sixteen-byte tuple.</param>
    /// <returns>The original packet RGBA values.</returns>
    private static Vector4 ReadColor(ReadOnlySpan<byte> bytes) => new(
        BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
        BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]), BinaryPrimitives.ReadSingleLittleEndian(bytes[12..]));

    /// <summary>Reads one validated packed primitive-flag tuple.</summary>
    /// <param name="bytes">The complete twelve-byte tuple.</param>
    /// <returns>The original textured, Gouraud and valid declarations.</returns>
    private static Vector3 ReadFlags(ReadOnlySpan<byte> bytes) => new(
        BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
        BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]));

    /// <summary>Copies exact Float32 bits to the Shared attribute byte convention.</summary>
    /// <param name="destination">The preallocated complete tuple storage.</param>
    /// <param name="values">The original ordered source components.</param>
    private static void Write(Span<byte> destination, params ReadOnlySpan<float> values)
    {
        for (var index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(destination[(index * 4)..], values[index]);
        }
    }
}
