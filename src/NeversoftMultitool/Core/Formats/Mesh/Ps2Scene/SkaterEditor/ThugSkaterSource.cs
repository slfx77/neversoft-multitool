// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The files of a skater editor in a PS2 game.</summary>
/// <param name="files">The game's files.</param>
internal abstract class ThugSkaterSource(GameFiles files)
{
    private const string SkinExtension = ".skin";
    private const string PictureExtension = ".png";

    /// <summary>The folder that holds the game's data, or the name of its archive.</summary>
    internal string Root => files.Name;

    /// <summary>The picture that holds the player's own graphic, and a ready-made one until they make theirs.</summary>
    internal abstract string FirstGraphic { get; }

    /// <summary>Finds the skater editor of a game.</summary>
    /// <param name="path">The unpacked game, or the folder in it that holds its data.</param>
    /// <returns>The files, or null when the folder holds no editor this tool knows.</returns>
    internal static ThugSkaterSource? Find(string path) => !Directory.Exists(path)
        ? null
        : new[] { path }.Concat(Directory.EnumerateDirectories(path).Order(StringComparer.OrdinalIgnoreCase))
            .Select(static folder => new GameFolder(folder))
            .Select(static folder => (ThugSkaterSource?)ThugSkaterFolder.TryOpen(folder) ?? ThugSkaterPackage.TryOpen(folder))
            .FirstOrDefault(source => source is not null);

    /// <summary>Reads the scripts with the editor's lists and rules.</summary>
    internal abstract ThugSkaterScripts ReadScripts(CancellationToken token);

    /// <summary>Reads the script with the names of a save's fields.</summary>
    internal abstract QbFile ReadNameScript();

    /// <summary>Reads the skeleton that people share.</summary>
    internal abstract Ps2Skeleton ReadRig();

    /// <summary>Reads how a skater moves while standing still.</summary>
    internal abstract SkaAnimation ReadIdle();

    /// <summary>Reads the models of an outfit, without the faces that its parts hide on each other.</summary>
    /// <param name="meshes">The files, as the scripts spell them.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The models in the same order, and the number of faces that are hidden.</returns>
    internal abstract (IReadOnlyList<ParsedPs2Scene> Parts, int Hidden) ReadParts(IReadOnlyList<string> meshes, CancellationToken token);

    /// <summary>Finds the texture of a part that a script means.</summary>
    /// <param name="name">The texture, as the script spells it.</param>
    /// <param name="contains">Whether the part has a texture of a checksum.</param>
    internal abstract uint? FindTexture(string name, Func<uint, bool> contains);

    /// <summary>Reads a part's own pictures, or none when it has no texture dictionary.</summary>
    /// <param name="mesh">The part, as the scripts spell it.</param>
    internal IReadOnlyList<Ps2Texture> ReadTextures(string mesh)
    {
        var place = TexturePlace(mesh);
        return Read(place) is { } file ? Parse(place, file) : [];
    }

    /// <summary>Reads a picture that the scripts name with or without its extension.</summary>
    internal Ps2Texture ReadPicture(string name)
    {
        var place = (name.EndsWith(PictureExtension, StringComparison.OrdinalIgnoreCase)
            ? name[..^PictureExtension.Length]
            : name) + ".img.ps2";
        return Parse(place, Require(place)) is [{ Pixels: not null } picture]
            ? picture
            : throw new InvalidDataException($"'{place}' does not hold one picture.");
    }

    /// <summary>Reads a file of the game without regard to upper and lower case, or returns null when the game has none.</summary>
    /// <param name="place">The file's place in the game's data.</param>
    internal virtual byte[]? Read(string place) => files.Read(place);

    /// <summary>Reads the first of several files that the game has.</summary>
    /// <exception cref="InvalidDataException">The game has none of them.</exception>
    protected byte[] Require(params string[] places) =>
        places.Select(Read).FirstOrDefault(static file => file is not null)
        ?? throw new InvalidDataException($"The game has no {places[0]}.");

    /// <summary>Reads the tables that the game's animations are packed with.</summary>
    protected SkaCompressTable? ReadMovementTables() =>
        SkaCompressTable.TryLoad(Require("anims/standardkeyq.bin"), Require("anims/standardkeyt.bin"));

    /// <summary>The place of a part's texture dictionary.</summary>
    protected static string TexturePlace(string mesh) => Stem(mesh) + ".tex.ps2";

    /// <summary>A part's place without its extension.</summary>
    protected static string Stem(string mesh) => mesh.EndsWith(SkinExtension, StringComparison.OrdinalIgnoreCase)
        ? mesh[..^SkinExtension.Length]
        : throw new InvalidDataException($"The part '{mesh}' is not a skin.");

    private static IReadOnlyList<Ps2Texture> Parse(string place, byte[] data)
    {
        // A layer's picture can be wholly transparent on purpose.
        var file = Ps2TextureParser.Parse(data, fixAllZeroAlpha: false);
        return file.Success ? file.Textures : throw new InvalidDataException($"'{place}': {file.ErrorMessage}");
    }
}
