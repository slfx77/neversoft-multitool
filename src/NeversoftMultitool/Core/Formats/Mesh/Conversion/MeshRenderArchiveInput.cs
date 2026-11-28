// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains one explicitly selected archive occurrence and its existing owner-relative companions for native capture.</summary>
/// <remarks>Selection and captured identity use O(N + total path length) time and retained space; subsequent reference lookup
/// is expected O(path length) after the existing index builds its original-object lookup.
/// Archive admission and decoding keep their existing format bounds. This owner does not extract files, recurse into
/// nested archives, choose duplicate paths, or change mesh/material admission. The caller drains all dependent reads
/// and native work before disposal; failed disposal remains retryable on this same owner.</remarks>
internal sealed class MeshRenderArchiveInput : IAsyncDisposable
{
    private readonly MediaInputOwner _inputs;
    private readonly ExploreArchiveEntryIndex _entryIndex;
    private bool _retired;

    /// <summary>Transfers an already selected source and its exact archive retirement owner.</summary>
    /// <param name="source">The borrowed original entry and companion resolver.</param>
    /// <param name="inputs">The archive owner, retained until capture and readers retire.</param>
    /// <param name="entryIndex">The captured original table and canonical physical source identity.</param>
    private MeshRenderArchiveInput(ArchiveAssetSource source, MediaInputOwner inputs, ExploreArchiveEntryIndex entryIndex)
    {
        Source = source;
        _inputs = inputs;
        _entryIndex = entryIndex;
    }

    /// <summary>Gets the original occurrence; it may be read only while this owner or its enclosing lease is retained.</summary>
    internal ArchiveAssetSource Source { get; }

