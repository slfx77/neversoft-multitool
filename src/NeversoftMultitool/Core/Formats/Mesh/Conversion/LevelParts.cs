// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Puts the parts of a level's scene and collision where its nodes have them. The files store a movable part around its own
///     origin, and they also have the parts that are not there when the level starts.
/// </summary>
internal static class LevelParts
{
    /// <summary>The level as the game shows it, with a switch in the document for every kind of part that is not always there.</summary>
    /// <param name="nodes">The level's nodes.</param>
    /// <param name="scene">The scene as it is stored.</param>
    /// <param name="document">The document.</param>
    /// <returns>What is there, each part in its place.</returns>
    internal static Ps2GeomScene Place(LevelNodes nodes, Ps2GeomScene scene, ModelDocument document)
    {
        AddSwitches(nodes, scene.Leaves.Select(static leaf => leaf.ActivationChecksum), document);
        var leaves = new List<Ps2GeomLeaf>(scene.Leaves.Count);
        foreach (var leaf in scene.Leaves)
        {
            if (!nodes.Parts.TryGetValue(leaf.ActivationChecksum, out var part))
            {
                leaves.Add(leaf);
            }
            else if (!part.IsOccluder && nodes.IsThere(part.Gates))
            {
                leaves.Add(part.Place is { } place ? leaf.MovedTo(place) : leaf);
            }
        }

        return new Ps2GeomScene { Leaves = leaves, MdlPreamble = scene.MdlPreamble, Bones = scene.Bones, Inch = scene.Inch };
    }

    /// <summary>Where the game shows the parts of an Xbox or Windows scene, with the same switches in the document.</summary>
    /// <param name="nodes">The level's nodes.</param>
    /// <param name="scene">The scene as it is stored.</param>
    /// <param name="document">The document.</param>
    /// <returns>The place of each movable part, and null for a part that is not there. The others are stored in their place.</returns>
    internal static IReadOnlyDictionary<XbxSector, Matrix4x4?> Place(LevelNodes nodes, XbxScene.XbxScene scene, ModelDocument document)
    {
        AddSwitches(nodes, scene.Sectors.Select(static sector => sector.Checksum), document);
        var places = new Dictionary<XbxSector, Matrix4x4?>(ReferenceEqualityComparer.Instance);
        foreach (var sector in scene.Sectors)
        {
            if (!nodes.Parts.TryGetValue(sector.Checksum, out var part))
            {
                continue;
            }

            if (part.IsOccluder || !nodes.IsThere(part.Gates))
            {
                places[sector] = null;
            }
            else if (part.Place is { } place)
            {
                places[sector] = place;
            }
        }

        return places;
    }

    /// <summary>The collision of a level that a document shows, with each part in its place.</summary>
    /// <param name="collision">The collision as it is stored.</param>
    /// <param name="scene">The level's scene.</param>
    /// <param name="document">The document. Its switches decide which parts are there.</param>
    /// <param name="token">Cancels the reading.</param>
    internal static ColScene Place(ColScene collision, AssetSource scene, ModelDocument document, CancellationToken token)
    {
        var choices = document.VisibilityGroups.ToDictionary(static group => group.Id, static group => group.IsEnabled);
        if (LevelNodes.TryRead(scene, choices, token) is not { } nodes)
        {
            return collision;
        }

        var objects = new List<ColObject>(collision.Objects.Length);
        foreach (var stored in collision.Objects)
        {
            if (!nodes.Parts.TryGetValue(stored.Checksum, out var part))
            {
                objects.Add(stored);
            }
            else if (!part.IsOccluder && nodes.IsThere(part.Gates))
            {
                objects.Add(part.Place is { } place ? Moved(stored, place) : stored);
            }
        }

        return new ColScene { Version = collision.Version, Objects = [.. objects] };
    }

    /// <summary>Adds a switch to a document for every kind of part of a scene that is not there from the start.</summary>
    /// <param name="nodes">The level's nodes.</param>
    /// <param name="parts">The checksums of the names of the scene's parts.</param>
    /// <param name="document">The document.</param>
    internal static void AddSwitches(LevelNodes nodes, IEnumerable<uint> parts, ModelDocument document) =>
        nodes.AddSwitches(document, parts.Distinct().Where(nodes.Parts.ContainsKey).Select(name => nodes.Parts[name])
            .Where(static part => !part.IsOccluder).Select(static part => part.Gates));

    private static ColObject Moved(ColObject stored, Matrix4x4 place)
    {
        var corners = Array.ConvertAll(stored.Vertices, corner => Vector3.Transform(corner, place));
        return new ColObject
        {
            Checksum = stored.Checksum,
            Flags = stored.Flags,
            BBoxMin = corners.Aggregate(new Vector3(float.PositiveInfinity), Vector3.Min),
            BBoxMax = corners.Aggregate(new Vector3(float.NegativeInfinity), Vector3.Max),
            Vertices = corners,
            Faces = stored.Faces,
            Intensities = stored.Intensities,
            VertexColorsRgba = stored.VertexColorsRgba
        };
    }
}
