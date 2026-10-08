namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Captures one audio conversion after discovery and batch output protection have completed.</summary>
/// <param name="Source">The exact borrowed source; its caller retains ownership until execution finishes.</param>
/// <param name="FileName">The original name used by compound carriers and companion lookup.</param>
/// <param name="AudioFormat">The existing format identifier resolved by the caller's discovery policy.</param>
/// <param name="OutputDirectory">The captured destination directory.</param>
/// <param name="OutputStem">The caller's complete-batch output stem, without an extension.</param>
/// <param name="SampleRate">The effective VAB, VAG or KVAG rate; zero preserves that decoder's automatic/default rate.</param>
/// <param name="MidiOptions">Captured MIDI rendering inputs, or the decoder's existing settings fallback.</param>
internal sealed record AudioConversionRequest(AssetSource Source, string FileName, string AudioFormat,
    string OutputDirectory, string OutputStem, int SampleRate = 0, MidiRenderOptions? MidiOptions = null)
{
    /// <summary>Already-read input bytes, borrowed without copying or rereading; null permits physical streaming overloads.</summary>
    /// <remarks>The caller must not mutate this payload during execution. Companion reads still use the original source.</remarks>
    public byte[]? Payload { get; init; }
}
