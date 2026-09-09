using JetBrains.Annotations;
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Compatibility facade for the shared Core transactional output writer.
/// </summary>
internal static class SourceSafeOutputFile
{
    internal static void RejectSourceAliases(
        string outputPath,
        params string?[] sourcePaths)
    {
        TransactionalOutputFile.RejectSourceAliases(outputPath, sourcePaths);
    }

    internal static void WriteTransactionally(
        string outputPath,
        IReadOnlyList<string?> sourcePaths,
        [InstantHandle] Action<string> writeTemporaryFile,
        CancellationToken cancellationToken = default)
    {
        TransactionalOutputFile.WriteTransactionally(
            outputPath, sourcePaths, writeTemporaryFile, cancellationToken);
    }

    internal static void WriteTransactionally(
        string outputPath,
        PreparedSources sources,
        [InstantHandle] Action<string> writeTemporaryFile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);
        TransactionalOutputFile.WriteTransactionally(
            outputPath, sources.Inner, writeTemporaryFile, cancellationToken);
    }

    /// <summary>
    ///     Captures the paths and contents of a fixed input batch once, avoiding
    ///     repeated directory-link resolution and pairwise file comparisons.
    ///     Callers must treat that source batch as immutable while exporting.
    /// </summary>
    internal static PreparedSources PrepareSources(IEnumerable<string?> sourcePaths,
        CancellationToken cancellationToken = default)
    {
        return new PreparedSources(sourcePaths, cancellationToken);
    }

    internal static void WriteAllTextTransactionally(
        string outputPath,
        string contents,
        IReadOnlyList<string?> sourcePaths,
        CancellationToken cancellationToken = default)
    {
        TransactionalOutputFile.WriteAllTextTransactionally(
            outputPath, contents, sourcePaths, cancellationToken);
    }

    internal sealed class PreparedSources
    {
        internal PreparedSources(IEnumerable<string?> sourcePaths, CancellationToken cancellationToken)
        {
            Inner = TransactionalOutputFile.PrepareSources(sourcePaths, cancellationToken);
        }

        internal TransactionalOutputFile.PreparedSources Inner { get; }

        internal void RejectAliases(string outputPath)
        {
            Inner.RejectAliases(outputPath);
        }
    }
}
