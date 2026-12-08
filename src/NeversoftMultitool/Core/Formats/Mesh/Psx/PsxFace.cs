namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     A face (primitive) in a PSX mesh. Can be a triangle or quad.
/// </summary>
public sealed class PsxFace
{
    public ushort Flags { get; init; }
    public bool IsQuad { get; init; }
    public bool IsTextured { get; init; }
    public bool IsGouraud { get; init; }
    public bool IsSemiTransparent { get; init; }

    /// <summary>
    ///     Bit 9 (0x200): double-sided / disable backface culling. The engine
    ///     backface-culls every face whose bit 9 is clear
    ///     (M3dAsm_ProcessPolys @0x80099B04) — so exported materials must be
    ///     single-sided unless this bit is set, or viewers render back faces
    ///     the game never shows (skin through sleeves etc.).
    /// </summary>
    public bool IsDoubleSided => (Flags & 0x0200) != 0;

    /// <summary>
    ///     Bits 7-8 (0x180): the GPU ABR blend rate, shifted into TPAGE bits
    ///     21-22 by the renderer (M3dAsm_ProcessPolys @0x80099C5C /
    ///     face_flag_semantics.md §3b) and only meaningful when the face is
    ///     semi-transparent (bit 6 sets ABE): 0 = 0.5×Back + 0.5×Front
    ///     (average), 1 = Back + Front (additive), 2 = Back − Front
    ///     (subtractive), 3 = Back + 0.25×Front. For opaque faces bit 7 is
    ///     the loader's draw-enable toggle instead, so the rate reads 0.
    ///     Corpus survey: 62.5% of
    ///     semi-transparent faces are rate 0, 24.7% rate 1, 10.1% rate 2,
    ///     2.7% rate 3.
    /// </summary>
    public int BlendRate => IsSemiTransparent ? (Flags & 0x0180) >> 7 : 0;

    public uint Index0 { get; init; }
    public uint Index1 { get; init; }
    public uint Index2 { get; init; }
    public uint Index3 { get; init; }
    public uint NormalIndex { get; init; }

    /// <summary>
    ///     Raw per-face collision/surface flags stored immediately after the
    ///     face normal index. This is distinct from <see cref="Flags" />, which
    ///     controls the PSX render primitive. The same collision word is carried
    ///     in THPS3's RenderWare BSP per-triangle side table.
    /// </summary>
    public ushort CollisionFlags { get; init; }

    public byte R { get; init; }
    public byte G { get; init; }
    public byte B { get; init; }
    public byte Mode { get; init; }
    public uint TextureHash { get; init; }

    /// <summary>
    ///     True when the face's texture index points past its file's texture checksum table. The engine does not
    ///     bound that index, so such a face names no texture; <see cref="TextureHash" /> then holds 0 only as a
    ///     placeholder, not checksum 0.
    /// </summary>
    public bool TextureIndexOutOfRange { get; init; }

    /// <summary>
    ///     The texture checksum this face binds, or null when it binds none (no texture payload, or an index past
    ///     the table). Checksum 0 is an ordinary identifier, never "no texture".
    /// </summary>
    public uint? TextureId => IsTextured && !TextureIndexOutOfRange ? TextureHash : null;
    public byte U0 { get; init; }
    public byte V0 { get; init; }
    public byte U1 { get; init; }
    public byte V1 { get; init; }
    public byte U2 { get; init; }
    public byte V2 { get; init; }
    public byte U3 { get; init; }
    public byte V3 { get; init; }

    /// <summary>
    ///     Texture scrolling/wibble metadata when this face is covered by a
    ///     tag-6 animation record. PS1 faces take their base static frame from
    ///     <see cref="PsxTextureWibbleVertex.U" /> and
    ///     <see cref="PsxTextureWibbleVertex.V" />; PC/DC v6 faces retain the
    ///     widened coordinates authored in the face payload instead.
    /// </summary>
    public PsxTextureWibble? TextureWibble { get; internal set; }

    /// <summary>
    ///     Whether every corner the face draws (three for a triangle, four for a quad) stored, as its own texture
    ///     coordinate, the base texel its wibble record gives that corner, so that the coordinates
    ///     <see cref="ApplyTextureWibble" /> leaves on the face are the ones a game that never runs the wibble shows.
    ///     True for a face without a record and for the v6 ports, whose faces keep their own coordinates.
    /// </summary>
    /// <remarks>
    ///     A face that animates its texture (flag bit 5) keeps the file's own coordinates texture-local at load
    ///     (ParsePSX, Spider-Man final 0x80074E84-0x80074F58), and only the wibble routine rewrites them, from the
    ///     record's base. In the Spider-Man final files whose wibbles never run (expscorp, items) every wibbled corner
    ///     stores its base, as do ring, firering, firedome, expgrnd, fire and torch.
    /// </remarks>
    internal bool StoredCoordinatesMatchWibbleBase { get; private set; } = true;

    internal PsxTextureCoordinate[] TextureCoordinates { get; init; } =
    [
        default,
        default,
        default,
        default
    ];

    internal PsxTextureCoordinate GetTextureCoordinate(int slot)
    {
        return TextureCoordinates[slot];
    }

    internal void ApplyTextureWibble(PsxTextureWibble wibble)
    {
        // A second record on the face compares with the first one's base, which equals the face's own coordinates
        // only when the first comparison held.
        var matches = TextureWibble is null || StoredCoordinatesMatchWibbleBase;
        TextureWibble = wibble;
        if (wibble.UsesFaceTextureCoordinates)
        {
            StoredCoordinatesMatchWibbleBase = matches;
            return;
        }

        var drawnCorners = IsQuad ? 4 : 3;
        for (var slot = 0; slot < Math.Min(TextureCoordinates.Length, wibble.Vertices.Length); slot++)
        {
            var vertex = wibble.Vertices[slot];
            var stored = TextureCoordinates[slot];
            matches &= slot >= drawnCorners || (stored.U == vertex.U && stored.V == vertex.V);
            TextureCoordinates[slot] = new PsxTextureCoordinate(vertex.U, vertex.V);
        }

        StoredCoordinatesMatchWibbleBase = matches;
    }
}