    /// <summary>Returns the existing occurrence-qualified reference for this owner's exact selected input.</summary>
    /// <param name="source">The borrowed archive source being prepared for native capture.</param>
    /// <returns>The original physical source URI, captured table ordinal and logical path.</returns>
    /// <exception cref="ArgumentException">The filesystem or selected original entry belongs to another input.</exception>
    /// <exception cref="InvalidOperationException">The captured original entry name has changed.</exception>
    /// <exception cref="ObjectDisposedException">Retirement has begun, even if physical cleanup needs retry.</exception>
    internal AssetReference GetReference(ArchiveAssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_retired, this);
        if (!ReferenceEquals(source.Backend.FileSystem, Source.Backend.FileSystem) ||
            !ReferenceEquals(source.Entry, Source.Entry))
        {
            throw new ArgumentException("The archive source is not this retained capture input.", nameof(source));
        }
        return _entryIndex.GetReference(_entryIndex.GetOrdinal(source.Entry));
    }

    /// <summary>Opens one original archive using the existing reader and ordinary Models archive-family gate.</summary>
    /// <param name="path">The physical original archive path.</param>
    /// <param name="entryPath">The explicit full relative path, with either slash style.</param>
    /// <param name="strings">The command's captured diagnostic catalog.</param>
    /// <param name="cancellationToken">Cancels before opening and during selection, without canceling retirement.</param>
    /// <returns>The owned selection, which must outlive preparation and capture.</returns>
    /// <exception cref="ArgumentException">The selected path is not a nonempty relative asset path.</exception>
    /// <exception cref="NotSupportedException">The original archive or archive family is unsupported.</exception>
    /// <exception cref="FileNotFoundException">No exact path matches.</exception>
    /// <exception cref="InvalidDataException">More than one original occurrence matches.</exception>
    /// <exception cref="OperationCanceledException">Selection was canceled; failed cleanup remains attached for retry.</exception>
    internal static MeshRenderArchiveInput Open(string path, string entryPath, IStringCatalog strings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(strings);
        _ = NormalizeEntryPath(entryPath, strings);
        cancellationToken.ThrowIfCancellationRequested();
        var fileSystem = ArchiveFileSystem.TryOpen(path)
            ?? throw new NotSupportedException(strings.GetString("CLI.Console.MeshRender.ArchiveUnsupported"));
        return Adopt(fileSystem, entryPath, strings, cancellationToken);
    }

    /// <summary>Consumes an opened archive, including when selection is rejected or canceled.</summary>
    /// <param name="fileSystem">The exact caller-owned filesystem transferred at entry.</param>
    /// <param name="entryPath">The explicit full relative path; basename-only fallback is never used.</param>
    /// <param name="strings">The command's captured diagnostic catalog.</param>
    /// <param name="cancellationToken">Cancels before and between entry comparisons.</param>
    /// <returns>The same original entry object with its retained filesystem.</returns>
    /// <remarks>Unsuccessful admission retires the owner through the existing marked-retirement bridge. Cleanup failure
    /// never replaces the original exception or cancellation token; its unfinished owner remains reachable there.</remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Inputs transfer to the returned owner; RetireFailedAdmission disposes or retains them on every failure.")]
    internal static MeshRenderArchiveInput Adopt(IArchiveFileSystem fileSystem, string entryPath,
        IStringCatalog strings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        var inputs = new MediaInputOwner(new ExploreArchiveOwner(fileSystem));
        try
        {
            ArgumentNullException.ThrowIfNull(strings);
            var normalized = NormalizeEntryPath(entryPath, strings);
            cancellationToken.ThrowIfCancellationRequested();
            var backend = ArchiveAssetBackend.TryBorrow(fileSystem, includeCut: false, includeZip: true)
                ?? throw new NotSupportedException(strings.GetString("CLI.Console.MeshRender.ArchiveUnsupported"));
            var entryIndex = new ExploreArchiveEntryIndex(
                new Uri(Path.GetFullPath(fileSystem.ContainerPath)).AbsoluteUri, backend.Entries);
            ArchiveEntry? selected = null;
            for (var ordinal = 0; ordinal < entryIndex.Count; ordinal++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entryIndex.GetEntry(ordinal);
                if (!string.Equals(entry.FullName.Replace('\\', '/'), normalized, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (selected is not null)
                {
                    throw new InvalidDataException(strings.Format("CLI.Console.MeshRender.ArchiveEntryAmbiguous", entryPath));
                }
                selected = entry;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (selected is null)
            {
                throw new FileNotFoundException(strings.Format("CLI.Console.MeshRender.ArchiveEntryMissing", entryPath), entryPath);
            }
            return new MeshRenderArchiveInput(new ArchiveAssetSource(backend, selected), inputs, entryIndex);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [inputs], nameof(MeshRenderArchiveInput));
            throw;
        }
    }

    /// <summary>Takes ownership of a catalog-selected occurrence after its game-specific duplicate checks.</summary>
    /// <param name="source">The original entry and its owned root backend, transferred even if admission fails.</param>
    /// <param name="token">Cancels capture admission without interrupting cleanup.</param>
    /// <returns>The selected source and its original occurrence-qualified reference.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "The selected filesystem transfers to the result; failed admission retires or retains its owner.")]
    internal static MeshRenderArchiveInput Adopt(ArchiveAssetSource source, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Adopt(source, source.Backend.FileSystem, token);
    }

    /// <summary>Takes the selected occurrence and the owner of all packages needed to read it.</summary>
    internal static MeshRenderArchiveInput Adopt(ArchiveAssetSource source, IDisposable owner, CancellationToken token)
    {
        var fileSystem = source.Backend.FileSystem;
        var inputs = new MediaInputOwner(new ExploreArchiveOwner(owner));
        try
        {
            token.ThrowIfCancellationRequested();
            var entryIndex = new ExploreArchiveEntryIndex(
                new Uri(Path.GetFullPath(fileSystem.ContainerPath)).AbsoluteUri, source.Backend.Entries);
            _ = entryIndex.GetReference(entryIndex.GetOrdinal(source.Entry));
            token.ThrowIfCancellationRequested();
            return new MeshRenderArchiveInput(source, inputs, entryIndex);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [inputs], nameof(MeshRenderArchiveInput));
            throw;
        }
    }

    /// <summary>Validates a selector before archive admission, preserving ordinary virtual-path normalization.</summary>
    /// <param name="entryPath">The user-selected relative archive path.</param>
    /// <param name="strings">The command's captured diagnostic catalog.</param>
    /// <returns>The normalized nonempty full path.</returns>
    /// <exception cref="ArgumentException">The path is blank, rooted, traversing or otherwise invalid.</exception>
    internal static string NormalizeEntryPath(string entryPath, IStringCatalog strings)
    {
        ArgumentNullException.ThrowIfNull(strings);
        try
        {
            var normalized = AssetPath.Normalize(entryPath);
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                return normalized;
            }
        }
        catch (ArgumentException)
        {
            // Preserve a concise localized CLI rejection without opening any source.
        }
        throw new ArgumentException(strings.GetString("CLI.Console.MeshRender.InvalidArchiveEntry"), nameof(entryPath));
    }

    /// <summary>Releases the retained archive after its dependents drain; unsuccessful cleanup can be retried.</summary>
    /// <returns>Completion after physical source retirement, with no cancellation shortcut.</returns>
    public ValueTask DisposeAsync()
    {
        _retired = true;
        return _inputs.DisposeAsync();
    }
}
