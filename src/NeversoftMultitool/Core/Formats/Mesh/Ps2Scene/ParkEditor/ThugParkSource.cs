// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>The files of a park editor in an unpacked PS2 game.</summary>
/// <param name="root">The folder that holds the game's data.</param>
internal abstract class ThugParkSource(string root)
{
    /// <summary>The folder that holds the game's data.</summary>
    protected string Root => root;

    /// <summary>The script with the names of a save's fields.</summary>
    internal abstract string NamePath { get; }

    /// <summary>The script with the piece lists, or the package that holds it.</summary>
    internal abstract string PiecePath { get; }

    /// <summary>Finds the park editor of a game.</summary>
    /// <param name="path">The unpacked game, or the folder in it that holds its data.</param>
    /// <returns>The files, or null when the folder holds no editor this tool knows.</returns>
    internal static ThugParkSource? Find(string path) => !Directory.Exists(path)
        ? null
        : new[] { path }.Concat(Directory.EnumerateDirectories(path).Order(StringComparer.OrdinalIgnoreCase))
            .Select(folder => (ThugParkSource?)ThugParkFolder.TryOpen(folder) ?? ThugParkPackage.TryOpen(folder))
            .FirstOrDefault(source => source is not null);

    /// <summary>Finds the parks the game came with, in order.</summary>
    internal IReadOnlyList<(int Number, string Path)> FindParks()
    {
        var parks = new List<(int, string)>();
        for (var number = 1; FindFile(root, $"customparks/custom{number}.prk") is { } path; number++)
        {
            parks.Add((number, path));
        }

        return parks;
    }

    /// <summary>Reads the script with the piece lists.</summary>
    internal abstract QbFile ReadPieceScript();

    /// <summary>Reads the scene that holds every piece.</summary>
    internal abstract byte[] ReadPieceScene();

    /// <summary>Reads the scene that holds every piece, with its textures.</summary>
    internal abstract ThugParkScenery ReadPieces();

    /// <summary>Reads the collision of the pieces.</summary>
    internal abstract byte[] ReadCollision();

    /// <summary>Reads a theme's sky.</summary>
    /// <param name="theme">The theme's number, from 1.</param>
    internal abstract ThugParkScenery ReadSky(int theme);

    /// <summary>Reads what stands around a park of a theme.</summary>
    /// <param name="theme">The theme's number, from 1.</param>
    internal abstract ThugParkScenery ReadSurroundings(int theme);

    /// <summary>Finds a file of the game without regard to upper and lower case.</summary>
    protected static string? FindFile(string folder, string place) => FileSystemAssetSource.FindRelativeFile(folder, place);

    /// <summary>The first of several places where the game has a file.</summary>
    /// <exception cref="InvalidDataException">The game has none of them.</exception>
    protected string Require(params string[] places) =>
        places.Select(place => FindFile(root, place)).FirstOrDefault(path => path is not null)
        ?? throw new InvalidDataException($"The game's folder has no {places[0]}.");
}
