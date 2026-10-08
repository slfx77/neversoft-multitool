using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool;

/// <summary>Captures whole-batch preflight inputs and naming without transferring the pane's source leases.</summary>
/// <param name="Entries">The original ordered parent rows.</param>
/// <param name="OutputDir">The captured output directory.</param>
/// <param name="VabSampleRate">The captured VAB rate.</param>
/// <param name="MidiOptions">The captured MIDI backend and sound-bank settings.</param>
/// <param name="OutputStems">The existing collision-safe output plan.</param>
internal sealed record AudioConverterTabConversionBatch(AudioFileEntry[] Entries, string OutputDir, int VabSampleRate,
    MidiRenderOptions MidiOptions, IReadOnlyList<string> OutputStems);
