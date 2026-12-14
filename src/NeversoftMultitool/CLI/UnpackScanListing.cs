// SPDX-License-Identifier: 0BSD

using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core;

namespace NeversoftMultitool.CLI;

/// <summary>Lists what unpack would extract, writing nothing: the unpack command's --scan.</summary>
/// <remarks>
///     The scan is the one the Unpack tab and the extraction run start from (<see cref="RecursiveUnpacker.Scan" />):
///     every archive under the root, its type, and whether it counts as already done (the folder it extracts to exists
///     and is not empty). Paths are relative to the root, as the Unpack tab shows them. Archives that only a later pass
///     would find, inside ones not yet extracted, are not listed. Text output is tab-separated with a header row; JSON
///     output is one object with the root, the counts and an archives array.
/// </remarks>
internal static class UnpackScanListing
{
    private const int Schema = 1;

    /// <summary>Writes the scan.</summary>
    /// <returns>0, or 1 when the root is not a directory.</returns>
    internal static async Task<int> WriteAsync(string root, bool json, TextWriter output, TextWriter error,
        CancellationToken token)
    {
        if (!Directory.Exists(root))
        {
            await error.WriteLineAsync(CliHelp.Format("CLI.Unpack.ScanNotFound", root)).ConfigureAwait(false);
            return 1;
        }

        token.ThrowIfCancellationRequested();
        var archives = RecursiveUnpacker.Scan(root);
        token.ThrowIfCancellationRequested();
        var text = json ? Json(root, archives) : Text(root, archives);
        await output.WriteAsync(text).ConfigureAwait(false);
        return 0;
    }

    private static string Text(string root, List<RecursiveUnpacker.ArchiveInfo> archives)
    {
        var text = new StringBuilder();
        text.Append("path\ttype\talreadyExtracted\n");
        foreach (var archive in archives)
        {
            text.Append(Path.GetRelativePath(root, archive.FilePath)).Append('\t')
                .Append(archive.ArchiveType).Append('\t')
                .Append(archive.AlreadyExtracted ? "yes" : "no").Append('\n');
        }

        return text.ToString();
    }

    private static string Json(string root, List<RecursiveUnpacker.ArchiveInfo> archives)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema", Schema);
            writer.WriteString("root", Path.GetFullPath(root));
            writer.WriteNumber("found", archives.Count);
            writer.WriteNumber("pending", archives.Count(static archive => !archive.AlreadyExtracted));
            writer.WriteNumber("alreadyExtracted", archives.Count(static archive => archive.AlreadyExtracted));
            writer.WriteStartArray("archives");
            foreach (var archive in archives)
            {
                writer.WriteStartObject();
                writer.WriteString("path", Path.GetRelativePath(root, archive.FilePath));
                writer.WriteString("type", archive.ArchiveType);
                writer.WriteBoolean("alreadyExtracted", archive.AlreadyExtracted);
                writer.WriteString("status", archive.AlreadyExtracted ? "skipped" : "pending");
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }
}
