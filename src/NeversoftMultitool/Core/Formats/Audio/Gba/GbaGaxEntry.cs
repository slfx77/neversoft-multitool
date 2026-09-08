namespace NeversoftMultitool.Core.Formats.Audio.Gba;

/// <summary>
///     One playable item inside a GAX Sound Engine ROM.
/// </summary>
/// <param name="Kind">Song or stored sample.</param>
/// <param name="Ordinal">Stable position in the catalog, the row's identity.</param>
/// <param name="SongIndex">Index into the song-header list, or -1 for a sample.</param>
/// <param name="BankIndex">The wave set's index, or -1 for a song.</param>
/// <param name="SampleIndex">The wave set's own one-based slot, or -1 for a song.</param>
/// <param name="Name">The stem the CLI writes, so both routes name a thing alike.</param>
/// <param name="Encoding">Human-readable encoding for the row's info column.</param>
/// <param name="SampleRate">Playback rate in Hz, or 0 when it is not known without rendering.</param>
/// <param name="DataSize">
///     Stored bytes for a sample; for a song, the note-data span is not
///     a meaningful size, so this is 0.
/// </param>
/// <param name="DurationSeconds">
///     Known only for stored samples; a song's length is a
///     property of its rendering, not of the ROM.
/// </param>
public readonly record struct GbaGaxEntry(
    GbaGaxEntryKind Kind,
    int Ordinal,
    int SongIndex,
    int BankIndex,
    int SampleIndex,
    string Name,
    string Encoding,
    int SampleRate,
    int DataSize,
    double? DurationSeconds);
