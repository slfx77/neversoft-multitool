// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>The scenes of a composed PS2 level. The names of what belongs to each begin alike, and they come in this order.</summary>
internal static class LevelLayers
{
    private static readonly string[] Prefixes = ["sky__", "level__", "shell__", LevelModels.Prefix, LevelPeople.Prefix];

    /// <summary>How the names of a mesh's scene begin.</summary>
    /// <param name="name">The name of the mesh, or of one of its materials or textures.</param>
    internal static string PrefixOf(string name) =>
        Assert.Single(Prefixes, prefix => name.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>Whether a mesh belongs to a car, an item, a person or an animal that the level's nodes place.</summary>
    /// <param name="mesh">The mesh.</param>
    internal static bool IsPlaced(ModelMesh mesh) =>
        mesh.Name.StartsWith(LevelModels.Prefix, StringComparison.Ordinal) || mesh.Name.StartsWith(LevelPeople.Prefix, StringComparison.Ordinal);

    /// <summary>Checks that the scenes of a level come one after the other.</summary>
    /// <param name="meshes">The level's meshes.</param>
    internal static void AssertOrder(IEnumerable<ModelMesh> meshes)
    {
        var layers = meshes.Select(static mesh => Array.IndexOf(Prefixes, PrefixOf(mesh.Name))).ToArray();
        Assert.Equal(layers.Order(), layers);
    }
}
