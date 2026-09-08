namespace NeversoftMultitool.Core.Formats.Audio;

internal sealed record MidiAudioManifest(
    string Source,
    string SourceSha256,
    string Library,
    string LibrarySha256,
    string SoundFont,
    string SoundFontSha256,
    FluidSynthMidiRenderer.Result Render,
    string PcmSha256,
    StandardMidiFile Midi,
    string Policy);
