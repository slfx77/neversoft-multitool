using System.Security.Cryptography;
using System.Text;
using JetBrains.Annotations;
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>
///     Installs a fully materialized output by replacing one directory entry
///     while conservatively protecting source files from path aliases.
/// </summary>
internal static class TransactionalOutputFile
{
    private const int ComparisonBufferSize = 64 * 1024;
    private const int TextBufferSize = 8192;
    private const int TextCharactersPerChunk = TextBufferSize / 4;

    /// <summary>Marks only unfinished Shared text-output cleanup, after its explicit retry has failed.</summary>
    internal const string TextRetirementDataKey = "TransactionalOutputFile.TextRetirement";

    /// <summary>Preserves the independent cleanup failure without replacing the original text-output error.</summary>
    internal const string TextCleanupFailureDataKey = "TransactionalOutputFile.TextCleanupFailure";

    internal static void RejectSourceAliases(
        string outputPath,
        params string?[] sourcePaths)
    {
        RejectSourceAliasesCore(outputPath, sourcePaths, CancellationToken.None);
    }

    internal static void RejectSourceAliases(string outputPath, IReadOnlyList<string?> sourcePaths,
        CancellationToken cancellationToken)
        => RejectSourceAliasesCore(outputPath, sourcePaths, cancellationToken);

