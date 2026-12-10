// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>How many faces of an N-Gage level the route draws, and how many it leaves out or draws with a doubt.</summary>
/// <param name="Drawn">Opaque faces with records.</param>
/// <param name="PolygonQuads">Opaque textured quads drawn as one polygon.</param>
/// <param name="Untextured">Opaque untextured faces.</param>
/// <param name="SemiTransparent">Semi-transparent faces, left out.</param>
/// <param name="DoubleSided">Drawn faces whose material is double-sided (face bit 0x200), culled like every face.</param>
/// <param name="LoneQuadHalves">Quads the writer kept one triangle of, drawn as that triangle.</param>
internal readonly record struct NgageLevelFaceCounts(int Drawn, int PolygonQuads, int Untextured, int SemiTransparent,
    int DoubleSided, int LoneQuadHalves);

/// <summary>
///     The per-triangle face records the N-Gage level route's pixel stage reads by primitive id, built from an admitted
///     PSX v4 packet scene and the writer's quad table (<see cref="PsxPacketQuadTable" />).
/// </summary>
/// <remarks>
///     <para>
///         A record holds its face's corners in the port's ring order v1, v0, v2, v3 (0x490D10 stores the vertex
///         pointers at 0x91D6E8 as v1, v0, v2, v3): positions in the primitive's own space, integer texel coordinates
///         relative to the bound image, and packet bytes. A textured face keeps only R, its intensity; an untextured
///         face keeps R, G and B with corner v0's G and B cleared, as the main face routine clears them (0x408094).
///         Both triangles of a quad share the quad's record; the role says which triangle is drawn.
///     </para>
///     <para>
///         Layout, 28 words (seven float4): the four corners as x, y, z, 1; then per corner u | v &lt;&lt; 16 as signed
///         16-bit texels; then per corner R | G &lt;&lt; 8 | B &lt;&lt; 16; then flags, corner count, role and zero.
///     </para>
///     <para>
///         Semi-transparent primitives get no records: the route leaves them out by name until their 12-bit blends
///         are drawn. Every opaque textured face takes the fast path (0x490F90-0x490FCC); a primitive whose texture is
///         not a 4-bit or 8-bit CLUT page, or whose colour key the port may draw otherwise than the decoder, gets no
///         records either and is left out by name (<see cref="NgageClutKeys" />).
///     </para>
/// </remarks>
internal sealed class NgageLevelFaces
{
    /// <summary>The words of one record.</summary>
    internal const int RecordWords = 28;

    /// <summary>The face is textured.</summary>
    internal const uint TexturedFlag = 1;

    /// <summary>The face's packet is gouraud: intensity or colour per corner.</summary>
    internal const uint GouraudFlag = 2;

    /// <summary>An opaque textured quad, interpolated over its whole ring as one polygon.</summary>
    internal const uint PolygonFlag = 4;

    /// <summary>A flat textured face, whose fast path starts U and V with the 0x5F000 bias.</summary>
    internal const uint FlatUvFlag = 8;

    private readonly Dictionary<(int Mesh, int Primitive), int> _first;

    private NgageLevelFaces(uint[] records, Dictionary<(int Mesh, int Primitive), int> first,
        NgageLevelFaceCounts counts, NgageKeyCounts keys, IReadOnlyList<string> notDrawn)
    {
        Records = records;
        _first = first;
        Counts = counts;
        Keys = keys;
        NotDrawn = notDrawn;
    }

    /// <summary>The records, <see cref="RecordWords" /> words each, primitive after primitive.</summary>
    internal uint[] Records { get; }

    /// <summary>The faces drawn, left out and drawn with a doubt.</summary>
    internal NgageLevelFaceCounts Counts { get; }

    /// <summary>The colour-key census, with the textured faces left out for their key.</summary>
    internal NgageKeyCounts Keys { get; }

    /// <summary>What the route leaves out of the port's picture, by name.</summary>
    internal IReadOnlyList<string> NotDrawn { get; }

    /// <summary>The first record of a primitive, or null when it is not drawn (semi-transparent, or left out for its key).</summary>
    /// <param name="mesh">The scene mesh.</param>
    /// <param name="primitive">The primitive within it.</param>
    /// <returns>The record index of its first triangle, or null.</returns>
    internal int? FirstRecord(int mesh, int primitive) => _first.TryGetValue((mesh, primitive), out var first) ? first : null;

