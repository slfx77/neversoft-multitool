// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>An assembled custom skater.</summary>
/// <param name="Name">The skater's name.</param>
/// <param name="Model">The version-4 model file.</param>
/// <param name="Header">The part header for the model, naming its bones.</param>
/// <param name="Geometry">The built parts.</param>
/// <param name="Textures">The texture slots filled.</param>
/// <param name="Scale">
///     The size the game draws the skater at, in 4096ths: the builder (0x800740E8) sets the item's scale to 0x1000,
///     or to 0xB54 for a child. The model does not hold it. Build mode 2 leaves the scale as it was, taken here as full
///     size.
/// </param>
internal sealed record ThpsCreateSkater(
    string Name, byte[] Model, string Header, ThpsCreateGeometry Geometry, IReadOnlyList<ThpsCreateTextureSlot> Textures,
    int Scale);

/// <summary>Everything THPS2's skater builder reads, loaded from one build, and the builder itself.</summary>
/// <remarks>
///     The parts come from sk2def.psx and sk2def.psh, the choices from cretex.bin, the pre-made skaters from
///     creedit.bin, the hue and weight tables from the boot executable, and the animated skeleton the front end
///     draws a built skater on from anims_fe.psx; the three heads the game adds in code are read from the executable
///     too. The texture files are read from the same folder, by name, as the game reads them. Each skater is built in
///     the build mode its pre-made record holds.
/// </remarks>
internal sealed class ThpsCreateKit
{
    internal const string SourceModelName = "sk2def.psx";
    internal const string SourceHeaderName = "sk2def.psh";
    internal const string SkeletonName = "anims_fe.psx";
    internal const int FullScale = 0x1000;
    internal const int ChildScale = 0xB54;
    private const int ChildBuildMode = 1;

    private readonly Dictionary<string, string> _files;

    private ThpsCreateKit(Dictionary<string, string> files, ThpsCreateParts parts, IReadOnlyList<ThpsCreateHead>? codeHeads,
        IReadOnlyList<ThpsCreatePremade> premades, ThpsCreateExecutableTables tables, PsxV4RawModel source,
        IReadOnlyList<ThpsCreateSourcePart> sourceParts, PsxV4RawModel skeleton)
    {
        _files = files;
        Parts = parts;
        CodeHeads = codeHeads;
        Premades = premades;
        Tables = tables;
        Source = source;
        SourceParts = sourceParts;
        Skeleton = skeleton;
    }

    internal ThpsCreateParts Parts { get; }

    /// <summary>The heads the game adds in code after cretex.bin's; null when the executable names them in a way the reader does not follow.</summary>
    internal IReadOnlyList<ThpsCreateHead>? CodeHeads { get; }

    internal IReadOnlyList<ThpsCreatePremade> Premades { get; }

    internal ThpsCreateExecutableTables Tables { get; }

    internal PsxV4RawModel Source { get; }

    internal IReadOnlyList<ThpsCreateSourcePart> SourceParts { get; }

    internal PsxV4RawModel Skeleton { get; }

