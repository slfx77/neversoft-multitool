using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Internal synchronous publication state retaining catalog-owned encoded input and unchanged reference-render metadata.</summary>
internal sealed record N64RomAudioPreparedRender(
    N64RomAudioEntry Entry,
    N64SoundToolsEffectPlayback Playback,
    ReadOnlyMemory<byte> EncodedMono,
    int DecodedSampleFrameCount,
    N64SoundToolsEffectRenderPlan Plan,
    N64SfxCueReferencePlayback? CueReference,
    Pcm16WavLoop? WavLoop);
