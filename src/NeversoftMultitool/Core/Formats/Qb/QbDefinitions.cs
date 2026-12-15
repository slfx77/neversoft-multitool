// SPDX-License-Identifier: 0BSD

using System.Collections.Concurrent;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>One thing a game's scripts define under a name.</summary>
/// <param name="Name">The name as a checksum.</param>
/// <param name="Kind">Whether it is a function or a value.</param>
/// <param name="Value">The type of a value's first word, such as a struct's opening bracket. Null for a function.</param>
/// <param name="File">The script, as a path in the game's folder.</param>
internal sealed record QbDefinition(uint Name, QbItemKind Kind, QbTokenType? Value, string File);

/// <summary>Finds where a game's scripts define names.</summary>
internal static class QbDefinitions
{
    /// <summary>Reads every script under a folder.</summary>
    /// <param name="folder">The game's folder.</param>
    /// <param name="names">The names to find.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The definitions, by name and then by file. A name that no script defines has none.</returns>
    internal static IReadOnlyList<QbDefinition> Find(string folder, IReadOnlySet<uint> names, CancellationToken token)
    {
        var found = new ConcurrentBag<QbDefinition>();
        Parallel.ForEach(QbScriptFiles.Find(folder, static _ => true), new ParallelOptions { CancellationToken = token }, path =>
        {
            QbFile script;
            try
            {
                script = QbFile.Parse(path);
            }
            catch (InvalidDataException)
            {
                // A damaged script defines nothing the game could use.
                return;
            }

            foreach (var definition in In(script, Path.GetRelativePath(folder, path).Replace('\\', '/'), names))
            {
                found.Add(definition);
            }
        });
        return [.. found.OrderBy(definition => definition.Name).ThenBy(definition => definition.File, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The definitions of the asked names in one script, one for each name and kind.</summary>
    internal static IEnumerable<QbDefinition> In(QbFile script, string file, IReadOnlySet<uint> names) =>
        script.Items.Where(item => names.Contains(item.NameChecksum))
            .Select(item => new QbDefinition(item.NameChecksum, item.Kind, ValueType(script.Tokens, item), file))
            .Distinct();

    private static QbTokenType? ValueType(List<QbToken> tokens, QbItem item)
    {
        if (item.Kind == QbItemKind.Script)
        {
            return null;
        }

        var value = QbLiteralFields.Next(tokens, QbLiteralFields.Next(tokens, item.StartTokenIndex));
        return value < tokens.Count ? tokens[value].Type : null;
    }
}