    /// <summary>The level's frame clear as the port draws it (<see cref="NgageRasterArithmetic.Backdrop" />), as linear RGB.</summary>
    /// <param name="scene">The admitted scene.</param>
    /// <returns>The clear, or null when the level names none.</returns>
    internal static Vector3? Backdrop(SharedModelDocument scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.ExtrasJson is null)
        {
            return null;
        }

        using var extras = JsonDocument.Parse(scene.ExtrasJson);
        if (!extras.RootElement.TryGetProperty(PsxSceneSky.BackdropKey, out var value) ||
            !value.TryGetUInt32(out var rgb) || rgb > 0xFFFFFF)
        {
            return null;
        }

        var shown = NgageRasterArithmetic.Backdrop(rgb);
        return new Vector3(Linear((shown >> 16) & 255), Linear((shown >> 8) & 255), Linear(shown & 255));
    }

    /// <summary>Builds the records of an admitted N-Gage level scene, or says why the route cannot draw it.</summary>
    /// <param name="source">The parsed document the scene was adapted from (or the subset of it that was adapted).</param>
    /// <param name="scene">The scene <see cref="PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview" /> admitted.</param>
    /// <param name="reason">Why the scene is refused, or null.</param>
    /// <param name="token">Cancels between primitives.</param>
    /// <returns>The records, or null with a reason.</returns>
    internal static NgageLevelFaces? TryCreate(ModelDocument source, SharedModelDocument scene, out string? reason,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(scene);
        reason = Refusal(source, scene, token);
        if (reason is not null)
        {
            return null;
        }

        var native = (PsxNativeSource)source.NativeSource!;
        var records = new List<uint>();
        var first = new Dictionary<(int Mesh, int Primitive), int>();
        var imageSizes = new Dictionary<int, (int Width, int Height)>();
        var keyFacts = new Dictionary<int, NgageClutKeyFacts>();
        var libraries = new Dictionary<byte[], PsxLibraryIndex?>();
        var keys = new NgageKeyCensus();
        var tally = new Tally();
        for (var mesh = 0; mesh < scene.Meshes.Count; mesh++)
        {
            for (var index = 0; index < scene.Meshes[mesh].Primitives.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var primitive = scene.Meshes[mesh].Primitives[index];
                var roles = mesh < source.Meshes.Count && index < source.Meshes[mesh].Primitives.Count
                    ? native.PacketQuads.Find(source.Meshes[mesh].Primitives[index])
                    : null;
                if (roles is null || roles.Length != primitive.Indices.Count / 3)
                {
                    reason = "An N-Gage level primitive has no record of which triangles are quads.";
                    return null;
                }

                var faces = roles.Count(static role => role != PsxPacketQuadTable.QuadSecond);
                if (primitive.MaterialIndex is not { } materialIndex)
                {
                    reason = "An N-Gage level primitive has no material.";
                    return null;
                }

                var material = scene.Materials[materialIndex];
                if (PsxPacketBlend.IsDeclared(material))
                {
                    tally.SemiTransparent += faces;
                    continue;
                }

                (int Width, int Height)? image = null;
                if (material.Texture is { } binding)
                {
                    if (!imageSizes.TryGetValue(binding.ImageIndex, out var size))
                    {
                        size = ImageSize(scene.Images[binding.ImageIndex]);
                        imageSizes[binding.ImageIndex] = size;
                    }

                    image = size;
                    var facts = KeyFacts(source, source.Meshes[mesh].Primitives[index], size, keyFacts, libraries, keys);
                    if (facts.Doubt != NgageKeyDoubt.None)
                    {
                        keys.LeaveOut(facts.Doubt, faces);
                        continue;
                    }
                }

                tally.DoubleSided += material.DoubleSided ? faces : 0;
                first[(mesh, index)] = records.Count / RecordWords;
                reason = Append(records, primitive, roles, image, tally);
                if (reason is not null)
                {
                    return null;
                }
            }
        }

        var counts = new NgageLevelFaceCounts(tally.Drawn, tally.PolygonQuads, tally.Untextured, tally.SemiTransparent,
            tally.DoubleSided, tally.LoneQuadHalves);
        return new NgageLevelFaces([.. records], first, counts, keys.Counts, NotDrawnFor(counts, keys.Counts, native));
    }

    /// <summary>Judges the colour key of a textured primitive's texture, once per document texture.</summary>
    private static NgageClutKeyFacts KeyFacts(ModelDocument source, ModelPrimitive primitive, (int Width, int Height) size,
        Dictionary<int, NgageClutKeyFacts> known, Dictionary<byte[], PsxLibraryIndex?> libraries, NgageKeyCensus keys)
    {
        var texture = primitive.MaterialIndex >= 0 && primitive.MaterialIndex < source.Materials.Count
            ? source.Materials[primitive.MaterialIndex].TextureIndex
            : null;
        if (texture is not { } index)
        {
            return new NgageClutKeyFacts(NgageKeyDoubt.Unread, 0, 0);
        }

        if (!known.TryGetValue(index, out var facts))
        {
            var origins = ((PsxNativeSource)source.NativeSource!).TextureOrigins.Find(index);
            facts = NgageClutKeys.Read(origins, size, libraries);
            known[index] = facts;
            keys.Texture(facts);
        }

        return facts;
    }

    /// <summary>The scene-wide reasons the route cannot draw a scene the PS1 admission took.</summary>
    private static string? Refusal(ModelDocument source, SharedModelDocument scene, CancellationToken token)
    {
        if (source.NativeSource is not PsxNativeSource { File.Version: 4 })
        {
            return "The N-Gage level route draws PSX v4 documents.";
        }

        if (PsxSceneSky.SkyNodes(scene).Contains(true))
        {
            return "An N-Gage level registers no background layer, so a sky node is not part of the port's picture.";
        }

        if (PsxPacketSurfaceEffects.ReadScene(scene, token) is not null)
        {
            return "Running pulses and wibbles need the port's tick rate, which was not identified (thunk 0x80000212).";
        }

        return scene.Meshes.SelectMany(static mesh => mesh.Primitives).Any(PsxSpriteCornerStreams.IsDeclared)
            ? "The port's sprite-corner expansion was not read."
            : null;
    }

    /// <summary>Appends the records of one opaque primitive's triangles.</summary>
    /// <returns>Why the primitive cannot be recorded, or null.</returns>
    private static string? Append(List<uint> records, ScenePrimitive primitive, byte[] roles,
        (int Width, int Height)? image, Tally tally)
    {
        var colors = primitive.Attributes[0];
        var flags = primitive.Attributes[1];
        var indices = primitive.Indices;
        var ring = new int[4];
        for (var triangle = 0; triangle < roles.Length; triangle++)
        {
            var role = roles[triangle];
            var at = triangle * 3;
            int count;
            switch (role)
            {
                case PsxPacketQuadTable.Triangle or PsxPacketQuadTable.QuadAlone:
                    // (v0, v2, v1) stored; the ring is v1, v0, v2.
                    Ring(ring, indices[at + 2], indices[at], indices[at + 1], indices[at + 1]);
                    count = 3;
                    break;
                case PsxPacketQuadTable.QuadFirst when triangle + 1 < roles.Length &&
                                                       roles[triangle + 1] == PsxPacketQuadTable.QuadSecond:
                    // Then (v1, v2, v3): the ring is v1, v0, v2, v3.
                    Ring(ring, indices[at + 2], indices[at], indices[at + 1], indices[at + 5]);
                    if (!Same(primitive, colors, indices[at + 3], ring[0]) || !Same(primitive, colors, indices[at + 4], ring[2]))
                    {
                        return "The two triangles of an N-Gage quad do not share their corners.";
                    }

                    count = 4;
                    break;
                case PsxPacketQuadTable.QuadSecond when triangle > 0 && roles[triangle - 1] == PsxPacketQuadTable.QuadFirst:
                    // The first half wrote the quad's record; the second repeats it with its own role.
                    records.AddRange(records.GetRange(records.Count - RecordWords, RecordWords - 2));
                    records.Add(role);
                    records.Add(0);
                    continue;
                default:
                    return "An N-Gage level primitive's quad record is out of step with its triangles.";
            }

            var textured = image is not null;
            var gouraud = ReadFloat(flags.GetTupleBytes(ring[1]), 1) == 1f;
            var flag = (textured ? TexturedFlag : 0u) | (gouraud ? GouraudFlag : 0u) |
                       (textured && count == 4 ? PolygonFlag : 0u) | (textured && !gouraud ? FlatUvFlag : 0u);
            for (var corner = 0; corner < 4; corner++)
            {
                var position = primitive.Vertices[ring[Math.Min(corner, count - 1)]].Position;
                records.Add(BitConverter.SingleToUInt32Bits(position.X));
                records.Add(BitConverter.SingleToUInt32Bits(position.Y));
                records.Add(BitConverter.SingleToUInt32Bits(position.Z));
                records.Add(BitConverter.SingleToUInt32Bits(1f));
            }

            for (var corner = 0; corner < 4; corner++)
            {
                var vertex = ring[Math.Min(corner, count - 1)];
                if (image is not { } size)
                {
                    records.Add(0);
                }
                else if (TexelWord(primitive.Vertices[vertex].TexCoord, size) is { } word)
                {
                    records.Add(word);
                }
                else
                {
                    return "An N-Gage texel coordinate is not a whole texel of its image.";
                }
            }

            for (var corner = 0; corner < 4; corner++)
            {
                if (PacketBytes(colors.GetTupleBytes(ring[Math.Min(corner, count - 1)])) is not { } rgb)
                {
                    return "An N-Gage packet colour is not a byte per channel.";
                }

                records.Add(rgb & KeptChannels(textured, gouraud, corner, role));
            }

            records.Add(flag);
            records.Add((uint)count);
            records.Add(role);
            records.Add(0);
            tally.Drawn++;
            tally.PolygonQuads += (flag & PolygonFlag) != 0 ? 1 : 0;
            tally.Untextured += textured ? 0 : 1;
            tally.LoneQuadHalves += role == PsxPacketQuadTable.QuadAlone ? 1 : 0;
        }

        return null;
    }

    /// <summary>Names what the route leaves out of the port's picture, and the doubts it draws with.</summary>
    private static List<string> NotDrawnFor(NgageLevelFaceCounts counts, NgageKeyCounts keys, PsxNativeSource native)
    {
        var lines = new List<string>();
        if (counts.SemiTransparent != 0)
        {
            lines.Add(Invariant($"Semi-transparent faces ({counts.SemiTransparent}): the port's 12-bit blends are not drawn yet"));
        }

        lines.Add("Fog: the port's depth cue moves far colours toward a far colour whose source was not read");
        lines.Add("Ordering: depth decides what covers what; the port paints by its ordering table");
        lines.Add("Subdivision of large faces and the near clip were not read: a face reaching past the view's near plane is left out whole");
        if (counts.DoubleSided != 0)
        {
            lines.Add(Invariant($"Double-sided faces ({counts.DoubleSided}): how the port draws face bit 0x200 was not read; they are culled like every face"));
        }

        if (keys.LaterKeyFaces != 0)
        {
            lines.Add(Invariant($"Faces whose texture uses a second key entry of its CLUT ({keys.LaterKeyFaces}): the port's fast path keys only the first 0x0000 entry (0x471CC4, 0x471D90), and whether its unread palette loader writes later keys as 0x0000 is not known"));
        }

        if (keys.BlackAheadFaces != 0)
        {
            lines.Add(Invariant($"Faces whose texture uses a key or black entry with a black entry before the CLUT's first key, or no key ({keys.BlackAheadFaces}): which entry the port's fast path keys depends on whether its unread palette loader sets bit 15 on raw black"));
        }

        if (keys.MarkedKeyFaces != 0)
        {
            lines.Add(Invariant($"Faces whose CLUT's first key entry carries bit 15 ({keys.MarkedKeyFaces}): whether the port's unread palette loader keys 0xFC1F is not known"));
        }

        if (keys.UnreadFaces != 0)
        {
            lines.Add(Invariant($"Textured faces whose CLUT and texels could not be read again, or whose texture is not a 4-bit or 8-bit CLUT page ({keys.UnreadFaces}): their colour key cannot be checked"));
        }

        if (counts.LoneQuadHalves != 0)
        {
            lines.Add(Invariant($"Quads with one degenerate half ({counts.LoneQuadHalves}): each is drawn as its other triangle; an untextured gouraud one keeps G and B at every corner, as which corner is v0 is not known"));
        }

        if (native.File.ColourPulses.Count != 0 ||
            native.File.Meshes.Any(static mesh => mesh.Faces.Any(static face => face.TextureWibble is not null)))
        {
            lines.Add("Colour pulses and texture wibbles show as stored: the port's tick rate was not identified");
        }

        lines.Add("Not drawn: the far-face fade (TRG 0xC8), the 0x4085C0 corner path, item CLUT tints and white flash, and the mesh LOD chain");
        lines.Add("The interactive Levels and Models viewer keeps its PS1 presentation in this batch; it moves to this route in a later batch");
        return lines;
    }

    /// <summary>Sets the four ring slots.</summary>
    private static void Ring(int[] ring, int first, int second, int third, int fourth)
    {
        ring[0] = first;
        ring[1] = second;
        ring[2] = third;
        ring[3] = fourth;
    }

    /// <summary>The packet channels a corner keeps.</summary>
    /// <remarks>
    ///     A textured face reads R alone (0x497688, 0x4970F8). The main face routine clears G and B of the packet's first
    ///     colour word, corner v0's (0x408094), and stores the other corners' words unmasked (0x4094A8-0x4094C8). A flat
    ///     face draws its first word, so it draws (R, 0, 0). Which corner a quad's lone triangle keeps as v0 is not known,
    ///     so a gouraud lone half keeps all three channels (named in <see cref="NotDrawn" />).
    /// </remarks>
    private static uint KeptChannels(bool textured, bool gouraud, int corner, byte role) =>
        textured || !gouraud || (corner == 1 && role != PsxPacketQuadTable.QuadAlone) ? 0x0000FFu : 0xFFFFFFu;

    /// <summary>Whether two stored corners are the same corner: position, texel coordinate and packet colour.</summary>
    private static bool Same(ScenePrimitive primitive, SceneAttributeStream colors, int a, int b) =>
        primitive.Vertices[a].Position == primitive.Vertices[b].Position &&
        primitive.Vertices[a].TexCoord == primitive.Vertices[b].TexCoord &&
        colors.GetTupleBytes(a).SequenceEqual(colors.GetTupleBytes(b));

    /// <summary>Recovers a corner's integer texel from the writer's half-texel centre, (u + 0.5) / width.</summary>
    /// <returns>u | v &lt;&lt; 16 as signed 16-bit texels, or null when the coordinate is not a whole texel.</returns>
    private static uint? TexelWord(Vector2 coordinate, (int Width, int Height) size)
    {
        var u = coordinate.X * size.Width - 0.5f;
        var v = coordinate.Y * size.Height - 0.5f;
        var whole = (MathF.Round(u), MathF.Round(v));
        if (MathF.Abs(u - whole.Item1) > 1e-3f || MathF.Abs(v - whole.Item2) > 1e-3f ||
            whole.Item1 is < short.MinValue or > short.MaxValue || whole.Item2 is < short.MinValue or > short.MaxValue)
        {
            return null;
        }

        return (ushort)(short)whole.Item1 | ((uint)(ushort)(short)whole.Item2 << 16);
    }

    /// <summary>Reads a packet colour tuple as bytes, R | G &lt;&lt; 8 | B &lt;&lt; 16.</summary>
    /// <returns>The bytes, or null when a channel is not a whole byte over 255.</returns>
    private static uint? PacketBytes(ReadOnlySpan<byte> tuple)
    {
        var rgb = 0u;
        for (var channel = 0; channel < 3; channel++)
        {
            var value = ReadFloat(tuple, channel) * 255f;
            var whole = MathF.Round(value);
            if (MathF.Abs(value - whole) > 0.01f || whole is < 0 or > 255)
            {
                return null;
            }

            rgb |= (uint)whole << (8 * channel);
        }

        return rgb;
    }

    /// <summary>Reads one little-endian float of a tuple.</summary>
    private static float ReadFloat(ReadOnlySpan<byte> tuple, int component) =>
        BinaryPrimitives.ReadSingleLittleEndian(tuple[(component * 4)..]);

    /// <summary>Reads an admitted image's size from its PNG header, without copying the image.</summary>
    private static (int Width, int Height) ImageSize(SceneImage image)
    {
        var png = image.LegacyContent;
        if (png.Length < 24 || !png.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            throw new InvalidDataException("An admitted PS1 image is not a PNG.");
        }

        return (BinaryPrimitives.ReadInt32BigEndian(png[16..]), BinaryPrimitives.ReadInt32BigEndian(png[20..]));
    }

    /// <summary>Converts one display channel to linear light, as <see cref="PsxSceneSky.Backdrop" /> does.</summary>
    private static float Linear(uint channel)
    {
        var value = channel / 255f;
        return value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>The running counts while records are built.</summary>
    private sealed class Tally
    {
        internal int Drawn;
        internal int PolygonQuads;
        internal int Untextured;
        internal int SemiTransparent;
        internal int DoubleSided;
        internal int LoneQuadHalves;
    }
}
