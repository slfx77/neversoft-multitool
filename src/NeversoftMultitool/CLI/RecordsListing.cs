// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.GameData;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Records;

namespace NeversoftMultitool.CLI;

/// <summary>Writes what the Data screen shows for a source: the records command.</summary>
/// <remarks>
///     <para>
///         The source opens as Explore opens it (a folder as a folder, a file as an archive), the records are decoded by
///         <see cref="PsxGameRecordSource" /> and built into the tree by <see cref="PsxGameRecordPresentation" />, the
///         same two steps the Data screen runs, with links resolved the same way. Names are the catalog's, as the
///         Records page shows them.
///     </para>
///     <para>
///         JSON output is one object: the source's display name, the game when the decoded files agree on one, the
///         Overview's decoded-record counts (every category, zeros included), and the record tree. A tree node carries
///         its key, name, count and detail, its children, and for a record its document: title, caption and sections of
///         fields, each field with its name, value, link target (the linked file's path in the source) and children.
///         Text output is the Overview counts and the tree's outline.
///     </para>
/// </remarks>
internal static class RecordsListing
{
    private const int Schema = 1;

    /// <summary>Writes the records.</summary>
    /// <returns>0, or 1 when the source does not exist or cannot be opened.</returns>
    internal static async Task<int> WriteAsync(string path, bool json, IStringCatalog catalog, TextWriter output,
        TextWriter error, CancellationToken token)
    {
        var source = TryOpen(path);
        if (source is null)
        {
            await error.WriteLineAsync(CliHelp.Format("CLI.Records.Unreadable", path)).ConfigureAwait(false);
            return 1;
        }

        await using (source.ConfigureAwait(false))
        {
            var assets = new List<AssetReference>();
            var files = await PsxGameRecordSource.ReadAsync(source, token, assets).ConfigureAwait(false);
            var links = new PsxRecordAssetLinks(assets, source.PathComparer);
            var tree = new PsxGameRecordPresentation(catalog, links).Build(files);
            var game = PsxGameRecordSource.SingleGameTitleKey(files) is { } key ? catalog.GetString(key) : null;
            var counts = PsxGameRecordPresentation.DecodedCounts(files)
                .Select(count => (count.Category, Name: catalog.GetString(PsxGameRecordPresentation.CategoryKey(count.Category)),
                    count.Count))
                .ToArray();
            var text = json
                ? await JsonAsync(source.DisplayName, game, counts, tree, token).ConfigureAwait(false)
                : await TextAsync(source.DisplayName, game, counts, tree, catalog, token).ConfigureAwait(false);
            await output.WriteAsync(text).ConfigureAwait(false);
            return 0;
        }
    }

    // As Explore opens a source: a folder as a folder, a file as an archive. Null when neither opens.
    private static IAssetSource? TryOpen(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                return new FolderAssetSource(path);
            }

            return File.Exists(path) ? new ExploreArchiveSource(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static async Task<string> JsonAsync(string source, string? game,
        IReadOnlyList<(string Category, string Name, long Count)> counts, IReadOnlyList<RecordNode> tree,
        CancellationToken token)
    {
        using var stream = new MemoryStream();
        await using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema", Schema);
            writer.WriteString("source", source);
            writer.WriteString("game", game);
            writer.WriteStartArray("decodedRecords");
            foreach (var (category, name, count) in counts)
            {
                writer.WriteStartObject();
                writer.WriteString("category", category);
                writer.WriteString("name", name);
                writer.WriteNumber("count", count);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("records");
            foreach (var node in tree)
            {
                await WriteNodeAsync(writer, node, token).ConfigureAwait(false);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static async Task WriteNodeAsync(Utf8JsonWriter writer, RecordNode node, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        writer.WriteStartObject();
        writer.WriteString("key", node.Key);
        writer.WriteString("name", node.DisplayName);
        WriteOptional(writer, "id", node.Id);
        WriteOptional(writer, "kind", node.Kind);
        if (node.Count is { } count)
        {
            writer.WriteNumber("count", count);
        }

        WriteOptional(writer, "detail", node.Detail);
        var children = await ChildrenAsync(node, token).ConfigureAwait(false);
        if (children.Count > 0)
        {
            writer.WriteStartArray("children");
            foreach (var child in children)
            {
                await WriteNodeAsync(writer, child, token).ConfigureAwait(false);
            }

            writer.WriteEndArray();
        }

        if (node.Data is RecordDocument document)
        {
            writer.WriteStartObject("document");
            writer.WriteString("title", document.Title);
            writer.WriteString("caption", document.Caption);
            writer.WriteStartArray("sections");
            foreach (var section in document.Sections)
            {
                writer.WriteStartObject();
                writer.WriteString("title", section.Title);
                if (section.Count is { } sectionCount)
                {
                    writer.WriteNumber("count", sectionCount);
                }

                WriteFields(writer, section.Fields);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteFields(Utf8JsonWriter writer, IReadOnlyList<RecordField> fields)
    {
        writer.WriteStartArray("fields");
        foreach (var field in fields)
        {
            writer.WriteStartObject();
            writer.WriteString("name", field.Name);
            writer.WriteString("value", field.Value);
            if (field.LinkTarget is AssetReference target)
            {
                writer.WriteString("link", target.Path);
            }

            WriteOptional(writer, "linkToolTip", field.LinkToolTip);
            if (field.IsExpandedByDefault)
            {
                writer.WriteBoolean("expanded", true);
            }

            if (field.IsCode)
            {
                writer.WriteBoolean("code", true);
            }

            if (field.Children.Count > 0)
            {
                WriteFields(writer, field.Children);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    private static async Task<string> TextAsync(string source, string? game,
        IReadOnlyList<(string Category, string Name, long Count)> counts, IReadOnlyList<RecordNode> tree,
        IStringCatalog catalog, CancellationToken token)
    {
        var text = new StringBuilder();
        text.Append(catalog.GetString("GameData.Source")).Append('\t').Append(source).Append('\n');
        if (game is not null)
        {
            text.Append(CliHelp.Format("CLI.Records.Game", game)).Append('\n');
        }

        text.Append(catalog.GetString("GameData.DecodedRecords")).Append('\n');
        foreach (var (_, name, count) in counts)
        {
            text.Append('\t').Append(name).Append('\t').Append(count.ToString(catalog.Culture)).Append('\n');
        }

        if (tree.Count == 0)
        {
            text.Append(catalog.GetString("GameData.NoRecords")).Append('\n');
        }

        foreach (var node in tree)
        {
            await OutlineAsync(text, node, 0, catalog.Culture, token).ConfigureAwait(false);
        }

        return text.ToString();
    }

    private static async Task OutlineAsync(StringBuilder text, RecordNode node, int depth, CultureInfo culture,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        text.Append(' ', depth * 2).Append(node.DisplayName);
        if (node.Count is { } count)
        {
            text.Append(" (").Append(count.ToString(culture)).Append(')');
        }

        text.Append('\n');
        foreach (var child in await ChildrenAsync(node, token).ConfigureAwait(false))
        {
            await OutlineAsync(text, child, depth + 1, culture, token).ConfigureAwait(false);
        }
    }

    private static async ValueTask<IReadOnlyList<RecordNode>> ChildrenAsync(RecordNode node, CancellationToken token) =>
        node.KnownChildren ?? (node.LoadChildrenAsync is { } load ? await load(token).ConfigureAwait(false) : []);
}
