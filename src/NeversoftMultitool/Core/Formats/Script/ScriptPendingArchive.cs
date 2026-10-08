using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Retains an opened container's original ancestor path and occurrence chain during script discovery.</summary>
/// <param name="FileSystem">The original filesystem already owned by the Explore lifetime.</param>
/// <param name="Path">The source-relative ancestor path, empty only for the root.</param>
/// <param name="Occurrence">The original ancestor ordinal chain, empty only for the root.</param>
internal sealed record ScriptPendingArchive(IArchiveFileSystem FileSystem, string Path, string Occurrence);
