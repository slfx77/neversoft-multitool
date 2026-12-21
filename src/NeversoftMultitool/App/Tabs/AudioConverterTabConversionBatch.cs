using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool;

/// <summary>Captures whole-batch preflight inputs and naming without transferring the pane's source leases.</summary>
/// <param name="Entries">The original ordered parent rows.</param>
/// <param name="OutputDir">The captured output directory.</param>
/// <param name="VabSampleRate">The captured VAB rate.</param>
/// <param name="MidiOptions">The captured MIDI backend and sound-bank settings.</param>
/// <param name="OutputStems">The existing collision-safe output plan.</param>
/// <param name="CaptureInputFailure">Passes original failures to the shared action owner before normalization.</param>
internal sealed record AudioConverterTabConversionBatch(AudioFileEntry[] Entries, string OutputDir, int VabSampleRate,
    MidiRenderOptions MidiOptions, IReadOnlyList<string> OutputStems, Action<Exception> CaptureInputFailure)
{
    /// <summary>Gets the frozen complete parent catalog for input protection, including unchecked rows.</summary>
    public IReadOnlyList<AudioFileEntry> SourceCatalog { get; init; } = Entries;

    /// <summary>Optional selected VAB members by the frozen batch row ordinal.</summary>
    internal IReadOnlyDictionary<int, IReadOnlySet<VabMemberIdentity>> VabMembers { get; init; } =
        new Dictionary<int, IReadOnlySet<VabMemberIdentity>>();
}
