using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Internal synchronous publication state; retains the decoded mono wave and unchanged reference-render metadata.</summary>
internal sealed record N64RomAudioPreparedRender(
    N64RomAudioEntry Entry,
    N64SoundToolsEffectPlayback Playback,
    short[] DecodedMono,
    N64SoundToolsEffectRenderPlan Plan,
    N64SfxCueReferencePlayback? CueReference,
    Pcm16WavLoop? WavLoop);
