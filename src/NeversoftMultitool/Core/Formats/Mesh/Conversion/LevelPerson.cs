// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The node of a person or an animal in a level.</summary>
/// <param name="Name">The node's name.</param>
/// <param name="Key">The checksum of the name.</param>
/// <param name="Place">Where they start and which way they look.</param>
/// <param name="Gates">When they are there.</param>
internal sealed record LevelPerson(string Name, uint Key, Matrix4x4 Place, LevelNodes.Gates Gates)
{
    /// <summary>The file with the whole body, below <c>models</c>, or null when the game puts it together from a profile.</summary>
    internal string? Skin { get; init; }

    /// <summary>The profile in the game's scripts that says which parts the body has.</summary>
    internal uint? Profile { get; init; }

    /// <summary>The skeleton.</summary>
    internal uint? Skeleton { get; init; }

    /// <summary>The lists of the animations they have. A later one replaces names of an earlier one.</summary>
    internal IReadOnlyList<uint> Clips { get; init; } = [];

    /// <summary>The animation they have until a script starts another one, or null for the usual one.</summary>
    internal uint? DefaultClip { get; init; }

    /// <summary>The script they start with.</summary>
    internal uint? Script { get; init; }

    /// <summary>Where the first node that they link to is, for THPS3.</summary>
    internal Vector3? Next { get; init; }

    /// <summary>The animation their script plays when the level begins, by the name their model loads it under, for THPS3.</summary>
    internal uint? Plays { get; init; }
}