    /// <summary>Loads the kit from a build folder: the disc root or the folder holding the game's files.</summary>
    /// <exception cref="ThpsCreateAssemblyException">A file the builder reads is missing or not of its kind.</exception>
    internal static ThpsCreateKit Load(string folder, CancellationToken token)
    {
        var data = DataFolder(folder) ??
            throw new ThpsCreateAssemblyException($"No folder under {folder} holds {ThpsCreatePartsFile.FileName}.");
        var files = Directory.EnumerateFiles(data).GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key!, static group => group.First(), StringComparer.OrdinalIgnoreCase);
        var executable = PsxEngineProfileResolver.FindPlayStationExecutable(folder, token) ??
            (Path.GetDirectoryName(data) is { } parent ? PsxEngineProfileResolver.FindPlayStationExecutable(parent, token) : null) ??
            throw new ThpsCreateAssemblyException("The build's boot executable was not found.");
        var image = File.ReadAllBytes(executable);
        var tables = ThpsCreateExecutableTables.Read(image) ??
            throw new ThpsCreateAssemblyException($"{Path.GetFileName(executable)} does not hold THPS2's skater-builder tables.");
        var parts = ThpsCreatePartsFile.Read(Required(files, ThpsCreatePartsFile.FileName)) ??
            throw new ThpsCreateAssemblyException($"{ThpsCreatePartsFile.FileName} is not a part list.");
        var codeHeads = ThpsCreateCodeHeads.Read(image, parts);
        var premades = files.TryGetValue(ThpsCreatePremades.FileName, out var overlay)
            ? ThpsCreatePremades.Read(File.ReadAllBytes(overlay), parts)
            : [];
        try
        {
            var source = PsxV4RawModel.Read(Required(files, SourceModelName));
            var sourceParts = ThpsCreateSourceParts.Read(Required(files, SourceHeaderName), source.Meshes.Count);
            var skeleton = PsxV4RawModel.Read(Required(files, SkeletonName));
            return new ThpsCreateKit(files, parts, codeHeads, premades, tables, source, sourceParts, skeleton);
        }
        catch (InvalidDataException exception)
        {
            throw new ThpsCreateAssemblyException(exception.Message, exception);
        }
    }

    /// <summary>Assembles a pre-made skater.</summary>
    /// <param name="premade">One of <see cref="Premades" />.</param>
    /// <param name="stem">The file stem the model will be saved under; it names the header's defines.</param>
    /// <exception cref="ThpsCreateAssemblyException">The skater cannot be built from the build's files.</exception>
    internal ThpsCreateSkater Assemble(ThpsCreatePremade premade, string stem)
    {
        var head = HeadOf(premade);
        var torso = Parts.UpperBodies[premade.Torso];
        var upper = premade.Logo is { } logo ? Parts.UpperBodies[logo] : torso;
        var legs = Parts.LowerBodies[premade.Legs];
        var secondTexture = Parts.LowerGeometries.FirstOrDefault(geometry =>
            string.Equals(geometry.Geometry, legs.Geometry, StringComparison.OrdinalIgnoreCase))?.SecondTexture ?? false;
        var chestLogo = Parts.UpperBodies.Any(shirt =>
            shirt.LogoOf is not null && string.Equals(shirt.Chest, upper.Chest, StringComparison.OrdinalIgnoreCase));
        var look = new ThpsCreateLook(head, upper, torso, legs, secondTexture, Parts.Socks[premade.Socks],
            Parts.Shoes[premade.Shoes], chestLogo, [premade.CapHue, premade.ShirtHue, premade.SleeveHue, premade.PantsHue]);
        var geometry = ThpsCreateGeometryBuilder.Build(Source, SourceParts,
            new ThpsCreateGroups(head.Geometry, upper.Geometry, legs.Geometry), Tables.WeightTables, premade.Weight,
            premade.BuildMode);
        var textures = Source.Textures.Clone();
        var slots = ThpsCreateTextures.Apply(geometry, textures, look, Tables, Read);
        var model = ThpsCreateSkaterWriter.WriteModel(Skeleton, Source, geometry, textures);
        return new ThpsCreateSkater(premade.Name, model, ThpsCreateSkaterWriter.WriteHeader(stem, Skeleton, geometry),
            geometry, slots, premade.BuildMode == ChildBuildMode ? ChildScale : FullScale);
    }

    private ThpsCreateHead HeadOf(ThpsCreatePremade premade)
    {
        if (premade.Head is { } headIndex)
        {
            return Parts.Heads[headIndex];
        }

        if (premade.CodeHead is { } codeHead && CodeHeads is { } added && codeHead < added.Count)
        {
            return added[codeHead];
        }

        throw new ThpsCreateAssemblyException(
            $"{premade.Name} wears a head the game adds in code, which this build's executable does not spell out.");
    }

    private byte[]? Read(string name) => _files.TryGetValue(name, out var path) ? File.ReadAllBytes(path) : null;

    private static string? DataFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return null;
        }

        return new[] { folder }.Concat(Directory.EnumerateDirectories(folder)).FirstOrDefault(candidate =>
            Directory.EnumerateFiles(candidate).Any(file =>
                string.Equals(Path.GetFileName(file), ThpsCreatePartsFile.FileName, StringComparison.OrdinalIgnoreCase)));
    }

    private static byte[] Required(Dictionary<string, string> files, string name) =>
        files.TryGetValue(name, out var path)
            ? File.ReadAllBytes(path)
            : throw new ThpsCreateAssemblyException($"The build has no {name}.");
}
