// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Finds the compiled scripts of an unpacked game.</summary>
internal static class QbScriptFiles
{
    private const string Extension = ".qb";

    private static readonly string[] PlatformSuffixes = ["", ".ps2", ".xbx", ".wpc", ".ngc"];

    /// <summary>Every script under a folder whose name is asked for, in order.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="isAsked">Whether to return a script, by its name in lower case without <c>.qb</c> and the platform's ending.</param>
    internal static IEnumerable<string> Find(string folder, Predicate<string> isAsked)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        return Directory.EnumerateFiles(folder, $"*{Extension}*", options)
            .Where(file => Name(file) is { } name && isAsked(name))
            .Order(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A script's name in lower case, without <c>.qb</c> and the platform's ending, or null when the file is none.</summary>
    internal static string? Name(string path)
    {
        var file = Path.GetFileName(path).ToLowerInvariant();
        foreach (var suffix in PlatformSuffixes)
        {
            if (file.EndsWith(Extension + suffix, StringComparison.Ordinal))
            {
                return file[..^(Extension.Length + suffix.Length)];
            }
        }

        return null;
    }
}
