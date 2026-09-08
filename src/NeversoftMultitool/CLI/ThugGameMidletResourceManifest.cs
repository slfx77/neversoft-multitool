using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThugGameMidletResourceManifest(
    string Source,
    ThugGameMidletFile ResourceFile,
    IReadOnlyDictionary<int, string> ImageFiles,
    string MetadataFile,
    string Limitations);
