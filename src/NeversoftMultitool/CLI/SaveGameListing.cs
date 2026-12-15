// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Saves;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.CLI;

/// <summary>Writes what a save or a ready-made park file holds: the savegame command.</summary>
internal static class SaveGameListing
{
    private const long MaximumFileBytes = 16 * 1024 * 1024;

    /// <summary>What the command was asked for.</summary>
    /// <param name="Path">The save's data file, or a park file.</param>
    /// <param name="Game">The unpacked folder of the save's game, its compress.qb, or null.</param>
    /// <param name="Json">Whether to write JSON.</param>
    /// <param name="Definitions">Whether to tell where the game defines the names the save uses.</param>
    /// <param name="Picture">The PNG file to draw the save's created graphic into, or null.</param>
    internal sealed record Request(string Path, string? Game, bool Json, bool Definitions, string? Picture);

    /// <summary>Writes the save.</summary>
    /// <param name="request">What to read and how to write it.</param>
    /// <param name="catalog">The texts.</param>
    /// <param name="output">Receives the listing.</param>
    /// <param name="error">Receives a failure's message.</param>
    /// <param name="token">Cancels the read.</param>
    /// <returns>0, or 1 when the file cannot be read.</returns>
    internal static int Write(Request request, IStringCatalog catalog, TextWriter output, TextWriter error, CancellationToken token)
    {
        try
        {
            if (new FileInfo(request.Path).Length > MaximumFileBytes)
            {
                throw new InvalidDataException(catalog.GetString("CLI.SaveGame.TooLarge"));
            }

            if (request.Definitions && !Directory.Exists(request.Game))
            {
                throw new InvalidDataException(catalog.GetString("CLI.SaveGame.DefinitionsNeedFolder"));
            }

            var content = SaveGameContent.Read(request.Path, request.Game, request.Definitions, catalog, token);
            if (request.Picture is { } picture)
            {
                DrawGraphic(content, request.Game, picture, catalog, token);
            }

            var file = Path.GetFileName(request.Path);
            output.Write(request.Json ? SaveGameJson.Write(file, content) : SaveGameText.Write(file, content, catalog));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error.WriteLine(CliHelp.Format(catalog, "CLI.SaveGame.Unreadable", request.Path, ex.Message));
            return 1;
        }
    }

    private static void DrawGraphic(SaveGameContent content, string? game, string picture, IStringCatalog catalog, CancellationToken token)
    {
        if (content is { Header: not null, Save: null })
        {
            throw new InvalidDataException(catalog.GetString("CLI.SaveGame.NeedsGame"));
        }

        var graphic = content.Graphic ?? throw new InvalidDataException(catalog.GetString("CLI.SaveGame.NoGraphic"));
        var pieces = (Directory.Exists(game) ? CreatedGraphicPieces.Find(game, token) : null)
                     ?? throw new InvalidDataException(catalog.GetString("CLI.SaveGame.NoGraphicPieces"));
        ImageWriter.WritePng(picture, CreatedGraphic.Canvas, CreatedGraphic.Canvas, CreatedGraphicPainter.Draw(graphic, pieces, token: token));
    }
}
