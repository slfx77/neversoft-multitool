using NeversoftMultitool.Core.Formats.Audio.Gba;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Captures one audio conversion after discovery and batch output protection have completed.</summary>
/// <param name="Source">The exact borrowed source; its caller retains ownership until execution finishes.</param>
/// <param name="FileName">The original name used by compound carriers and companion lookup.</param>
/// <param name="AudioFormat">The existing format identifier resolved by the caller's discovery policy.</param>
/// <param name="OutputDirectory">The captured destination directory.</param>
/// <param name="OutputStem">The caller's complete-batch output stem, without an extension.</param>
/// <param name="SampleRate">The effective VAB, VAG or KVAG rate, or a selected GAX stored-sample rate; zero preserves the decoder default. GAX songs retain their hardware rate.</param>
/// <param name="MidiOptions">Captured MIDI rendering inputs, or the decoder's existing settings fallback.</param>
internal sealed record AudioConversionRequest(AssetSource Source, string FileName, string AudioFormat,
    string OutputDirectory, string OutputStem, int SampleRate = 0, MidiRenderOptions? MidiOptions = null)
{
    /// <summary>Already-read input bytes, borrowed without copying or rereading; null permits physical streaming overloads.</summary>
    /// <remarks>The caller must not mutate this payload during execution. Companion reads still use the original source.</remarks>
    public byte[]? Payload { get; init; }

    /// <summary>Retains the extensionless CLI input's complete-read and encoded byte-array size boundary before VAG decoding.</summary>
    /// <remarks>Unprepared VAG alone uses this policy; prepared bytes keep precedence and other formats ignore it.
    /// No extensionless alignment gate is added to conversion. The same owned cursor is reused for bounded decoding.</remarks>
    public bool RequireCompleteVagInput { get; init; }

    /// <summary>Optional bank sample identity or native XA channel number.</summary>
    /// <remarks>VAB uses one-based sparse indices; KAT, FSB3 and THAW XMA use zero-based sample ordinals; XA retains
    /// its original channel number without ordinal remapping or byte wrapping. Null retains whole-file conversion.
    /// Selected VAB samples retain Auto for nonpositive rates, and KAT retains authored rates. Other formats ignore
    /// this value; cues remain caller-owned.</remarks>
    public int? BankSampleIndex { get; init; }

    /// <summary>The optional independent MIDI sequence index, forwarded unchanged to the existing renderer.</summary>
    /// <remarks>Null retains the renderer's original sequence-selection policy. Other formats ignore this value.</remarks>
    public int? MidiSequenceIndex { get; init; }

    /// <summary>The exact GAX catalog row to render; null exports the complete catalog under the planned stem.</summary>
    public GbaGaxEntry? GaxEntry { get; init; }

    /// <summary>Optional discovered GAX wave sets borrowed for a selected stored sample instead of rescanning its ROM.</summary>
    /// <remarks>The caller must retain these immutable sets from the exact unmodified Payload or source ROM used by this request. Whole-catalog exports ignore them.</remarks>
    public IReadOnlyList<GbaGaxAudio.GaxWaveSet>? GaxWaveSets { get; init; }

    /// <summary>Optional discovered GAX song headers borrowed for a selected song instead of rescanning its ROM.</summary>
    /// <remarks>The caller must retain these immutable headers from the exact unmodified Payload or source ROM used by this request. Whole-catalog exports ignore them.</remarks>
    public IReadOnlyList<GbaGaxMusic.GaxSongHeader>? GaxSongHeaders { get; init; }
}
