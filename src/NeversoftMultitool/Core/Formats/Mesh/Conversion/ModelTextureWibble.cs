using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     PSX-era per-vertex UV motion retained alongside the static, frame-zero UV.
///     Velocities and frequency use the game's native fixed-point contract;
///     amplitudes are expressed in texels and phases select one of 16
///     quarter-turn offsets in the 64-sample sine table.
/// </summary>
public readonly record struct ModelTextureWibble(
    int UVelocity,
    int VVelocity,
    int Frequency,
    byte UAmplitude,
    byte UPhase,
    byte VAmplitude,
    byte VPhase,
    int TextureWidth,
    int TextureHeight)
{
    /// <summary>The face flag that gives a face its texture window, which a wibbled face needs to address its texture.</summary>
    private const ushort TextureWindowFlag = 0x0020;

    /// <summary>
    ///     The four record corners' base U texels of this corner's face, corner 0 in the low byte. The tile wrap moves
    ///     the four together, the fourth of a triangle included, so each corner carries its whole face.
    /// </summary>
    internal uint FaceUBases { get; init; }

    /// <summary>The four record corners' base V texels of this corner's face, corner 0 in the low byte.</summary>
    internal uint FaceVBases { get; init; }

    /// <summary>
    ///     The four record corners' U amplitude/phase bytes, corner 0 in the low byte, with the amplitude cleared when
    ///     the executable switches the item's U sine off.
    /// </summary>
    internal uint FaceUWaves { get; init; }

    /// <summary>The four record corners' V amplitude/phase bytes, with the amplitude cleared when the V sine is off.</summary>
    internal uint FaceVWaves { get; init; }

    /// <summary>Which of the face's four record corners this corner is.</summary>
    internal byte FaceSlot { get; init; }

    /// <summary>Whether the face is textured through a texture window (face flag 0x0020).</summary>
    internal bool FaceTextureWindow { get; init; }

    /// <summary>The face record M3d_PreprocessWibblyTextures evaluates for this corner.</summary>
    /// <returns>
    ///     The record, with the texture window's tiles taken from the texture's size by the THPS2 prototype's
    ///     texture-window rule rather than from the face texture word (see <see cref="PsxTextureWibbleClock" />).
    /// </returns>
    internal PsxTextureWibbleFace ToFace() => new((short)UVelocity, (short)VVelocity, Frequency, FaceUBases,
        FaceVBases, FaceUWaves, FaceVWaves, PsxRestTextureWibble.TileSize(TextureWidth),
        PsxRestTextureWibble.TileSize(TextureHeight));

    /// <summary>One corner's motion as the engine that loads the face runs it.</summary>
    /// <param name="version">The file version; v6 uses the ports' widened coordinate space.</param>
    /// <param name="face">The face whose record is read.</param>
    /// <param name="slot">The corner.</param>
    /// <param name="textureDimensions">The face's texture size in texels.</param>
    /// <param name="sineGate">The import's <see cref="PsxEngineProfile.WibbleSineGate" />.</param>
    /// <returns>The motion, or null when the face has no record for this corner.</returns>
    internal static ModelTextureWibble? FromFace(
        ushort version,
        PsxFace face,
        int slot,
        (int Width, int Height) textureDimensions,
        int? sineGate)
    {
        var wibble = face.TextureWibble;
        if (wibble == null || (uint)slot >= (uint)wibble.Vertices.Length)
        {
            return null;
        }

        var vertex = wibble.Vertices[slot];
        // The PC v6 renderer stores its base UVs in a fixed 512-coordinate
        // space and doubles only the scrolling term before converting the
        // 8.8 fixed-point result (SpideyPC.exe 0x0047619F-0x00476259).
        // Using the decoded texture's much smaller width/height here made the
        // live preview move several times too fast.
        var usesWidenedCoordinates = version == 0x06;
        // The zero flags are the ones the game's executable runs the item
        // with, so an axis whose sine the game never draws carries amplitude 0
        // here and only its scroll remains.
        var (zeroU, zeroV) = wibble.ZeroAmplitudes(sineGate);
        Span<byte> uBases = stackalloc byte[4];
        Span<byte> vBases = stackalloc byte[4];
        Span<byte> uWaves = stackalloc byte[4];
        Span<byte> vWaves = stackalloc byte[4];
        for (var corner = 0; corner < Math.Min(4, wibble.Vertices.Length); corner++)
        {
            var record = wibble.Vertices[corner];
            uBases[corner] = record.U;
            vBases[corner] = record.V;
            uWaves[corner] = zeroU ? (byte)(record.UAmplitudePhase & 0x0F) : record.UAmplitudePhase;
            vWaves[corner] = zeroV ? (byte)(record.VAmplitudePhase & 0x0F) : record.VAmplitudePhase;
        }

        var faceUBases = PsxTextureWibbleFace.Pack(uBases);
        var faceVBases = PsxTextureWibbleFace.Pack(vBases);
        var faceUWaves = PsxTextureWibbleFace.Pack(uWaves);
        var faceVWaves = PsxTextureWibbleFace.Pack(vWaves);
        return new ModelTextureWibble(
            usesWidenedCoordinates ? wibble.UVelocity * 2 : wibble.UVelocity,
            usesWidenedCoordinates ? wibble.VVelocity * 2 : wibble.VVelocity,
            wibble.Frequency,
            zeroU ? (byte)0 : (byte)(vertex.UAmplitudePhase >> 4),
            (byte)(vertex.UAmplitudePhase & 0x0F),
            zeroV ? (byte)0 : (byte)(vertex.VAmplitudePhase >> 4),
            (byte)(vertex.VAmplitudePhase & 0x0F),
            usesWidenedCoordinates ? 512 : Math.Max(textureDimensions.Width, 1),
            usesWidenedCoordinates ? 512 : Math.Max(textureDimensions.Height, 1))
        {
            FaceUBases = faceUBases,
            FaceVBases = faceVBases,
            FaceUWaves = faceUWaves,
            FaceVWaves = faceVWaves,
            FaceSlot = (byte)slot,
            FaceTextureWindow = face.IsTextured && (face.Flags & TextureWindowFlag) != 0
        };
    }
}
