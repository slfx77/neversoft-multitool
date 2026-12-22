// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     The files of a game that has everything in packages, as they are when it has loaded those for a level: the file
///     <c>scripts/x.qb</c> of <c>pre/qb.pre</c> has the place <c>scripts/x.qb</c>.
/// </summary>
/// <param name="game">The game. It is closed with this object.</param>
/// <param name="packages">The packages. What an earlier one has takes the place of what a later one has.</param>
internal sealed class PackagedGameFiles(GameFiles game, IReadOnlyList<string> packages) : GameFiles
{
    private const string SceneSuffix = "scn";
    private const string LevelList = "pre/qb/scripts/disneylevels.qb";

    // The packages that every level has.
    private static readonly string[] Shared =
    [
        "qb", "skeletons", "skaterparts", "Bits", "anims_kid", "anims_buzz", "anims_jane", "anims_jessie", "anims_nala", "anims_rafiki",
        "anims_simba", "anims_tantor", "anims_tarzan", "anims_terk", "anims_timon", "anims_woody", "anims_zurg"
    ];

    /// <inheritdoc />
    internal override string Name => game.Name;

    /// <summary>Opens the packages for the level that a scene belongs to, when the game is Disney's Extreme Skate Adventure.</summary>
    /// <param name="game">The game's files.</param>
    /// <param name="folder">The place of the scene's folder in the game or in its package.</param>
    /// <param name="package">The name of the package that the scene is in, or null when the place has it.</param>
    /// <returns>The files with the scene's folder among them, or the game as it is.</returns>
    internal static (GameFiles Files, string Folder) Of(GameFiles game, string folder, string? package)
    {
        var parts = folder.Split('/');
        if (package is null && parts is ["pre" or "Pre" or "PRE", var name, _, ..])
        {
            package = name;
            folder = string.Join('/', parts[2..]);
        }

        if (package is null || !package.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase) || !game.Has(LevelList))
        {
            return (game, string.Join('/', parts));
        }

        var level = package[..^SceneSuffix.Length];
        return (new PackagedGameFiles(game, [level, package, level + "Ped", level + "col", .. Shared]), folder);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        game.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    private protected override bool HasFile(string place) => game.Has(place) || packages.Any(package => game.Has(In(package, place)));

    /// <inheritdoc />
    private protected override byte[]? ReadFile(string place) =>
        game.Read(place) ?? packages.Select(package => game.Read(In(package, place))).FirstOrDefault(static file => file is not null);

    /// <inheritdoc />
    private protected override IEnumerable<string> FilesBelow(string folder) => game.Below(folder, string.Empty)
        .Concat(packages.SelectMany(package => game.Below(In(package, folder), string.Empty).Select(place => place[In(package, string.Empty).Length..])));

    /// <inheritdoc />
    private protected override IArchiveFileSystem? OpenPackage(string stem, string extension) => null;

    private static string In(string package, string place) => $"pre/{package}/{place}";
}
