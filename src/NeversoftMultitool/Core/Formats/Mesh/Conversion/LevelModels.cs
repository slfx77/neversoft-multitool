// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Puts the cars and items of a THPS4, Underground or Underground 2 level where its nodes have them. The level's nodes name
///     their files, which are below the folder <c>Models</c> beside the folder of the levels.
/// </summary>
internal static class LevelModels
{
    /// <summary>How the names of everything that belongs to a placed model begin.</summary>
    internal const string Prefix = "model__";

    private const string Folder = "Models/";

    /// <summary>Adds the models to a level, with a switch for every kind that is not there from the start.</summary>
    /// <param name="document">The level.</param>
    /// <param name="nodes">The level's nodes.</param>
    /// <param name="level">The level's scene.</param>
    /// <param name="token">Cancels the work.</param>
    internal static void Append(ModelDocument document, LevelNodes nodes, AssetSource level, CancellationToken token)
    {
        nodes.AddSwitches(document, nodes.Models.Select(static model => model.Gates));
        foreach (var places in nodes.Models.Where(model => nodes.IsThere(model.Gates))
                     .GroupBy(static model => model.Path, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (TryRead(level, places.Key) is not { } model)
            {
                continue;
            }

            var name = Path.GetFileName(places.Key);
            var parts = TakeNodes(document, () => model.AppendTo(document, $"{Prefix}{name}__", null, token));
            if (parts.Count == 0)
            {
                continue;
            }

            foreach (var place in places)
            {
                AddPlace(document, place, parts);
            }
        }
    }

    // A level without one of its models is still worth showing.
    private static Ps2GeomLayer? TryRead(AssetSource level, string model)
    {
        try
        {
            return ReadFile(level, model + ".geom.ps2") is { } scene && ReadFile(level, model + ".tex.ps2") is { } textures
                ? Ps2GeomLayer.Read(scene, textures)
                : null;
        }
        catch (Exception failure) when (Thps4Ps2LevelSources.IsInputFailure(failure))
        {
            return null;
        }
    }

    // Levels/<level>/<level>.geom.ps2 and Models/<model>.geom.ps2 are below the same folder, or in the same archive.
    private static byte[]? ReadFile(AssetSource level, string path)
    {
        if (level is ArchiveAssetSource { Backend: var archive })
        {
            return archive.FindByPath(Folder + path) is { } entry ? archive.ReadEntryBytes(entry) : null;
        }

        return Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(level.FileSystemPath))) is { } root &&
               FileSystemAssetSource.FindRelativeFile(root, Folder + path) is { } file
            ? File.ReadAllBytes(file)
            : null;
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
    private static void AddPlace(ModelDocument document, LevelNodes.Model place, List<ModelNode> parts)
    {
        var node = new ModelNode { Name = Prefix + place.Name, Transform = place.Place };
        foreach (var part in parts)
        {
            node.ChildNodeIndices.Add(document.Nodes.Count);
            document.Nodes.Add(new ModelNode { Name = $"{node.Name}__{part.Name}", MeshIndex = part.MeshIndex, Transform = part.Transform });
        }

        document.Scenes[0].RootNodeIndices.Add(document.Nodes.Count);
        document.Nodes.Add(node);
    }
}
