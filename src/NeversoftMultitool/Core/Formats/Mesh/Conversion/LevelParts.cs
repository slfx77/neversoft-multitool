// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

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
        nodes.AddSwitches(document, scene.Leaves.Select(static leaf => leaf.ActivationChecksum).Distinct()
            .Where(nodes.Parts.ContainsKey).Select(name => nodes.Parts[name]).Where(static part => !part.IsOccluder)
            .Select(static part => part.Gates));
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
