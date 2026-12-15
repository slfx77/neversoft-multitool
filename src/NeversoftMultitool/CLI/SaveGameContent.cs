// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.CLI;

/// <summary>Everything the savegame command found out about a file.</summary>
/// <param name="Name">What the file's name says, or null.</param>
/// <param name="Bytes">The file's length.</param>
/// <param name="Header">The save's header, or null for a park file.</param>
internal sealed record SaveGameContent(NeversoftSaveName? Name, int Bytes, NeversoftSaveHeader? Header)
{
    /// <summary>The decoded save, or null for a park file and when no game was given.</summary>
    internal NeversoftSaveFile? Save { get; private init; }

    internal ThugPark? Park { get; private init; }

    internal CreatedGraphic? Graphic { get; private init; }

    /// <summary>The scripts the file was decoded with, or null.</summary>
    internal NeversoftSaveScripts? Scripts { get; private init; }

    /// <summary>The sizes of the park editor's pieces, or null.</summary>
    internal ThugParkPieces? Pieces { get; private init; }

    internal IReadOnlyList<SavedGoal> Goals { get; private init; } = [];

    /// <summary>The texts of the goals, or null when the game's folder was not given.</summary>
    internal SavedGoalTitles? Titles { get; private init; }

    /// <summary>The skaters in the save, or none when the game's folder was not given.</summary>
    internal IReadOnlyList<(ThugSavedSkater.GameMode? Mode, ThugSkaterSheet Sheet)> Skaters { get; private init; } = [];

    /// <summary>Where the game defines the names the save uses, or null when that was not asked for.</summary>
    internal IReadOnlyList<QbDefinition>? Definitions { get; private init; }

    /// <summary>What the save holds, from its contents or, without them, from its name.</summary>
    internal NeversoftSaveKind? Kind => Save is null ? Name?.Kind : NeversoftSaveKinds.Of(Save.Data) ?? Name?.Kind;

    /// <summary>Reads a file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="game">The unpacked folder of the game, its compress.qb, or null.</param>
    /// <param name="withDefinitions">Whether to find out where the game defines the names the save uses.</param>
    /// <param name="catalog">The texts.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <exception cref="InvalidDataException">The file is none this tool reads, or the game does not fit it.</exception>
    internal static SaveGameContent Read(string path, string? game, bool withDefinitions, IStringCatalog catalog, CancellationToken token)
    {
        var file = File.ReadAllBytes(path);
        var name = NeversoftSaveName.TryRead(Path.GetFileName(path));
        var scripts = game is null ? [] : NeversoftSaveScripts.Find(game, token);
        if (game is not null && scripts.Count == 0)
        {
            throw new InvalidDataException(CliHelp.Format(catalog, "CLI.SaveGame.NoTables", game));
        }

        var folder = Directory.Exists(game) ? game : null;
        if (NeversoftSaveHeader.TryRead(file) is not { } header)
        {
            return ReadParkFile(new SaveGameContent(name, file.Length, null), file, scripts, folder, catalog, token);
        }

        var content = new SaveGameContent(name, file.Length, header);
        if (scripts.Count == 0)
        {
            return content;
        }

        var (fit, save) = NeversoftSaveScripts.Fit(scripts, names => NeversoftSaveFile.Read(file, names));
        var park = ThugPark.TryRead(save.Data);
        var goals = SavedGoal.Read(save.Data);
        return content with
        {
            Save = save,
            Scripts = fit,
            Park = park,
            Graphic = CreatedGraphic.TryRead(save.Data),
            Goals = goals,
            Pieces = park is null || folder is null ? null : ThugParkKit.TryReadPieces(folder, token),
            Titles = goals.Count == 0 || folder is null ? null : SavedGoalTitles.Read(fit.BuildFolder(folder), token),
            Skaters = folder is null ? [] : ReadSkaters(save, folder, token),
            Definitions = withDefinitions && folder is not null
                ? QbDefinitions.Find(fit.BuildFolder(folder), NamesIn(save), token)
                : null
        };
    }

    private static (ThugSavedSkater.GameMode?, ThugSkaterSheet)[] ReadSkaters(NeversoftSaveFile save, string folder, CancellationToken token)
    {
        var skaters = ThugSavedSkater.Read(save.Data);
        return skaters.Count > 0 && ThugSkaterKit.TryReadScripts(folder, token) is { } editor
            ? [.. skaters.Select(skater => (skater.Mode, ThugSkaterSheet.Create(editor, skater.Appearance)))]
            : [];
    }

    // A map alone needs no tables, so the first set found only names its pieces.
    private static SaveGameContent ReadParkFile(SaveGameContent content, byte[] file, IReadOnlyList<NeversoftSaveScripts> scripts,
        string? folder, IStringCatalog catalog, CancellationToken token)
    {
        var pieces = folder is null ? null : ThugParkKit.TryReadPieces(folder, token);
        if (ThugParkMap.HasKnownVersion(file))
        {
            return content with
            {
                Park = ThugPark.ReadFile(file, null),
                Scripts = scripts.Count == 1 ? scripts[0] : null,
                Pieces = pieces
            };
        }

        try
        {
            var (fit, park) = NeversoftSaveScripts.Fit(scripts, names => ThugPark.ReadFile(file, names));
            return content with { Park = park, Scripts = fit, Pieces = pieces };
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException(catalog.GetString("CLI.SaveGame.Unknown"), ex);
        }
    }

    private static HashSet<uint> NamesIn(NeversoftSaveFile save)
    {
        var names = new HashSet<uint>();
        Add(save.Summary);
        Add(save.Data);
        names.Remove(0);
        return names;

        void Add(object? value)
        {
            switch (value)
            {
                case uint name:
                    names.Add(name);
                    break;
                case IReadOnlyList<QbStructBuffer.Component> fields:
                    foreach (var field in fields)
                    {
                        Add(field.Value);
                    }

                    break;
                case QbStructBuffer.Array array:
                    foreach (var element in array.Elements)
                    {
                        Add(element);
                    }

                    break;
            }
        }
    }
}
