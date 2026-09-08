using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThawAnimationManifest(
    string Source,
    string JoinedSha256,
    string Profile,
    string LoaderSha256,
    IReadOnlyDictionary<string, string> CallerSha256,
    int LanguageCode,
    IReadOnlyList<int?> ResourceKeys,
    int? SequenceIndex,
    int? Milliseconds,
    IReadOnlyList<ThawAnimationOriginal> Originals,
    ThawAnimationFile Animation,
    IReadOnlyList<ThawAnimationPoseExport> Poses,
    string Limitations);
