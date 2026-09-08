namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>
///     One script entry discovered in an archive. The source retains its exact
///     filesystem/entry identity, while the full virtual display name prevents
///     equal basenames in different directories or nested archives from collapsing.
/// </summary>
internal sealed record ScriptAssetCandidate(
    AssetSource Source,
    string DisplayName,
    ScriptAssetKind Kind);
