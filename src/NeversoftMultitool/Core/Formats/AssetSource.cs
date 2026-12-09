namespace NeversoftMultitool.Core.Formats;

/// <summary>
///     Abstraction over where an asset's bytes and companion files come from. Lets
///     converters across every tab (Mesh, Audio, Texture, Bitmap, Video) work
///     uniformly whether the asset is a file on disk or an entry inside an
///     archive (WAD/PRE/PKR/PAK/...) with no temp-extraction step.
///     Companion lookups default to flat basename matching; filesystem sources
///     additionally search sibling subdirectories (TEX/, SKE/, Textures/, ...).
/// </summary>
public abstract class AssetSource
{
    /// <summary>Friendly identifier for logs and UI (e.g. path or "archive.wad::entry.psx").</summary>
    public abstract string DisplayName { get; }

    /// <summary>Basename of the asset entry, including compound extension (e.g. "skater.psx").</summary>
    public abstract string EntryName { get; }

    /// <summary>
    ///     Real disk path backing this source, or null if it's archive-backed.
    ///     A few legacy consumers still need the original path (e.g. to drive their
    ///     own discovery). New code should prefer the byte-reading APIs.
    /// </summary>
    public virtual string? FileSystemPath => null;

    /// <summary>Read the asset bytes.</summary>
    public abstract byte[] ReadBytes();

    /// <summary>Opens an independent read-only cursor, using streaming when the source provides it.</summary>
    /// <param name="cancellationToken">Cancels opening; use the same job token for subsequent asynchronous reads.</param>
    /// <returns>A caller-disposed stream. This compatibility fallback materializes <see cref="ReadBytes"/>.</returns>
    /// <remarks>Callers retain the source owner or BrowserLease through stream disposal. Opening a stream does not acquire ownership of an archive.</remarks>
    /// <exception cref="OperationCanceledException">Opening was canceled.</exception>
    public virtual Stream OpenRead(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = ReadBytes();
        cancellationToken.ThrowIfCancellationRequested();
        return new MemoryStream(bytes, writable: false);
    }

    /// <summary>Cheap existence check for a companion by basename. No bytes read.</summary>
    public abstract bool CompanionExists(string nameWithExtension);

    /// <summary>Read companion bytes by exact basename, or null if missing.</summary>
    public abstract byte[]? TryReadCompanion(string nameWithExtension);

    /// <summary>Reads one exact path relative to this asset's owning directory, with no basename or ancestor fallback.</summary>
    /// <param name="relativePath">A child path using either separator; rooted, empty and traversal segments are refused.</param>
    /// <returns>The original bytes, or null when unsupported, absent, invalid or ambiguous under case-insensitive matching.</returns>
    /// <remarks>Custom sources must explicitly implement this ownership contract. The default never delegates to a
    /// potentially archive-wide basename resolver. Callers retain the original source lease throughout the read.</remarks>
    public virtual byte[]? TryReadRelativeCompanion(string relativePath) => null;

