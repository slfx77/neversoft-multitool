using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     The existing isolated BFX/cue reference representation. Publication and source-path
///     protection belong to the caller; this result does not execute music or game state.
/// </summary>
internal sealed record N64RomAudioRenderResult(
    N64RomAudioEntry Entry,
    N64SoundToolsEffectPlayback Playback,
    N64SoundToolsRenderedEffect Rendered,
    N64SfxCueReferencePlayback? CueReference,
    Pcm16WavLoop? WavLoop);
