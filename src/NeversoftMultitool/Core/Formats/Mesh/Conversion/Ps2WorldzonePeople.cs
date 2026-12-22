// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Puts the people and animals of an American Wasteland, Project 8 or Proving Ground zone where its nodes have them, each one as
///     they are when the zone begins.
/// </summary>
internal static class Ps2WorldzonePeople
{
    /// <summary>Adds the people to a zone, with a switch for all of them and one for those that only a script creates.</summary>
    /// <param name="document">The zone.</param>
    /// <param name="zone">The zone's package in the game.</param>
    /// <param name="package">The zone's package.</param>
    /// <param name="entries">The files in it.</param>
    /// <param name="people">The zone's people, from its nodes.</param>
    /// <param name="visibility">Which story states are on.</param>
    /// <param name="choices">What the viewer chose, by the switch.</param>
    /// <param name="scale">How much larger the document is than the game.</param>
    /// <param name="token">Cancels the work.</param>
    internal static void Append(ModelDocument document, AssetSource zone, byte[] package,
        IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> entries, IReadOnlyList<Ps2WorldzonePeds.Ped> people,
        Ps2WorldzoneVisibility visibility, IReadOnlyDictionary<string, bool>? choices, float scale, CancellationToken token)
    {
        using var town = people.Count == 0 ? null : TryOpen(zone, new WorldzonePedFiles.Package(package, entries), token);
        if (town is null)
        {
            return;
        }

        var showsPeople = choices?.GetValueOrDefault(LevelNodes.PeopleId, true) != false;
        var showsScripted = choices?.GetValueOrDefault(LevelNodes.ScriptedPeopleId) == true;
        document.VisibilityGroups.Add(new ModelVisibilityGroup
        {
            Id = LevelNodes.PeopleId,
            Label = "People and animals",
            DefaultEnabled = true,
            IsEnabled = showsPeople,
            Source = ModelVisibilityGroupSource.TriggerCondition,
            SourceReference = $"nodes of the class Pedestrian ({people.Count} nodes)"
        });
        var scripted = people.Count(static person => Ps2WorldzoneVisibility.IsScripted(person.Gates));
        if (scripted > 0)
        {
            document.VisibilityGroups.Add(new ModelVisibilityGroup
            {
                Id = LevelNodes.ScriptedPeopleId,
                Label = "People and animals that a script creates",
                DefaultEnabled = false,
                IsEnabled = showsScripted,
                Source = ModelVisibilityGroupSource.TriggerCondition,
                SourceReference = $"nodes without CreatedAtStart ({scripted} nodes)"
            });
        }

        if (!showsPeople)
        {
            return;
        }

        // Those who are there from the start draw their clothes first, so a switch does not change how they look.
        var level = LevelPeople.Into(document, scale);
        foreach (var person in people.Where(person => visibility.IsThere(person.Gates, showsScripted))
                     .OrderBy(static person => !person.Gates.CreatedAtStart))
        {
            token.ThrowIfCancellationRequested();
            TryAdd(level, town, person, token);
        }
    }

    private static WorldzoneTown? TryOpen(AssetSource zone, WorldzonePedFiles.Package package, CancellationToken token)
    {
        try
        {
            return WorldzoneTown.TryOpen(zone, package, token);
        }
        catch (Exception failure) when (Thps4Ps2LevelSources.IsInputFailure(failure))
        {
            return null;
        }
    }

    // A zone without one of its people is still worth showing.
    private static void TryAdd(LevelPeople level, WorldzoneTown town, Ps2WorldzonePeds.Ped person, CancellationToken token)
    {
        try
        {
            if (town.Meet(person) is { } figure)
            {
                level.Add(figure, name => town.Build(figure, name, token), Name(person.Profile), Name(person.Name),
                    Matrix4x4.CreateFromQuaternion(town.Direction(person)) * Matrix4x4.CreateTranslation(person.Position));
            }
        }
        catch (Exception failure) when (Thps4Ps2LevelSources.IsInputFailure(failure))
        {
            // The game's files lack something for this one.
        }
    }

    private static string Name(uint checksum) => QbKey.QbKey.TryResolve(checksum) ?? $"0x{checksum:X8}";
}
