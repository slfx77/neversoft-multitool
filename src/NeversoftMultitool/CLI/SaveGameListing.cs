// SPDX-License-Identifier: 0BSD

using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using Slfx77.Multitool.Core.Localization;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.CLI;

/// <summary>Writes what a save or a ready-made park file holds: the savegame command.</summary>
/// <remarks>
///     Text output is the save's version, the sections of its data, and for a park its size and counts. JSON output holds
///     every field of both structs and, for a park, the decoded map, rails and goals; the packed map is then left out of
///     the fields.
/// </remarks>
internal static class SaveGameListing
{
    private const int Schema = 1;
    private const long MaximumFileBytes = 16 * 1024 * 1024;

    /// <summary>Writes the save.</summary>
    /// <param name="path">The save's data file, or a park file.</param>
    /// <param name="game">The unpacked folder of the save's game, or its compress.qb.</param>
    /// <param name="json">Whether to write JSON.</param>
    /// <param name="picture">The PNG file to draw the save's created graphic into, or null.</param>
    /// <param name="catalog">The texts.</param>
    /// <param name="output">Receives the listing.</param>
    /// <param name="error">Receives a failure's message.</param>
    /// <param name="token">Cancels the read.</param>
    /// <returns>0, or 1 when the file cannot be read.</returns>
    internal static int Write(string path, string? game, bool json, string? picture, IStringCatalog catalog, TextWriter output,
        TextWriter error, CancellationToken token)
    {
        try
        {
            if (new FileInfo(path).Length > MaximumFileBytes)
            {
                throw new InvalidDataException(catalog.GetString("CLI.SaveGame.TooLarge"));
            }

            var content = Read(File.ReadAllBytes(path), game, catalog, token);
            if (picture is not null)
            {
                DrawGraphic(content, game, picture, catalog, token);
            }

            output.Write(json ? Json(path, content) : Text(path, content, catalog));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error.WriteLine(CliHelp.Format(catalog, "CLI.SaveGame.Unreadable", path, ex.Message));
            return 1;
        }
    }

    private static void DrawGraphic(Content content, string? game, string picture, IStringCatalog catalog, CancellationToken token)
    {
        var graphic = content.Graphic ?? throw new InvalidDataException(catalog.GetString("CLI.SaveGame.NoGraphic"));
        var pieces = (Directory.Exists(game) ? CreatedGraphicPieces.Find(game, token) : null)
                     ?? throw new InvalidDataException(catalog.GetString("CLI.SaveGame.NoGraphicPieces"));
        ImageWriter.WritePng(picture, CreatedGraphic.Canvas, CreatedGraphic.Canvas, CreatedGraphicPainter.Draw(graphic, pieces, token: token));
    }

    private static Content Read(byte[] file, string? game, IStringCatalog catalog, CancellationToken token)
    {
        var scripts = game is null ? [] : NeversoftSaveScripts.Find(game, token);
        if (game is not null && scripts.Count == 0)
        {
            throw new InvalidDataException(CliHelp.Format(catalog, "CLI.SaveGame.NoTables", game));
        }

        if (NeversoftSaveHeader.TryRead(file) is null)
        {
            return ReadParkFile(file, scripts, catalog);
        }

        if (scripts.Count == 0)
        {
            throw new InvalidDataException(catalog.GetString("CLI.SaveGame.NeedsGame"));
        }

        var (fit, save) = NeversoftSaveScripts.Fit(scripts, names => NeversoftSaveFile.Read(file, names));
        return new Content(save, ThugPark.TryRead(save.Data), CreatedGraphic.TryRead(save.Data), fit);
    }

    // A map alone needs no tables, so the first set found only names its pieces.
    private static Content ReadParkFile(byte[] file, IReadOnlyList<NeversoftSaveScripts> scripts, IStringCatalog catalog)
    {
        if (ThugParkMap.HasKnownVersion(file))
        {
            return new Content(null, ThugPark.ReadFile(file, null), null, scripts.Count == 1 ? scripts[0] : null);
        }

        try
        {
            var (fit, park) = NeversoftSaveScripts.Fit(scripts, names => ThugPark.ReadFile(file, names));
            return new Content(null, park, null, fit);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException(catalog.GetString("CLI.SaveGame.Unknown"), ex);
        }
    }

    private static string Text(string path, Content content, IStringCatalog catalog)
    {
        var text = new StringBuilder();
        Line("CLI.SaveGame.Text.File", Path.GetFileName(path));
        if (content.Scripts is { } scripts)
        {
            Line("CLI.SaveGame.Text.Names", scripts.NamesPath);
        }

        if (content.Save is { } save)
        {
            Line("CLI.SaveGame.Text.Version", save.Header.Version, save.Header.DataBytes);
            Line("CLI.SaveGame.Text.Sections", string.Join(", ", save.Data.Select(field => Name(field.NameChecksum))));
        }

        if (content.Park is { } park)
        {
            var map = park.Map;
            Line("CLI.SaveGame.Text.Park", map.Name, map.Width, map.Length, map.Theme);
            Line("CLI.SaveGame.Text.Counts", map.Pieces.Count, map.Gaps.Count, park.Rails.Count, park.Goals.Count);
        }

        if (content.Graphic is { } graphic)
        {
            Line("CLI.SaveGame.Text.Graphic", graphic.Layers.Count);
        }

        return text.ToString();

        void Line(string key, params object?[] arguments) => text.Append(CliHelp.Format(catalog, key, arguments)).Append('\n');
    }

    private static string Json(string path, Content content)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schema", Schema);
            writer.WriteString("file", Path.GetFileName(path));
            if (content.Scripts is { } scripts)
            {
                writer.WriteString("nameTables", scripts.NamesPath);
                writer.WriteString("pieceList", scripts.PiecesPath);
            }

            if (content.Save is { } save)
            {
                writer.WriteNumber("version", save.Header.Version);
                writer.WriteNumber("dataBytes", save.Header.DataBytes);
                QbStructJson.Write(writer, "summary", save.Summary);
                QbStructJson.Write(writer, "data", save.Data, content.Park is null ? 0 : QbChecksum.HashLower(ThugPark.MapField));
            }

            if (content.Park is { } park)
            {
                ThugParkJson.Write(writer, park, content.Scripts);
            }

            if (content.Graphic is { } graphic)
            {
                CreatedGraphicJson.Write(writer, graphic);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static string Name(uint checksum) => QbChecksum.TryResolve(checksum) ?? QbStructJson.Hex(checksum);

    private sealed record Content(NeversoftSaveFile? Save, ThugPark? Park, CreatedGraphic? Graphic, NeversoftSaveScripts? Scripts);
}
