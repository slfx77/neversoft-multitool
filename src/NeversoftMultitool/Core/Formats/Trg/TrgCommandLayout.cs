namespace NeversoftMultitool.Core.Formats.Trg;

/// <summary>
///     How the argument words that follow a TRG command opcode are laid out, as
///     the engines' ExecuteCommandList and SkipCommand routines consume them.
/// </summary>
internal enum TrgCommandArgumentKind
{
    /// <summary>A fixed number of uint16 words (<see cref="TrgCommandLayout.Halfwords" />).</summary>
    Halfwords,

    /// <summary>One NUL-terminated string, padded to a 2-byte boundary.</summary>
    String,

    /// <summary>A string followed by three uint16 words (SetVisibilityByName, TextMessage).</summary>
    StringAndThreeHalfwords,

    /// <summary>Strings until an empty string (SetCheatRestarts).</summary>
    StringList,

    /// <summary>Align to 4, a uint32 checksum, then three uint16 words (BackgroundCreate).</summary>
    ChecksumAndThreeHalfwords,

    /// <summary>Align to 4, a uint32 checksum, then an int16 (GapPolyHit).</summary>
    ChecksumAndInt16,

    /// <summary>
    ///     The box loop: while the halfword at the read position is not 0x00FF,
    ///     align to 4 and read six int32 box bounds; then step past the 0x00FF.
    /// </summary>
    Boxes,

    /// <summary>Visible and in flags (two uint16 words), then the box loop.</summary>
    VisibilityAndBoxes,

    /// <summary>
    ///     SetVisibilityInBox as either engine generation wrote it: the visible
    ///     flag, then the in flag only when the data carries one, then the box loop.
    ///     The Apocalypse and early THPS1 executables read only the visible flag.
    /// </summary>
    VisibilityAndBoxesEitherGeneration,

    /// <summary>An int16 value, a uint16 count, align to 4, then count uint32 checksums.</summary>
    ValueAndChecksumList,

    /// <summary>
    ///     Zero-terminated uint16 runs; the payload ends where a run's zero is
    ///     followed by 0x00FF (CutSceneScript).
    /// </summary>
    HalfwordRuns
}

/// <summary>
///     The argument layout of one TRG command opcode.
/// </summary>
/// <param name="Kind">The argument grammar.</param>
/// <param name="Halfwords">Word count for <see cref="TrgCommandArgumentKind.Halfwords" />; zero otherwise.</param>
internal readonly record struct TrgCommandLayout(TrgCommandArgumentKind Kind, int Halfwords = 0)
{
    /// <summary>A layout of <paramref name="count" /> plain uint16 words.</summary>
    internal static TrgCommandLayout Words(int count)
    {
        return new TrgCommandLayout(TrgCommandArgumentKind.Halfwords, count);
    }

    /// <summary>A layout with no fixed word count.</summary>
    internal static TrgCommandLayout Of(TrgCommandArgumentKind kind)
    {
        return new TrgCommandLayout(kind);
    }
}
