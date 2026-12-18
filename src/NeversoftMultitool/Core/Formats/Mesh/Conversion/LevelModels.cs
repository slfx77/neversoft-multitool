// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Puts the cars and items of a THPS3, THPS4, Underground or Underground 2 level where its nodes have them. The level's nodes
///     name their files.
/// </summary>
internal static class LevelModels
{
    /// <summary>How the names of everything that belongs to a placed model begin.</summary>
    internal const string Prefix = "model__";

    /// <summary>Adds the models to a level, with a switch for every kind that is not there from the start.</summary>
    /// <param name="document">The level.</param>
    /// <param name="nodes">The level's nodes.</param>
    /// <param name="level">The level's scene.</param>
    /// <param name="token">Cancels the work.</param>
    /// <param name="scale">What the level's size is multiplied with.</param>
    internal static void Append(
        ModelDocument document, LevelNodes nodes, AssetSource level, CancellationToken token, float scale = 1)
    {
        using var files = LevelFiles.Of(level);
        if (files is not null)
        {
            Append(document, nodes, files.ReadModel, token, scale);
        }
    }

    /// <summary>Adds the models to a level, with a switch for every kind that is not there from the start.</summary>
    /// <param name="document">The level.</param>
    /// <param name="nodes">The level's nodes.</param>
    /// <param name="read">Reads a model by the path that its nodes give, or returns null when the game does not have it.</param>
    /// <param name="token">Cancels the work.</param>
    /// <param name="scale">What the level's size is multiplied with.</param>
    internal static void Append(ModelDocument document, LevelNodes nodes, Func<string, LevelFiles.Append?> read,
        CancellationToken token, float scale = 1)
    {
        nodes.AddSwitches(document, nodes.Models.Select(static model => model.Gates));
        foreach (var places in nodes.Models.Where(model => nodes.IsThere(model.Gates))
                     .GroupBy(static model => model.Path, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (TryRead(read, places.Key) is not { } model)
            {
                continue;
            }

            var name = Path.GetFileName(places.Key);
            var parts = TakeNodes(document, () => model(document, $"{Prefix}{name}__", token));
            if (parts.Count == 0)
            {
                continue;
            }

            foreach (var place in places)
            {
                AddPlace(document, place, parts, scale);
            }
        }
    }

    // A level without one of its models is still worth showing.
    private static LevelFiles.Append? TryRead(Func<string, LevelFiles.Append?> read, string model)
    {
        try
        {
            return read(model);
        }
        catch (Exception failure) when (Thps4Ps2LevelSources.IsInputFailure(failure))
        {
            return null;
        }
    }

    private static List<ModelNode> TakeNodes(ModelDocument document, Action append)
    {
        var first = document.Nodes.Count;
        append();
        var added = document.Nodes.GetRange(first, document.Nodes.Count - first);
        document.Nodes.RemoveRange(first, added.Count);
        foreach (var scene in document.Scenes)
        {
            scene.RootNodeIndices.RemoveAll(index => index >= first);
        }

        return added;
    }

    // Every place has nodes of its own for the same meshes.
    private static void AddPlace(ModelDocument document, LevelNodes.Model place, List<ModelNode> parts, float scale)
    {
        var node = new ModelNode { Name = Prefix + place.Name, Transform = place.Place * Matrix4x4.CreateScale(scale) };
        foreach (var part in parts)
        {
            node.ChildNodeIndices.Add(document.Nodes.Count);
            document.Nodes.Add(new ModelNode { Name = $"{node.Name}__{part.Name}", MeshIndex = part.MeshIndex, Transform = part.Transform });
        }

        document.Scenes[0].RootNodeIndices.Add(document.Nodes.Count);
        document.Nodes.Add(node);
    }
}