    private static void RejectSourceAliasesCore(
        string outputPath, IReadOnlyList<string?> sourcePaths, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(sourcePaths);

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var fullOutputPath = ResolveReplacementEntryPath(outputPath);
        foreach (var sourcePath in sourcePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                continue;
            }

            var fullSourcePath = ResolveReplacementEntryPath(sourcePath);
            if (string.Equals(fullOutputPath, fullSourcePath, comparison) ||
                ExistingFilesHaveIdenticalContents(fullOutputPath, fullSourcePath, cancellationToken))
            {
                throw new InvalidDataException(
                    "output path aliases, or is byte-identical to, a protected source file");
            }
        }
    }

    internal static void WriteTransactionally(
        string outputPath,
        IReadOnlyList<string?> sourcePaths,
        [InstantHandle] Action<string> writeTemporaryFile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        WriteTransactionallyCore(outputPath,
            path => RejectSourceAliasesCore(path, sourcePaths, cancellationToken), writeTemporaryFile,
            cancellationToken: cancellationToken);
    }

    internal static void WriteTransactionally(
        string outputPath,
        PreparedSources sources,
        [InstantHandle] Action<string> writeTemporaryFile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);
        WriteTransactionallyCore(outputPath, sources.RejectAliases, writeTemporaryFile,
            cancellationToken: cancellationToken);
    }

    /// <summary>Publishes one output while retaining its sibling stage behind any unfinished writer owner.</summary>
    /// <param name="outputPath">The destination entry, checked against protected input paths before publication.</param>
    /// <param name="sourcePaths">Protected input paths with the same alias and content checks as ordinary transactions.</param>
    /// <param name="writeTemporaryFile">Synchronous writer receiving the exact generated sibling-stage path.</param>
    /// <param name="cancellationToken">Cancels before writing or replacing the destination.</param>
    /// <exception cref="Exception">
    /// The writer, publication, or cleanup fails. Failed retirement carries the exact retained owner in exception data.
    /// </exception>
    internal static void WriteTransactionallyOwned(
        string outputPath,
        IReadOnlyList<string?> sourcePaths,
        [InstantHandle] Action<string> writeTemporaryFile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        WriteTransactionallyCore(outputPath,
            path => RejectSourceAliasesCore(path, sourcePaths, cancellationToken), writeTemporaryFile,
            owningProfile: true, cancellationToken: cancellationToken);
    }

    /// <summary>Retains an owning sibling stage with the extension required by an external format writer.</summary>
    /// <param name="outputPath">The destination checked against protected source entries.</param>
    /// <param name="sourcePaths">Protected input paths whose original alias checks are retained.</param>
    /// <param name="writeTemporaryFile">Writer receiving the generated dot-prefixed GUID stage.</param>
    /// <param name="temporaryExtension">A dot followed by ASCII letters or digits, such as .blend.</param>
    /// <param name="cancellationToken">Cancels before writing or replacing the destination.</param>
    /// <exception cref="ArgumentException">The requested stage extension is invalid.</exception>
    /// <exception cref="Exception">Writing, publication, or cleanup fails; pending retirement retains the exact stage.</exception>
    internal static void WriteTransactionallyOwned(
        string outputPath,
        IReadOnlyList<string?> sourcePaths,
        [InstantHandle] Action<string> writeTemporaryFile,
        string temporaryExtension,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryExtension);
        if (temporaryExtension.Length < 2 || temporaryExtension[0] != '.' ||
            temporaryExtension.Skip(1).Any(static character => !char.IsAsciiLetterOrDigit(character)))
        {
            throw new ArgumentException("Temporary extension must contain a dot followed by ASCII letters or digits.",
                nameof(temporaryExtension));
        }

        WriteTransactionallyCore(outputPath,
            path => RejectSourceAliasesCore(path, sourcePaths, cancellationToken), writeTemporaryFile,
            owningProfile: true, temporaryExtension: temporaryExtension, cancellationToken: cancellationToken);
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

    /// <summary>Applies the existing alias/publication gates and cleans up or transfers the exact sibling stage.</summary>
    /// <param name="outputPath">The requested destination entry.</param>
    /// <param name="rejectAliases">Existing source-path policy checked before writing and before replacement.</param>
    /// <param name="writeTemporaryFile">Writer receiving the generated stage path.</param>
    /// <param name="cancellationToken">Cancels admitted work before destination replacement.</param>
    /// <param name="owningProfile">Whether unfinished writer retirement must retain the stage instead of deleting it.</param>
    /// <param name="temporaryExtension">Optional validated external-writer extension; null retains the ordinary stage name.</param>
    /// <exception cref="Exception">An admission, writer, publication, or cleanup operation fails.</exception>
    private static void WriteTransactionallyCore(string outputPath, [InstantHandle] Action<string> rejectAliases,
        [InstantHandle] Action<string> writeTemporaryFile, bool owningProfile = false,
        string? temporaryExtension = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writeTemporaryFile);
        cancellationToken.ThrowIfCancellationRequested();
        rejectAliases(outputPath);

        // Pin the resolved parent path before placing the sibling temporary
        // file. Retargeting a caller-supplied directory link later cannot
        // redirect either cleanup or the final replacement.
        var fullOutputPath = ResolveReplacementEntryPath(outputPath);
        var directory = Path.GetDirectoryName(fullOutputPath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new InvalidDataException("output path has no parent directory");
        }

        Directory.CreateDirectory(directory);

        var temporaryPath = Path.Combine(
            directory,
            temporaryExtension is null
                ? $".{Path.GetFileName(fullOutputPath)}.{Guid.NewGuid():N}.tmp"
                : $".{Guid.NewGuid():N}.tmp{temporaryExtension}");
        var retainTemporary = false;
        Exception? primaryFailure = null;
        try
        {
            try
            {
                writeTemporaryFile(temporaryPath);
            }
            catch (Exception failure) when (owningProfile &&
                                           failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable pending)
            {
                failure.Data[StreamingMediaProcess.RetirementDataKey] =
                    new MediaInputOwner(pending, new TransactionalTemporaryFile(temporaryPath));
                retainTemporary = true;
                throw;
            }
            cancellationToken.ThrowIfCancellationRequested();

            // This second ordinary-use check narrows the window in which a
            // linked path could change. It is not a hostile-race guarantee.
            rejectAliases(fullOutputPath);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullOutputPath, true);
        }
        catch (Exception failure)
        {
            primaryFailure = failure;
            throw;
        }
        finally
        {
            if (!retainTemporary)
            {
                try
                {
                    CleanupTemporaryFile(temporaryPath, owningProfile);
                }
                catch (Exception cleanupFailure) when (owningProfile && temporaryExtension is not null &&
                                                       primaryFailure is not null)
                {
                    primaryFailure.Data["TransactionalOutputFile.CleanupFailure"] = cleanupFailure;
                    primaryFailure.Data[StreamingMediaProcess.RetirementDataKey] =
                        cleanupFailure.Data[StreamingMediaProcess.RetirementDataKey];
                }
            }
        }
    }

    /// <summary>Deletes an unretained stage, preserving legacy cleanup or attaching the owning cleanup prerequisite.</summary>
    /// <param name="temporaryPath">The exact generated sibling-stage path.</param>
    /// <param name="owningProfile">Whether a failed delete must retain a retryable owner in exception data.</param>
    /// <exception cref="Exception">Deletion fails; owning cleanup records the owner before preserving the same error.</exception>
    private static void CleanupTemporaryFile(string temporaryPath, bool owningProfile)
    {
        if (!owningProfile)
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
            return;
        }

        var owner = new TransactionalTemporaryFile(temporaryPath);
        try
        {
            // This exact-file owner performs synchronous deletion and returns a completed ValueTask.
            owner.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception failure)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
            throw;
        }
    }

    /// <summary>Publishes complete text through Shared staging with the existing source policy and Move semantics.</summary>
    /// <param name="outputPath">The destination directory entry, resolved before staging.</param>
    /// <param name="contents">Fully materialized text encoded as strict UTF-8 without a byte-order mark.</param>
    /// <param name="sourcePaths">Protected original paths checked before work and immediately before publication.</param>
    /// <param name="cancellationToken">Cancels encoding, staging and publication; no check follows a successful Move.</param>
    /// <exception cref="Exception">The original validation, encoding, I/O or cancellation failure propagates.</exception>
    /// <remarks>Only an 8 KiB encoding buffer is added. Failed cleanup owns the output stream and exact sibling
    /// stage, never the already materialized text's original source. Generic path and external writers are unchanged.</remarks>
    internal static void WriteAllTextTransactionally(
        string outputPath,
        string contents,
        IReadOnlyList<string?> sourcePaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(sourcePaths);
        cancellationToken.ThrowIfCancellationRequested();
        RejectSourceAliasesCore(outputPath, sourcePaths, cancellationToken);
        // Keep the same resolved parent even if the caller's directory link changes while the stage is written.
        var fullOutputPath = ResolveReplacementEntryPath(outputPath);
        ExecuteTextOutputWithRetirement(() => StagedStreamExport.WriteGeneratedAsync(
            fullOutputPath,
            (output, token) => WriteTextAsync(output, contents, token),
            StagedStreamPublicationPolicy.Move,
            overwrite: true,
            validateBeforePublish: () => RejectSourceAliasesCore(fullOutputPath, sourcePaths, cancellationToken),
            cancellationToken: cancellationToken));
    }

    /// <summary>Runs one text-stage task and retries its marked output cleanup before ordinary caller reporting.</summary>
    /// <param name="operation">The complete borrowed-text staging task; it transfers no source ownership.</param>
    /// <exception cref="Exception">The exact original failure propagates, with retained output cleanup if retry fails.</exception>
    /// <remarks>Shared cleanup yields before releasing its owners. A synchronous GUI caller must not block
    /// that continuation on its own context or scheduler. Only this text-stage task is queued when required,
    /// following AssetInputRetirement's existing synchronous cleanup policy.</remarks>
    internal static void ExecuteTextOutputWithRetirement([InstantHandle] Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        try
        {
            if (SynchronizationContext.Current is null && TaskScheduler.Current == TaskScheduler.Default)
            {
                operation().GetAwaiter().GetResult();
            }
            else
            {
                Task.Run(operation).GetAwaiter().GetResult();
            }
        }
        catch (Exception failure)
        {
            if (StagedStreamExport.GetOutputRetirement(failure) is { } outputRetirement)
            {
                var owner = new MediaInputOwner(outputRetirement);
                try
                {
                    AssetInputRetirement.RetireOwner(owner);
                }
                catch (Exception cleanupFailure)
                {
                    failure.Data[TextCleanupFailureDataKey] = cleanupFailure;
                    failure.Data[TextRetirementDataKey] = owner;
                    // Existing Texture and CLI hosts can retain the same output-only owner before normalizing errors.
                    failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
                }
            }
            throw;
        }
    }

    /// <summary>Finds only text cleanup that still needs an owning host after the explicit retry failed.</summary>
    /// <param name="failure">The original completed text-stage failure.</param>
    /// <returns>The exact retained output owner, or null when ordinary failure reporting is safe.</returns>
    internal static IAsyncDisposable? GetPendingTextRetirement(Exception failure) =>
        failure.Data[TextRetirementDataKey] as IAsyncDisposable;

    /// <summary>Encodes borrowed complete text through one bounded buffer without closing the Shared-owned stream.</summary>
    /// <param name="output">The writable sibling stage owned by Shared.</param>
    /// <param name="contents">Original complete text, borrowed for this synchronous facade's duration.</param>
    /// <param name="cancellationToken">Cancels between encoding chunks and during each output write.</param>
    /// <returns>Completion after every encoded byte has been written; Shared flushes and closes before Move.</returns>
    /// <exception cref="EncoderFallbackException">The text contains an invalid UTF-16 sequence.</exception>
    /// <exception cref="Exception">The original output or cancellation failure propagates.</exception>
    private static async Task WriteTextAsync(Stream output, string contents, CancellationToken cancellationToken)
    {
        var encoder = new UTF8Encoding(false, true).GetEncoder();
        var buffer = new byte[TextBufferSize];
        var remaining = contents.AsMemory();
        bool completed;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var characters = Math.Min(remaining.Length, TextCharactersPerChunk);
            encoder.Convert(remaining.Span[..characters], buffer.AsSpan(), characters == remaining.Length,
                out var consumed, out var written, out completed);
            remaining = remaining[consumed..];
            if (written != 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, written), cancellationToken).ConfigureAwait(false);
            }
        } while (!completed || !remaining.IsEmpty);
    }

    private static bool ExistingFilesHaveIdenticalContents(
        string firstPath,
        string secondPath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(firstPath) || !File.Exists(secondPath))
        {
            return false;
        }

        using var first = OpenForComparison(firstPath);
        using var second = OpenForComparison(secondPath);
        if (first.Length != second.Length)
        {
            return false;
        }

        var firstBuffer = new byte[ComparisonBufferSize];
        var secondBuffer = new byte[ComparisonBufferSize];
        var remaining = first.Length;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = checked((int)Math.Min(remaining, ComparisonBufferSize));
            first.ReadExactly(firstBuffer.AsSpan(0, length));
            second.ReadExactly(secondBuffer.AsSpan(0, length));
            if (!firstBuffer.AsSpan(0, length).SequenceEqual(
                    secondBuffer.AsSpan(0, length)))
            {
                return false;
            }

            remaining -= length;
        }

        return true;
    }

    private static FileStream OpenForComparison(string path)
    {
        return new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            ComparisonBufferSize,
            FileOptions.SequentialScan);
    }

    private static string ResolveReplacementEntryPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        var fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName))
        {
            throw new InvalidDataException("source/output path has no file-name entry");
        }

        return Path.Combine(ResolveDirectoryLinks(directory), fileName);
    }

    private static string ResolveDirectoryLinks(string directoryPath, int depth = 0)
    {
        const int maximumLinkDepth = 40;
        if (depth > maximumLinkDepth)
        {
            throw new InvalidDataException(
                $"directory path exceeds {maximumLinkDepth} symbolic-link/junction resolutions");
        }

        var fullPath = Path.GetFullPath(directoryPath);
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root))
        {
            throw new InvalidDataException("directory path has no filesystem root");
        }

        var resolved = root;
        var segments = fullPath[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            var candidate = Path.Combine(resolved, segment);
            var info = new DirectoryInfo(candidate);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                resolved = candidate;
                continue;
            }

            var target = info.ResolveLinkTarget(true);
            resolved = target == null
                ? candidate
                : ResolveDirectoryLinks(target.FullName, depth + 1);
        }

        return Path.GetFullPath(resolved);
    }

    internal sealed class PreparedSources
    {
        private readonly HashSet<(long Length, string Hash)> _contents = [];
        private readonly HashSet<long> _lengths = [];

        private readonly HashSet<string> _resolvedPaths = new(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal);

        internal PreparedSources(IEnumerable<string?> sourcePaths, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(sourcePaths);
            foreach (var path in sourcePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                var resolved = ResolveReplacementEntryPath(path);
                if (!_resolvedPaths.Add(resolved) || !File.Exists(resolved))
                {
                    continue;
                }

                using var source = OpenForComparison(resolved);
                var fingerprint = Fingerprint(source);
                _contents.Add(fingerprint);
                _lengths.Add(fingerprint.Length);
            }
        }

        internal void RejectAliases(string outputPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
            var resolved = ResolveReplacementEntryPath(outputPath);
            var aliases = _resolvedPaths.Contains(resolved);
            if (!aliases && File.Exists(resolved))
            {
                using var output = OpenForComparison(resolved);
                aliases = _lengths.Contains(output.Length) && _contents.Contains(Fingerprint(output));
            }

            if (aliases)
            {
                throw new InvalidDataException("output path aliases, or is byte-identical to, a protected source file");
            }
        }

        private static (long Length, string Hash) Fingerprint(Stream stream)
        {
            return (stream.Length, Convert.ToHexString(SHA256.HashData(stream)));
        }
    }
}
