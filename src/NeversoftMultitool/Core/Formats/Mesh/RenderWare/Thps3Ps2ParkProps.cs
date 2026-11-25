// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>One rigid clump with its QB placement in BSP coordinates. The original atomic frame remains local.</summary>
internal sealed record Thps3Ps2ParkProp(string Name, uint NameChecksum, Matrix4x4 Placement, RwDffClump Clump);

/// <summary>Joins Foundry's ordinary single-player startup bouncy objects to exact clump catalog keys.</summary>
internal static class Thps3Ps2ParkProps
{
    private static readonly uint Bouncy = Key.HashLower("BouncyObject");
    private static readonly uint Cone = Key.HashLower("Cone");
    private static readonly uint Barrier = Key.HashLower("Barrier");
    private static readonly HashSet<uint> StartupFields = new[]
    {
        "Class", "Type", "Name", "Position", "Angles", "CreatedAtStart", "AbsentInNetGames", "IgnoredLights",
        "UpMagnitude", "Bounciness", "MinBounceVel", "BounceRot", "ConstRot", "Gravity", "MinInitialVel", "HitSound"
    }.Select(Key.HashLower).ToHashSet();

    internal static IReadOnlyList<Thps3Ps2ParkProp> Read(QbFile? nodes, AssetSource sourceDff, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(sourceDff);
        token.ThrowIfCancellationRequested();
        if (nodes is null || nodes.Tokens.Count == 0 || nodes.Tokens[^1].Type != QbTokenType.EndOfFile)
        {
            return [];
        }
        try
        {
            var wanted = ReadNodes(new Thps3ProQb(nodes, token), token);
            if (wanted.Count == 0)
            {
                return [];
            }
            using var stream = sourceDff.OpenRead(token);
            var clumps = Thps3Ps2PropClumpCatalog.Read(stream, wanted.Keys.ToHashSet(), token);
            var result = new List<Thps3Ps2ParkProp>(wanted.Count);
            foreach (var (key, node) in wanted)
            {
                token.ThrowIfCancellationRequested();
                if (clumps.TryGetValue(key, out var clump))
                {
                    result.Add(new Thps3Ps2ParkProp(node.Name, key, node.Placement, clump));
                }
            }
            return result;
        }
        catch (Exception failure) when (Thps3Ps2ParkCatalog.OptionalFailure(failure))
        {
            return [];
        }
    }

    private static Dictionary<uint, (string Name, Matrix4x4 Placement)> ReadNodes(Thps3ProQb script, CancellationToken token)
    {
        var wanted = new Dictionary<uint, (string, Matrix4x4)>();
        var allNames = new HashSet<uint>();
        foreach (var node in script.RequireGlobal("NodeArray").Elements())
        {
            token.ThrowIfCancellationRequested();
            if (node.Field("Name") is not { } name)
            {
                continue;
            }
            if (!allNames.Add(name.Key))
            {
                wanted.Remove(name.Key);
                continue;
            }
            if (node.Field("Class")?.Key != Bouncy || !node.Flag("CreatedAtStart") ||
                node.Field("Type")?.Key is not { } type || (type != Cone && type != Barrier) ||
                node.Fields().Any(field => !StartupFields.Contains(field.Key.Key)))
            {
                continue;
            }
            var position = node.Require("Position").Vector;
            var angles = node.Require("Angles").Vector;
            // Foundry declares only yaw. Its same-key BSP sectors independently verify the legacy Position Z reversal.
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) ||
                angles.X != 0 || angles.Z != 0 || !float.IsFinite(angles.Y))
            {
                continue;
            }
            var placement = Matrix4x4.CreateRotationY(angles.Y) *
                            Matrix4x4.CreateTranslation(position.X, position.Y, -position.Z);
            wanted.Add(name.Key, (name.Name, placement));
        }
        return wanted;
    }
}
