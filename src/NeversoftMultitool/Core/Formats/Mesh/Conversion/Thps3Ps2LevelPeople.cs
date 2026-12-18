// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Puts the people and animals of a THPS3 level where its nodes have them: pedestrians, the pros and the crowds, birds and
///     sharks. Each stands as the first moment of the animation its script plays when the level begins or, without one that fits,
///     of the one its model falls back to.
/// </summary>
internal static class Thps3Ps2LevelPeople
{
    /// <summary>Adds the people and animals, with a switch for all of them and one for those that are not there from the start.</summary>
    /// <param name="document">The level.</param>
    /// <param name="nodes">The level's nodes.</param>
    /// <param name="files">The level's models.</param>
    /// <param name="level">The level's own script.</param>
    /// <param name="scripts">The global scripts the game loads.</param>
    /// <param name="token">Cancels the work.</param>
    internal static void Append(ModelDocument document, LevelNodes nodes, Thps3Ps2LevelModelFiles files, Thps3ProQb level,
        IReadOnlyList<Thps3ProQb> scripts, CancellationToken token)
    {
        if (nodes.People.Count == 0 || !LevelPeople.AddSwitches(document, nodes, "Pedestrian, Pedestrian_Pro or AnimatingObject"))
        {
            return;
        }

        var people = LevelPeople.Into(document, 1);
        var clips = new Dictionary<string, IReadOnlyList<Thps3Ps2LevelAnims.Clip>>(StringComparer.OrdinalIgnoreCase);
        var kinds = new Dictionary<(string Model, uint? Plays), (SkaAnimation? Clip, Func<string, ModelDocument> Build)?>();
        foreach (var person in nodes.People.Where(person => nodes.IsThere(person.Gates)))
        {
            token.ThrowIfCancellationRequested();
            if (person.Skin is not { } model)
            {
                continue;
            }

            var key = (model.ToLowerInvariant(), person.Plays);
            if (!kinds.TryGetValue(key, out var kind))
            {
                if (!clips.TryGetValue(model, out var loaded))
                {
                    clips[model] = loaded = Thps3Ps2LevelAnims.Read(level, scripts, model, token);
                }

                kinds[key] = kind = TryRead(files, model, Thps3Ps2LevelAnims.Order(loaded, person.Plays));
            }

            try
            {
                if (kind is { } figure)
                {
                    people.Add((model.ToLowerInvariant(), figure.Clip, 0), figure.Build, model, person.Name, person.Place);
                }
            }
            catch (Exception failure) when (Thps4Ps2LevelSources.IsInputFailure(failure))
            {
                // The game's files lack something for this one.
            }
        }

        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    // A level without one of its people is still worth showing.
    private static (SkaAnimation? Clip, Func<string, ModelDocument> Build)? TryRead(Thps3Ps2LevelModelFiles files, string model,
        IReadOnlyList<string> clips)
    {
        try
        {
            return files.ReadPerson(model, clips);
        }
        catch (Exception failure) when (Thps4Ps2LevelSources.IsInputFailure(failure))
        {
            return null;
        }
    }
}
