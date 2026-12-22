// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Archives;
using QbKeyHash = NeversoftMultitool.Core.QbKey.QbKey;
using static NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Ps2WorldzoneQbObjectResolver;
using static NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Ps2WorldzoneQbValues;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Reads where the nodes of an American Wasteland, Project 8 or Proving Ground zone put people and animals.</summary>
/// <remarks>
///     A node of the class <c>Pedestrian</c> names a <c>profile</c>: the parts, the skeleton and the behaviour of whoever stands
///     there. Its <c>CreatedAtStart</c>, <c>createdfromvariable</c> and <c>createdfromtod</c> say when, as for every other node.
/// </remarks>
internal static class Ps2WorldzonePeds
{
    private static readonly uint ClassKey = QbKeyHash.HashLower("Class");
    private static readonly uint Pedestrian = QbKeyHash.HashLower("Pedestrian");
    private static readonly uint NameKey = QbKeyHash.HashLower("name");
    private static readonly uint ProfileKey = QbKeyHash.HashLower("profile");
    private static readonly uint PositionKey = QbKeyHash.HashLower("pos");
    private static readonly uint AnglesKey = QbKeyHash.HashLower("Angles");
    private static readonly uint SkeletonKey = QbKeyHash.HashLower("SkeletonName");
    private static readonly uint ScriptKey = QbKeyHash.HashLower("TriggerScript");
    private static readonly uint ClipKey = QbKeyHash.HashLower("defaultanimname");
    private static readonly uint VariableKey = QbKeyHash.HashLower("createdfromvariable");
    private static readonly uint TimeOfDayKey = QbKeyHash.HashLower("createdfromtod");
    private static readonly uint CreatedAtStart = QbKeyHash.HashLower("CreatedAtStart");
    private static readonly uint AbsentInNetGames = QbKeyHash.HashLower("AbsentInNetGames");

    /// <summary>Someone that a node puts in the zone.</summary>
    /// <param name="Name">The checksum of the node's name.</param>
    /// <param name="Profile">The checksum of the profile's name.</param>
    /// <param name="Position">Where they stand.</param>
    /// <param name="Rotation">Which way they face.</param>
    /// <param name="Skeleton">The skeleton that the node names, or zero when the profile decides.</param>
    /// <param name="Clip">The animation that the node names, or zero when the profile decides.</param>
    /// <param name="Gates">When they are there.</param>
    internal readonly record struct Ped(
        uint Name, uint Profile, Vector3 Position, Quaternion Rotation, uint Skeleton, uint Clip, Ps2WorldzoneNodeGates Gates)
    {
        /// <summary>The checksum of the script they start with, or zero.</summary>
        internal uint Script { get; init; }

        /// <summary>Where the node is that they are linked to first.</summary>
        internal Vector3? Next { get; init; }
    }

    /// <summary>Reads the people of a zone in the order of its nodes.</summary>
    /// <param name="package">The zone's package.</param>
    /// <param name="entries">The files in it.</param>
    /// <param name="token">Cancels the reading.</param>
    internal static IReadOnlyList<Ped> Read(byte[] package, IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> entries, CancellationToken token)
    {
        var people = new List<Ped>();
        foreach (var (type, entry) in entries)
        {
            token.ThrowIfCancellationRequested();
            if (type != NodeQbTypeHash || Ps2WorldzonePlacedModels.ReadGlobals(package, entry) is not { } globals)
            {
                continue;
            }

            var structures = new Ps2WorldzoneQbStructResolver(globals);
            foreach (var (item, array) in globals.Values.OfType<ArrayValue>()
                         .SelectMany(static array => array.Items.OfType<StructValue>().Select(item => (item, array))))
            {
                if (structures.TryResolveInline(item, out var node) && TryGetName(node, ClassKey, out var kind) && kind == Pedestrian &&
                    TryGetName(node, NameKey, out var name) && TryGetName(node, ProfileKey, out var profile) &&
                    TryGetVector(node, PositionKey, out var position) && IsFinite(position))
                {
                    if (!TryGetVector(node, AnglesKey, out var angles) || !IsFinite(angles))
                    {
                        angles = Vector3.Zero;
                    }

                    TryGetName(node, ScriptKey, out var script);
                    TryGetName(node, SkeletonKey, out var skeleton);
                    TryGetName(node, ClipKey, out var clip);
                    TryGetName(node, VariableKey, out var variable);
                    TryGetName(node, TimeOfDayKey, out var timeOfDay);
                    people.Add(new Ped(name, profile, position, CreateNodeArrayRotation(angles), skeleton, clip,
                        new Ps2WorldzoneNodeGates(node.Flags.Contains(CreatedAtStart), variable, timeOfDay,
                            node.Flags.Contains(AbsentInNetGames)))
                    {
                        Script = script,
                        Next = Ps2WorldzonePlacedModels.ReadNext(node, array, structures)
                    });
                }
            }
        }

        return people;
    }
}
