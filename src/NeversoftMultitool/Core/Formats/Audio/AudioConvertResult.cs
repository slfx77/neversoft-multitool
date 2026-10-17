namespace NeversoftMultitool.Core.Formats.Audio;

public sealed class AudioConvertResult
{
    public bool Success { get; init; }
    public int SamplesWritten { get; init; }
    public string? ErrorMessage { get; init; }
    public string? Notice { get; init; }

    /// <summary>The exact published path for a successfully selected FSB3 or THAW XMA sample; absent for other results.</summary>
    /// <remarks>Internal preview metadata preserves decoder-owned sample naming without changing public CLI output fields.</remarks>
    internal string? OutputPath { get; init; }

    /// <summary>Exact rendered mono frames after a single GAX row is published; absent for catalog exports and failures.</summary>
    internal long? PcmFrameCount { get; init; }

    /// <summary>Resolved output rate for a successfully published single GAX row; absent for other conversions.</summary>
    internal int? OutputSampleRate { get; init; }

    /// <summary>
    ///     Set when the file structurally is not the format its extension claims, so it was
    ///     passed over rather than failing. Extensions are shared across unrelated formats —
    ///     22 of the corpus's 35 <c>.seq</c> files are a Dreamcast "Sequencer File V1.0"
    ///     container, not a PSY-Q song — and a batch run should say so without reporting an
    ///     error it cannot act on.
    /// </summary>
    public bool Skipped { get; init; }
}
