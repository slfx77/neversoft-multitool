// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Saves;

/// <summary>A font of the graphic editor.</summary>
/// <param name="Name">The start of its letters' file names.</param>
/// <param name="Spacing">How much of a letter's picture the letter fills.</param>
internal readonly record struct CreatedGraphicFont(string Name, float Spacing);

/// <summary>The pictures, letters, fonts and ready-made graphics of Underground 2's graphic editor.</summary>
internal sealed class CreatedGraphicPieces
{
    private const string PictureFolder = "cagr";
    private const string PictureSuffix = ".img.ps2";
    private const string MenuScript = "edit_graphics_menu.qb";
    private const string ReadyMadeScript = "edit_graphics_premade.qb";

    private readonly Dictionary<uint, string> _files;
    private readonly Dictionary<uint, Ps2Texture?> _pictures = [];
    private readonly string? _readyMadeScript;

    private CreatedGraphicPieces(Dictionary<uint, string> files, IReadOnlyList<CreatedGraphicFont> fonts, string? readyMadeScript)
    {
        _files = files;
        Fonts = fonts;
        _readyMadeScript = readyMadeScript;
    }

    internal IReadOnlyList<CreatedGraphicFont> Fonts { get; }

    /// <summary>Finds the editor's files under an unpacked game folder.</summary>
    /// <returns>The pieces, or null when the game has no graphic editor.</returns>
    internal static CreatedGraphicPieces? Find(string game, CancellationToken token = default)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var files = new Dictionary<uint, string>();
        string? menu = null, readyMade = null;
        foreach (var file in Directory.EnumerateFiles(game, "*", options).Order(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileName(file);
            if (name.Equals(MenuScript, StringComparison.OrdinalIgnoreCase))
            {
                menu ??= file;
            }
            else if (name.Equals(ReadyMadeScript, StringComparison.OrdinalIgnoreCase))
            {
                readyMade ??= file;
            }
            else if (name.EndsWith(PictureSuffix, StringComparison.OrdinalIgnoreCase)
                     && Path.GetRelativePath(game, file).Split(Path.DirectorySeparatorChar)
                         .Contains(PictureFolder, StringComparer.OrdinalIgnoreCase))
            {
                files.TryAdd(QbChecksum.HashLower(name[..^PictureSuffix.Length]), file);
            }
        }

        return menu is null || files.Count == 0 ? null : new CreatedGraphicPieces(files, ReadFonts(menu, token), readyMade);
    }

    /// <summary>The graphics the game offers ready made, each with the name of its finished picture.</summary>
    internal IReadOnlyList<(string Name, CreatedGraphic Graphic)> ReadReadyMade(CancellationToken token = default)
    {
        if (_readyMadeScript is null)
        {
            return [];
        }

        var script = new Thps3ProQb(QbFile.Parse(_readyMadeScript), token);
        return
        [
            .. script.RequireGlobal("edit_graphic_premade_graphics").Elements().Select(entry =>
                (entry.Require("premade_texture").Name,
                    CreatedGraphic.TryRead(QbScriptStruct.Read(entry), CreatedGraphic.ReadyMadeLayersField)
                    ?? throw script.Bad("A ready-made graphic has no layers.")))
        ];
    }

    /// <summary>Reads a picture piece or a letter.</summary>
    /// <param name="name">The file's name without its folder and extension, as a checksum.</param>
    /// <returns>The decoded picture, or null when the game has none with the name.</returns>
    internal Ps2Texture? Picture(uint name)
    {
        if (!_pictures.TryGetValue(name, out var picture))
        {
            picture = _files.TryGetValue(name, out var file)
                      && Ps2TexFile.Parse(File.ReadAllBytes(file), fixAllZeroAlpha: false) is { Success: true, Textures: [{ Pixels: not null } only] }
                ? only
                : null;
            _pictures.Add(name, picture);
        }

        return picture;
    }

    private static CreatedGraphicFont[] ReadFonts(string menu, CancellationToken token) =>
    [
        .. new Thps3ProQb(QbFile.Parse(menu), token).RequireGlobal("EG_font_names").Elements()
            .Select(font => new CreatedGraphicFont(font.Require("name").Text, font.Require("spacing").Number))
    ];
}