    /// <summary>Validates an owner-relative child path consistently for loose files and archive entries.</summary>
    /// <param name="relativePath">The untrusted relative path to normalize.</param>
    /// <returns>A slash-separated path, or null for rooted, traversal, empty or filesystem-alias segments.</returns>
    internal static string? NormalizeRelativeCompanionPath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }
        var normalized = relativePath.Replace('\\', '/');
        foreach (var part in normalized.Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.Any(static value => char.IsControl(value) || value is ':' or '*' or '?' or '"' or '<' or '>' or '|'))
            {
                return null;
            }
        }
        return normalized;
    }

    /// <summary>
    ///     Read companion bytes by stem + list of extensions to try, checking sibling
    ///     subdirectories as well. Filesystem sources honour <paramref name="subdirs" />;
    ///     archive sources ignore them (flat entry list).
    /// </summary>
    public abstract byte[]? TryReadCompanion(
        string stem,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null);

    /// <summary>Opens the exact companion chosen by the existing source-specific resolver.</summary>
    /// <param name="nameWithExtension">The original exact companion basename.</param>
    /// <param name="maximumBytes">Maximum complete companion extent; streamed implementations reject known oversized members before decoding.</param>
    /// <param name="cancellationToken">Cancels discovery and opening; the caller supplies tokens to subsequent reads.</param>
    /// <returns>A caller-owned readable cursor at zero with an exact Length, or null for the existing absent/ambiguous result.</returns>
    /// <exception cref="NotSupportedException">The companion exceeds the requested byte budget.</exception>
    /// <remarks>The existing source/archive lease remains borrowed through cursor disposal. Custom byte-only
    /// sources retain this compatibility allocation; physical/archive overrides avoid that whole-companion array.</remarks>
    public virtual Stream? TryOpenCompanion(string nameWithExtension, long maximumBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = TryReadCompanion(nameWithExtension);
        cancellationToken.ThrowIfCancellationRequested();
        if (bytes is null)
        {
            return null;
        }
        if (bytes.LongLength > maximumBytes)
        {
            throw new NotSupportedException("Companion input exceeds the requested byte budget.");
        }
        return new MemoryStream(bytes, writable: false);
    }

    /// <summary>Reads the first bytes of the exact companion chosen by the existing resolver, for a header check.</summary>
    /// <param name="nameWithExtension">The original exact companion basename.</param>
    /// <param name="count">The most bytes to read; a shorter companion returns all of its bytes.</param>
    /// <param name="cancellationToken">Cancels discovery, opening and the read.</param>
    /// <returns>The leading bytes, or null for the existing absent/ambiguous result.</returns>
    /// <remarks>A caller that decides from these bytes alone uses this instead of an opened cursor it stops reading
    /// early, so an observing source can record exactly what the decision read.</remarks>
    public virtual byte[]? TryReadCompanionPrefix(string nameWithExtension, int count,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        using var stream = TryOpenCompanion(nameWithExtension, long.MaxValue, cancellationToken);
        return stream is null ? null : ReadPrefix(stream, count, cancellationToken);
    }

    /// <summary>Lists the basenames of the companions beside this source that end with a suffix.</summary>
    /// <param name="suffix">The case-insensitive name ending, such as <c>_t.trg</c>.</param>
    /// <returns>Basenames ordered case-insensitively, then ordinally; empty when the source cannot list its neighbours.</returns>
    /// <remarks>For loaders that find their inputs by listing a folder, such as a PS1 level's trigger scripts. Each listed
    /// companion is then read through <see cref="TryReadCompanion(string)" />.</remarks>
    public virtual IReadOnlyList<string> ListCompanions(string suffix) => [];

    /// <summary>Orders listed basenames as the folder listings of the PS1 loaders do.</summary>
    private protected static string[] OrderCompanionNames(IEnumerable<string> names) =>
        names.OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static name => name, StringComparer.Ordinal)
            .ToArray();

    /// <summary>Reads up to <paramref name="count"/> bytes from the start of an opened companion cursor.</summary>
    private protected static byte[] ReadPrefix(Stream stream, int count, CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = stream.Read(buffer, read, count - read);
            if (chunk == 0)
            {
                break;
            }
            read += chunk;
        }
        return read == count ? buffer : buffer[..read];
    }

    /// <summary>
    ///     For filesystem sources only: returns a real disk path to a companion so
    ///     callers that currently need paths (e.g. legacy discovery walkers) can
    ///     keep working. Archive sources return null — callers must fall back to
    ///     byte-reading APIs.
    /// </summary>
    public virtual string? TryResolveCompanionPath(string nameWithExtension)
    {
        return null;
    }

    /// <summary>
    ///     Path version of the stem+extensions lookup. Filesystem sources walk
    ///     configured subdirectories; archive sources return null.
    /// </summary>
    public virtual string? TryResolveCompanionPath(
        string stem,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null)
    {
        return null;
    }
}
