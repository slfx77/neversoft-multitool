// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.CLI;

/// <summary>Lists an archive's entries without extracting them: the archive command's --list.</summary>
/// <remarks>
///     One row per entry, in the archive's own order: its full path inside the archive, its size, its offset, and
///     whether it is itself a container the tool opens in place (a PRE inside a WAD, a PAK inside a PRE). Text output is
///     tab-separated with a header row; JSON output is one object with the archive's path and type and an entries array.
///     Offsets are the archive's own: a byte offset for most formats, an index for those whose entries are not byte
///     ranges (GOB chains, ROM carves).
/// </remarks>
internal static class ArchiveListing
{
    /// <summary>Writes the listing.</summary>
    /// <returns>0, or 1 when the file is not an archive the tool opens.</returns>
    internal static async Task<int> WriteAsync(string input, bool json, TextWriter output, TextWriter error,
        CancellationToken token)
    {
        using var archive = ArchiveFileSystem.TryOpen(input);
        if (archive is null)
        {
            await error.WriteLineAsync(CliHelp.Format("CLI.Archive.ListUnsupported", input)).ConfigureAwait(false);
            return 1;
        }

        token.ThrowIfCancellationRequested();
        var text = json ? Json(archive) : Text(archive);
        await output.WriteAsync(text).ConfigureAwait(false);
        return 0;
    }

    private static string Text(IArchiveFileSystem archive)
    {
        var text = new StringBuilder();
        text.Append("path\tsize\toffset\tcontainer\n");
        foreach (var entry in archive.Entries)
        {
            text.Append(entry.FullName).Append('\t')
                .Append(entry.Size.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(entry.Offset.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(ArchiveTypeDetector.CanNest(entry.Name) ? "yes" : "no").Append('\n');
        }

        return text.ToString();
    }

    private static string Json(IArchiveFileSystem archive)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("archive", archive.DisplayPath);
            writer.WriteString("type", archive.Type.ToString());
            writer.WriteStartArray("entries");
            foreach (var entry in archive.Entries)
            {
                writer.WriteStartObject();
                writer.WriteString("path", entry.FullName);
                writer.WriteNumber("size", entry.Size);
                writer.WriteNumber("offset", entry.Offset);
                writer.WriteBoolean("container", ArchiveTypeDetector.CanNest(entry.Name));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }
}
