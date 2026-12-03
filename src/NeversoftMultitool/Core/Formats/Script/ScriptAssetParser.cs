using System.Text;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Trg;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>
///     Shared script-name policy and source-based parser entry points. Keeping the
///     source abstraction here lets callers treat filesystem files and archive
///     entries identically, without extracting archive entries to temporary files.
/// </summary>
internal static class ScriptAssetParser
{
    private static readonly string[] PlatformSuffixes =
    [
        ".ps2", ".wpc", ".ngc", ".xbx", ".xen", ".n64"
    ];

    public static bool IsCandidateEntryName(string name)
    {
        return ClassifyEntryName(name) != null;
    }

    /// <summary>
    ///     Reads a source exactly once and returns a self-contained in-memory
    ///     source with the same UI identity. This lets archive callers dispose
    ///     the owning catalog before publishing rows or starting later exports.
    ///     Script parsing has no companion-file dependency, so companion lookups
    ///     on the returned source intentionally report no matches.
    /// </summary>
    public static AssetSource Materialize(AssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ClassifyEntryName(source.EntryName) == ScriptAssetKind.Qb)
        {
            var dialect = ResolveQbDialect(source);
            return new BufferedQbSource(source.DisplayName, source.EntryName, source.ReadBytes(), dialect);
        }
        return new BufferedAssetSource(
            source.DisplayName,
            source.EntryName,
            source.ReadBytes());
    }

    public static ScriptAssetKind? ClassifyEntryName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        if (HasScriptSuffix(name, ".qb") || HasScriptSuffix(name, ".sqb"))
        {
            return ScriptAssetKind.Qb;
        }

        return HasScriptSuffix(name, ".trg") ? ScriptAssetKind.Trg : null;
    }

    /// <summary>Recognizes candidate suffixes before the scanner identifies the cartridge title.</summary>
    internal static bool IsCandidateLooseFileName(string name) => ClassifyEntryName(name) is not null || IsGbcFileName(name);

    internal static bool IsGbcFileName(string name) => name.EndsWith(".gbc", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the original THPS1 GBC program catalog from the exact retail cartridge.</summary>
    internal static GbcThps1SpriteProgramCatalog ParseGbcThps1(AssetSource source, CancellationToken cancellationToken) =>
        GbcThps1ProgramListing.Read(source, cancellationToken);

    /// <summary>Reads the original THPS2 GBC short frame programs from the exact retail cartridge.</summary>
    internal static GbcThps2FrameProgramCatalog ParseGbcThps2(AssetSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        using var rom = source.OpenRead(cancellationToken);
        return GbcThps2FrameProgramCatalog.LoadFrom(rom, cancellationToken);
    }

    /// <summary>Retains the QB entry point for callers without a cancellable operation.</summary>
    /// <param name="source">The borrowed script input and original entry identity.</param>
    /// <returns>The parsed script after its input cursor and any forward-input snapshot retire.</returns>
    public static QbFile ParseQb(AssetSource source) => ParseQb(source, CancellationToken.None);

    /// <summary>Parses classic and sectioned QB through bounded original-source reads.</summary>
    /// <param name="source">The input whose surrounding asset lease remains borrowed through parsing.</param>
    /// <param name="cancellationToken">Cancels opening, forward-input staging and encoded token/value reads.</param>
    /// <returns>The original token graph, items, local names and script entry identity.</returns>
    /// <remarks>
    /// Forward-only input uses Shared's delete-on-close seekable snapshot with a 64 KiB copy buffer.
    /// Classic tokens use a bounded window; sectioned values use borrowed ranges after complete encoded-input
    /// validation. Recognized token graphs, strings and actual script bodies allocate according to their
    /// content. Byte-only sources retain their existing OpenRead fallback.
    /// The opened cursor is owned here; the source and its lease are never disposed.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The original processing token is canceled.</exception>
    /// <exception cref="NotSupportedException">Input exceeds the legacy int.MaxValue encoded-input envelope.</exception>
    public static QbFile ParseQb(AssetSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        return ParseQb(source, cancellationToken, ResolveQbDialect(source));
    }

    private static QbDialect ResolveQbDialect(AssetSource source) =>
        source switch
        {
            BufferedQbSource buffered => buffered.Dialect,
            ScriptArchiveAssetSource archive => QbDialectResolver.ForArchive(archive.FileSystem),
            ArchiveAssetSource archive => QbDialectResolver.ForArchive(archive.Backend.FileSystem),
            _ => QbDialectResolver.ForFile(source.FileSystemPath)
        };

    private sealed class BufferedQbSource(string displayName, string entryName, byte[] bytes, QbDialect dialect)
        : BufferedAssetSource(displayName, entryName, bytes)
    {
        internal QbDialect Dialect => dialect;
    }

    /// <summary>Reads a script whose owning game has already been identified, including a buffered member.</summary>
    internal static QbFile ParseQb(AssetSource source, CancellationToken cancellationToken, QbDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = source.OpenRead(cancellationToken);
        using var snapshot = stream.CanSeek ? null
            : SeekableInputSnapshot.Create(stream, int.MaxValue, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return QbFile.Parse(snapshot?.Stream ?? stream, source.EntryName, cancellationToken, dialect);
    }

    /// <summary>Retains the original trigger-parser entry point for callers without a cancellable operation.</summary>
    /// <param name="source">The original script input and entry identity.</param>
    /// <returns>The unchanged trigger parse, after retiring the acquired cursor and any encoded-input snapshot.</returns>
    public static TrgFile ParseTrg(AssetSource source) => ParseTrg(source, CancellationToken.None);

    /// <summary>Parses a trigger script through its original seekable cursor or a bounded encoded-input snapshot.</summary>
    /// <param name="source">The exact input whose surrounding asset lease remains borrowed through parsing.</param>
    /// <param name="cancellationToken">Cancels source opening, forward copying, and admission to the existing parser.</param>
    /// <returns>The unchanged parsed trigger nodes with their original script entry name.</returns>
    /// <remarks>
    /// Forward-only input uses a delete-on-close disk snapshot with a 64 KiB copy buffer and the legacy
    /// int.MaxValue addressable encoded-input envelope. Direct seekable parsing and byte-only sources'
    /// OpenRead fallback remain unchanged. Parsed nodes may still allocate according to their content.
    /// The opened cursor is owned here; the surrounding source and its lease are never disposed.
    /// Existing using-disposal failure precedence remains unchanged.
    /// </remarks>
    /// <exception cref="OperationCanceledException">Cancellation is observed before parsing or during encoded-input staging.</exception>
    /// <exception cref="NotSupportedException">A forward input exceeds the encoded-input limit.</exception>
    public static TrgFile ParseTrg(AssetSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = source.OpenRead(cancellationToken);
        using var snapshot = stream.CanSeek ? null
            : SeekableInputSnapshot.Create(stream, int.MaxValue, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = new BinaryReader(snapshot?.Stream ?? stream, Encoding.UTF8, leaveOpen: true);
        return TrgFile.Parse(reader, source.EntryName);
    }

    private static bool HasScriptSuffix(string name, string scriptSuffix)
    {
        if (name.EndsWith(scriptSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return PlatformSuffixes.Any(platformSuffix =>
            name.EndsWith(scriptSuffix + platformSuffix, StringComparison.OrdinalIgnoreCase));
    }
}
