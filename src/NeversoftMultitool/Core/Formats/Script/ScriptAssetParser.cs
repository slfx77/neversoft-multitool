using System.Text;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Trg;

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
        return new BufferedScriptAssetSource(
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

    public static QbFile ParseQb(AssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return QbFile.Parse(source.ReadBytes(), source.EntryName);
    }

    /// <summary>Parses a trigger script directly from a seekable original source cursor when available.</summary>
    /// <param name="source">The exact original script input whose owner remains retained through parsing.</param>
    /// <returns>The parsed trigger nodes with their original script entry name.</returns>
    /// <remarks>Nonseekable cursors are buffered for the parser's offset reads; existing byte-only sources retain their OpenRead fallback.</remarks>
    public static TrgFile ParseTrg(AssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var stream = source.OpenRead();
        using var buffer = stream.CanSeek ? null : new MemoryStream();
        if (buffer is not null)
        {
            stream.CopyTo(buffer);
            buffer.Position = 0;
        }
        using var reader = new BinaryReader(buffer ?? stream, Encoding.UTF8, leaveOpen: true);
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
