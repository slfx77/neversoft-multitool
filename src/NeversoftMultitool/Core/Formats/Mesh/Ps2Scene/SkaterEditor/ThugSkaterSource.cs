// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Texture;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The files of a game's skater editor. Its townspeople are made of the same ones.</summary>
/// <param name="files">The game's files.</param>
/// <param name="console">How its console names and stores them.</param>
internal abstract class ThugSkaterSource(GameFiles files, ThugConsole console)
{
    private const string SkinExtension = ".skin";
    private const string PictureExtension = ".png";

    private SkaCompressTable? _movementTables;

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
        return Read(place) is { } file ? Pictures(place, console.ReadTextures(file)) : [];
    }

    /// <summary>Reads a picture that the scripts name with or without its extension.</summary>
    internal Ps2Texture ReadPicture(string name)
    {
        var place = console.NameOf((name.EndsWith(PictureExtension, StringComparison.OrdinalIgnoreCase)
            ? name[..^PictureExtension.Length]
            : name) + ".img");
        return Pictures(place, console.ReadPicture(Require(place))) is [{ Pixels: not null } picture]
            ? picture
            : throw new InvalidDataException($"'{place}' does not hold one picture.");
    }

    /// <summary>Reads a skeleton, or returns null when the game has none of that name.</summary>
    /// <param name="name">The skeleton, as the scripts spell it: <c>skeletons/x.ske</c>.</param>
    internal Ps2Skeleton? ReadSkeleton(string name) => FindNamed(name) is var (place, file) ? SkeletonAssetLoader.Parse(place, file) : null;

    /// <summary>Reads an animation, or returns null when the game has none of that name.</summary>
    /// <param name="name">The animation, as the scripts spell it: <c>anims/x/y.ska</c>.</param>
    internal SkaAnimation? ReadClip(string name) => FindNamed(name) is var (_, file) ? console.ReadClip(file, MovementTables) : null;

    /// <summary>Reads a file of the game without regard to upper and lower case, or returns null when the game has none.</summary>
    /// <param name="place">The file's place in the game's data.</param>
    internal virtual byte[]? Read(string place) => files.Read(place);

    /// <summary>Reads the first of several files that the game has.</summary>
    /// <exception cref="InvalidDataException">The game has none of them.</exception>
    protected byte[] Require(params string[] places) =>
        places.Select(Read).FirstOrDefault(static file => file is not null)
        ?? throw new InvalidDataException($"The game has no {places[0]}.");

    /// <summary>The tables that the game's animations are packed with, or null when it has none.</summary>
    protected SkaCompressTable? MovementTables => _movementTables ??=
        Read("anims/standardkeyq.bin") is { } rotations && Read("anims/standardkeyt.bin") is { } translations
            ? SkaCompressTable.TryLoad(rotations, translations)
            : null;

    /// <summary>The place of a part's texture dictionary.</summary>
    protected string TexturePlace(string mesh) => console.NameOf(Stem(mesh) + ".tex");

    /// <summary>A part's place without its extension.</summary>
    protected static string Stem(string mesh) => mesh.EndsWith(SkinExtension, StringComparison.OrdinalIgnoreCase)
        ? mesh[..^SkinExtension.Length]
        : throw new InvalidDataException($"The part '{mesh}' is not a skin.");

    // THPS4 has skeletons whose names are the ones that the scripts give them.
    private (string Place, byte[] File)? FindNamed(string name)
    {
        var place = console.NameOf(name);
        if (Read(place) is { } file)
        {
            return (place, file);
        }

        return Read(name) is { } plain ? (name, plain) : null;
    }

    private static IReadOnlyList<Ps2Texture> Pictures(string place, Ps2TexResult file) =>
        file.Success ? file.Textures : throw new InvalidDataException($"'{place}': {file.ErrorMessage}");
}
