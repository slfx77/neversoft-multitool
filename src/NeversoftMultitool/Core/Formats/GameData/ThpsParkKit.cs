// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>A park cannot be built from a build's files.</summary>
internal sealed class ThpsParkBuildException : Exception
{
    public ThpsParkBuildException()
    {
    }

    public ThpsParkBuildException(string message) : base(message)
    {
    }

    public ThpsParkBuildException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>A park a build ships.</summary>
/// <param name="Number">The number in the park's file name, park<i>N</i>.prk.</param>
/// <param name="Name">The park's name from cdparks.txt; null where the build has none.</param>
/// <param name="Path">The park file.</param>
internal sealed record ThpsShippedPark(int Number, string? Name, string Path);

/// <summary>Everything the retail park builder reads, loaded from one build, and the builder itself.</summary>
/// <remarks>
///     The piece, floor and light tables come from the editor overlay edmod.bin, the grid sizes from the boot
///     executable, and each theme's model bank, texture library and shells (sked<i>T</i>.psx, sked<i>T</i>_l.psx,
///     sked<i>T</i>_w<i>S</i>.psx, numbered from one) from the folder holding the overlay. THPS2's March 2000
///     prototype, which has no overlay, is not supported.
/// </remarks>
internal sealed class ThpsParkKit
{
    internal const string EditorName = "edmod.bin";
    internal const string NamesName = "cdparks.txt";

    private readonly string _data;
    private readonly Dictionary<string, PsxV4RawModel> _models = new(StringComparer.OrdinalIgnoreCase);

    private ThpsParkKit(string data, ThpsParkCatalog catalog, IReadOnlyList<(int Width, int Height)> sizes,
        ThpsParkLighting lighting, ThpsParkFloorSet floor, IReadOnlyList<ThpsShippedPark> parks)
    {
        _data = data;
        Catalog = catalog;
        Sizes = sizes;
        Lighting = lighting;
        Floor = floor;
        Parks = parks;
    }

    internal ThpsParkCatalog Catalog { get; }

    internal IReadOnlyList<(int Width, int Height)> Sizes { get; }

    internal ThpsParkLighting Lighting { get; }

    /// <summary>The floor pieces as theme-zero models.</summary>
    internal ThpsParkFloorSet Floor { get; }

    /// <summary>The parks the build ships, by number.</summary>
    internal IReadOnlyList<ThpsShippedPark> Parks { get; }

    /// <summary>Loads the kit from a build folder: the disc root or the folder holding edmod.bin.</summary>
    /// <exception cref="ThpsParkBuildException">A file or table the builder reads is missing.</exception>
    internal static ThpsParkKit Load(string folder, CancellationToken token)
    {
        var data = DataFolder(folder) ?? throw new ThpsParkBuildException($"No folder under {folder} holds {EditorName}.");
        var editor = File.ReadAllBytes(Path.Combine(data, EditorName));
        var executable = PsxEngineProfileResolver.FindPlayStationExecutable(folder, token) ??
            (Path.GetDirectoryName(data) is { } parent ? PsxEngineProfileResolver.FindPlayStationExecutable(parent, token) : null) ??
            throw new ThpsParkBuildException("The build's boot executable was not found.");
        var catalog = ThpsParkCatalog.Read(editor) ??
            throw new ThpsParkBuildException($"{EditorName} does not hold the park editor's piece tables.");
        var sizes = ThpsParkSizes.Read(File.ReadAllBytes(executable), editor);
        if (sizes.Count == 0)
        {
            throw new ThpsParkBuildException($"{Path.GetFileName(executable)} does not hold the park editor's grid sizes.");
        }

        var lighting = ThpsParkLighting.Read(editor, sizes) ??
            throw new ThpsParkBuildException($"{EditorName} does not hold the park editor's light table.");
        var floor = ThpsParkFloorPieces.Read(editor) ??
            throw new ThpsParkBuildException($"{EditorName} does not choose the park editor's floor pieces in a form this reader knows.");
        var namesPath = Path.Combine(data, NamesName);
        var names = File.Exists(namesPath) ? ThpsParkFile.ReadNames(File.ReadAllText(namesPath)) : new Dictionary<int, string>();
        var parks = Directory.EnumerateFiles(data, "park*.prk")
            .Select(path => (Path: path, Number: Number(Path.GetFileNameWithoutExtension(path))))
            .Where(static park => park.Number >= 0)
            .OrderBy(static park => park.Number)
            .Select(park => new ThpsShippedPark(park.Number, names.GetValueOrDefault(park.Number), park.Path))
            .ToArray();
        return new ThpsParkKit(data, catalog, sizes, lighting, floor, parks);
    }

    /// <summary>Reads a park file.</summary>
    /// <exception cref="ThpsParkBuildException">The file is not a park of this build's layout.</exception>
    internal ThpsPark Read(string path) =>
        ThpsParkFile.Read(File.ReadAllBytes(path), Sizes) ??
        throw new ThpsParkBuildException($"{Path.GetFileName(path)} is not a park this build's editor saves.");

    /// <summary>Builds a park into one model.</summary>
    /// <exception cref="ThpsParkBuildException">The park has no theme or size, or a theme file is missing or unreadable.</exception>
    internal ThpsParkModel Compose(ThpsPark park)
    {
        if (park.Theme is not { } theme || park.SizeClass is not { } size)
        {
            throw new ThpsParkBuildException("The park has no theme or size: only headered parks are built.");
        }

        var floor = ThpsParkFloorPieces.ForTheme(Floor, Catalog, theme) ??
            throw new ThpsParkBuildException("A floor piece names no piece of the editor's tables.");
        var stem = $"sked{theme + 1}";
        var files = new ThpsParkTheme(Model($"{stem}.psx"), Model($"{stem}_l.psx"), Model($"{stem}_w{size + 1}.psx"));
        return ThpsParkComposer.Compose(park, Catalog, floor, Lighting.For(theme, size), files);
    }

    private PsxV4RawModel Model(string name)
    {
        if (_models.TryGetValue(name, out var model))
        {
            return model;
        }

        var path = Path.Combine(_data, name);
        if (!File.Exists(path))
        {
            throw new ThpsParkBuildException($"The build has no {name}.");
        }

        try
        {
            model = PsxV4RawModel.Read(File.ReadAllBytes(path));
        }
        catch (InvalidDataException exception)
        {
            throw new ThpsParkBuildException($"{name}: {exception.Message}", exception);
        }

        _models[name] = model;
        return model;
    }

    private static int Number(string stem) =>
        stem.Length > 4 && stem.StartsWith("park", StringComparison.OrdinalIgnoreCase) &&
        int.TryParse(stem.AsSpan(4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out var number)
            ? number
            : -1;

    private static string? DataFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return null;
        }

        return new[] { folder }.Concat(Directory.EnumerateDirectories(folder)).FirstOrDefault(candidate =>
            File.Exists(Path.Combine(candidate, EditorName)));
    }
}
