// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Object and joint scales from a stock appearance's selected scaling.qb structure.</summary>
internal sealed record Thps4PcSkaterBodyShape(float ObjectScale, IReadOnlyDictionary<uint, Vector3> BoneScales)
{
    internal static Thps4PcSkaterBodyShape Read(Thps3ProQb source, uint key, CancellationToken token)
    {
        var shape = source.Global(key) ?? throw source.Bad("Missing skater body shape.");
        var objectScale = shape.Require("scale").Number;
        if (!IsScale(objectScale)) throw source.Bad("Invalid object scale.");
        var bones = new Dictionary<uint, Vector3>();
        foreach (var (joint, value) in shape.Fields())
        {
            token.ThrowIfCancellationRequested();
            if (joint.Key == QbChecksum.HashLower("scale")) continue;
            var scale = value?.Vector ?? throw source.Bad("Missing joint scale.");
            if (!IsScale(scale.X) || !IsScale(scale.Y) || !IsScale(scale.Z) || !bones.TryAdd(joint.Key, scale))
                throw source.Bad($"Invalid or duplicate joint scale for '{joint.Name}'.");
        }
        return new Thps4PcSkaterBodyShape(objectScale, bones.AsReadOnly());
    }

    private static bool IsScale(float value) => float.IsFinite(value) && value > 0;
}
