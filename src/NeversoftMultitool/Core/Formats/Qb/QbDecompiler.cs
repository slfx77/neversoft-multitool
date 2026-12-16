namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>
///     Decompiles a parsed QB token stream back to readable script source text.
///     Reconstructs script/endscript blocks, if/else/endif, begin/repeat,
///     switch/case/endswitch, random choices, and data structures with proper indentation.
/// </summary>
public static class QbDecompiler
{
    /// <summary>
    ///     Decompile an entire QB file to source text.
    /// </summary>
    public static string Decompile(QbFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return DecompileRange(file, 0, file.Tokens.Count);
    }

    /// <summary>
    ///     Decompile a single top-level item (script or global).
    /// </summary>
    public static string DecompileItem(QbFile file, QbItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return DecompileRange(file, item.StartTokenIndex, item.EndTokenIndex);
    }

    /// <summary>Formats a source range using the normal QB token spelling and name resolution.</summary>
    internal static string DecompileRange(QbFile file, int start, int end) => new QbScriptWriter(file).Write(start, end);
}
