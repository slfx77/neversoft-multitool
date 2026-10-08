using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.CLI;

/// <summary>Captures one ordered CLI audio input after batch naming and output protection have completed.</summary>
/// <param name="InputPath">The original loose-file path used for deferred classification and companion lookup.</param>
/// <param name="OutputStem">The complete batch's planned stem for this input occurrence.</param>
/// <param name="OutputDirectory">The preflighted destination directory.</param>
/// <param name="SampleRate">The original command rate option, interpreted by the existing format adapter.</param>
/// <param name="MidiOptions">The MIDI dependencies captured before batch preflight.</param>
internal sealed record AudioCommandConversionRequest(string InputPath, string OutputStem,
    string OutputDirectory, int SampleRate, MidiRenderOptions MidiOptions);
