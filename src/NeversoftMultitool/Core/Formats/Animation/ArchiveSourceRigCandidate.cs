namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     One selectable skeleton inside an archive. The source
///     retains the exact backend/entry identity; <see cref="DisplayName" /> is
///     the full virtual path and therefore does not collapse same-named entries
///     in different directories or nested containers.
/// </summary>
internal sealed record ArchiveSourceRigCandidate(
    ArchiveAssetSource Source,
    string DisplayName);
