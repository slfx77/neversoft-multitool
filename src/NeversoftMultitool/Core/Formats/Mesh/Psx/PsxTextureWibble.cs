namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Per-face PSX/PC texture motion from tagged chunk 6. The engine evaluates
///     these values against its frame counter; the parser also applies each
///     vertex's base U/V as the deterministic static frame used by glTF.
///     Whether an axis draws its sine is not stored here: it depends on the
///     game's executable, so <see cref="ZeroAmplitudes" /> computes it from the
///     item's stored bytes and largest amplitudes.
/// </summary>
public sealed class PsxTextureWibble
{
    public required short UVelocity { get; init; }
    public required short VVelocity { get; init; }
    public required int Frequency { get; init; }

    /// <summary>The item's ZeroUAmplitudes byte as the file stores it (0 in every shipped file).</summary>
    public required bool StoredZeroUAmplitudes { get; init; }

    /// <summary>The item's ZeroVAmplitudes byte as the file stores it (0 in every shipped file).</summary>
    public required bool StoredZeroVAmplitudes { get; init; }

    /// <summary>
    ///     The largest U amplitude nibble over every face of the item, the
    ///     faces the reader sets aside included, as the engine's load-time
    ///     routine sees them.
    /// </summary>
    public required byte LargestUAmplitude { get; init; }

    /// <summary>The largest V amplitude nibble over every face of the item, set-aside faces included.</summary>
    public required byte LargestVAmplitude { get; init; }

    public required PsxTextureWibbleVertex[] Vertices { get; init; }

    /// <summary>
    ///     True for the widened Spider-Man PC/DC v6 geometry path, whose
    ///     renderer keeps the base UVs stored on the face. Its legacy byte
    ///     slots are non-authoritative placeholders or redundant copies beside
    ///     the amplitude/phase data.
    /// </summary>
    public bool UsesFaceTextureCoordinates { get; init; }

    /// <summary>
    ///     The zero-amplitude flags the engine runs this item with; the wibble
    ///     adds the sine on an axis only while its flag is clear.
    ///     <para>
    ///         With a gate, the game's executable sets both flags at load and
    ///         clears an axis when some corner of some face of the item reaches
    ///         the gate (M3dInit_FlagZeroWibbles; the gate is 6 or 2 by build,
    ///         see <see cref="PsxEngineProfile" />). Once an axis is on, every
    ///         corner's own amplitude is drawn.
    ///     </para>
    ///     <para>
    ///         Without a gate (an executable with no such routine, a port, or
    ///         no executable found) the stored bytes stand; they are 0 in every
    ///         shipped file, so every non-zero amplitude is drawn.
    ///     </para>
    /// </summary>
    /// <param name="sineGate">The import's <see cref="PsxEngineProfile.WibbleSineGate" />.</param>
    /// <returns>Whether the U and the V sine are switched off.</returns>
    internal (bool ZeroU, bool ZeroV) ZeroAmplitudes(int? sineGate)
    {
        return sineGate is { } gate
            ? (LargestUAmplitude < gate, LargestVAmplitude < gate)
            : (StoredZeroUAmplitudes, StoredZeroVAmplitudes);
    }
}
