using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThugGameMidletEmbeddedAudioManifest(
    string Source,
    ThugGameMidletEmbeddedAudio Audio,
    string Notes);
