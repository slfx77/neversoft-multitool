// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>The park editor of American Wasteland, whose files are in packages: one for the pieces and two for each theme.</summary>
/// <remarks>
///     The packages are read in place, because a folder unpacked by an older version of this tool holds the pieces' package
///     without its files. The other languages' packages (<c>cap_assets_f</c> and so on) hold the same lists and models. The
///     names of a theme's packages are those in the game's <c>Level_sk5ed</c> to <c>Level_sk5ed6</c>.
/// </remarks>
/// <param name="root">The folder that holds the game's data.</param>
internal sealed class ThugParkPackage(string root) : ThugParkSource(root)
{
    private const string Place = "worlds/createapark/cap_assets/cap_assets.pak.ps2";
    private const string NameScript = "pak/qb.pak/scripts/game/misc/compress.qb.ps2";
    private const string PieceScript = "cap_assets_scripts.qb";

    /// <inheritdoc />
    internal override string NamePath => Require(NameScript);

    /// <inheritdoc />
    internal override string PiecePath => Require(Place);

    /// <summary>Opens the editor in a folder, or returns null when the folder has none of this kind.</summary>
    internal static ThugParkPackage? TryOpen(string folder) => FindFile(folder, Place) is null ? null : new ThugParkPackage(folder);

    /// <summary>Whether a path is the package with the piece lists.</summary>
    internal static bool Is(string path) =>
        Path.GetFileName(path).Equals(Path.GetFileName(Place), StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the script with the piece lists.</summary>
    /// <exception cref="InvalidDataException">The file is no such package.</exception>
    internal static QbFile ReadScript(string package)
    {
        using var archive = Open(package);
        var script = archive.Entries.FirstOrDefault(entry =>
                         Path.GetFileName(entry.FullName).StartsWith(PieceScript, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidDataException($"{package} holds no piece list of a park editor.");
        return QbFile.Parse(archive.ReadEntry(script), script.FullName);
    }

    /// <inheritdoc />
    internal override QbFile ReadPieceScript() => ReadScript(PiecePath);

    /// <inheritdoc />
    internal override byte[] ReadPieceScene()
    {
        using var archive = Open(PiecePath);
        return ReadLargest(archive, ".mdl");
    }

    /// <inheritdoc />
    internal override ThugParkScenery ReadPieces() => Read(Place);

    /// <inheritdoc />
    internal override byte[] ReadCollision()
    {
        using var archive = Open(PiecePath);
        return ReadLargest(archive, ".col");
    }

    /// <inheritdoc />
    internal override ThugParkScenery ReadSky(int theme) => Read($"skies/cap_shell{theme}_sky/cap_shell{theme}_sky.pak.ps2");

    /// <inheritdoc />
    internal override ThugParkScenery ReadSurroundings(int theme) =>
        Read($"worlds/createapark/cap_shell{theme}/cap_shell{theme}.pak.ps2");

    private ThugParkScenery Read(string place)
    {
        using var archive = Open(Require(place));
        return new ThugParkScenery(ReadLargest(archive, ".mdl"), ReadLargest(archive, ".tex"), true);
    }

    private static IArchiveFileSystem Open(string package) =>
        ArchiveFileSystem.TryOpen(package) ?? throw new InvalidDataException($"{package} is not a package.");

    // The package with the pieces also holds fourteen small models for the menus.
    private static byte[] ReadLargest(IArchiveFileSystem archive, string extension) => archive.ReadEntry(
        archive.Entries.Where(entry => entry.FullName.EndsWith(extension, StringComparison.OrdinalIgnoreCase)).MaxBy(entry => entry.Size)
        ?? throw new InvalidDataException($"{archive.DisplayPath} holds no {extension} file."));
}
