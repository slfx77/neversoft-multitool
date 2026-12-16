// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The size of a skater and of single joints.</summary>
/// <remarks>THUG source, Gfx/ModelBuilder.cpp, <c>model_apply_scale</c> in casutils.q and Gfx/Skeleton.cpp.</remarks>
internal sealed class ThugSkaterScale
{
    private readonly QbScriptParameters? _shape;
    private readonly bool _inheritsAll;
    private readonly HashSet<uint> _inherited = [];
    private readonly List<(uint Joint, Vector3 Factor)> _groups = [];

    internal ThugSkaterScale(ThugSkaterScripts scripts, ThugSkaterAppearance appearance)
    {
        _shape = appearance.Fields.Value("body_shape") switch
        {
            uint name when scripts.Global(name) is { Kind: QbTokenType.StartStruct } shape => scripts.Fields(shape),
            List<QbStructBuffer.Component> fields => Parameters(fields),
            _ => null
        };
        _inheritsAll = _shape?.Value("scaleFromOrigin") is int and not 0;
        if (scripts.Global(QbChecksum.HashLower("nonlocal_bones")) is { } joints)
        {
            _inherited.UnionWith(joints.Elements().Select(joint => joint.Key));
        }

        foreach (var group in scripts.Scales)
        {
            // The whole skater's size is in the same list but names no joints.
            if (Chosen(appearance.Slot(group)) is { } factor && scripts.Global(group) is { Kind: QbTokenType.StartArray } list)
            {
                _groups.AddRange(list.Elements().Select(joint => (joint.Key, factor)));
            }
        }

        Whole = Of(appearance.Fields) ?? Of(_shape) ?? Chosen(appearance.Slot(QbChecksum.HashLower("object_scaling"))) ?? Vector3.One;
    }

    /// <summary>The size of the whole skater.</summary>
    internal Vector3 Whole { get; }

    /// <summary>Scales the joints of a fresh rig. Returns the inverse bind matrices its skins have to use.</summary>
    internal Matrix4x4[] Apply(ModelSkeleton skeleton)
    {
        var scales = new Dictionary<int, SkaterJointScaling.Scale>();
        var joints = new Dictionary<uint, int>();
        var inheritsAll = _inheritsAll;
        for (var i = 0; i < skeleton.Bones.Count; i++)
        {
            var name = skeleton.Bones[i].NativeChecksum;
            joints.TryAdd(name, i);
            if (_shape?.Value(name) is float[] { Length: 3 } factor)
            {
                // The game's loop does not turn this off again for the joints that follow.
                inheritsAll |= _inherited.Contains(name);
                scales[i] = new SkaterJointScaling.Scale(new Vector3(factor), inheritsAll);
            }
        }

        foreach (var (joint, factor) in _groups)
        {
            if (joints.TryGetValue(joint, out var index))
            {
                var before = scales.TryGetValue(index, out var scale) ? scale.Factor : Vector3.One;
                scales[index] = new SkaterJointScaling.Scale(before * factor, _inherited.Contains(joint));
            }
        }

        return SkaterJointScaling.Apply(skeleton, scales);
    }

    /// <summary>The factors a player gave a group of joints, or null when it keeps its size.</summary>
    internal static Vector3? Chosen(QbScriptParameters? choice) =>
        choice?.Value("use_default_scale") is 0 && choice.Value("x") is int x && choice.Value("y") is int y && choice.Value("z") is int z
            ? new Vector3(x, y, z) / 100
            : null;

    /// <summary>The factors that a struct or a call gives a whole body, or null when it gives none.</summary>
    internal static Vector3? Of(QbScriptParameters? fields)
    {
        if (fields is null)
        {
            return null;
        }

        switch (fields.Value("scale"))
        {
            case float[] { Length: 3 } factors:
                return new Vector3(factors);
            case { } scale when Number(scale) is { } all:
                return new Vector3(all);
        }

        var (x, y, z) = (Number(fields.Value("x")), Number(fields.Value("y")), Number(fields.Value("z")));
        return x is null && y is null && z is null ? null : new Vector3(x ?? 1, y ?? 1, z ?? 1);
    }

    private static float? Number(object? value) => value switch
    {
        float number => number,
        int number => number,
        _ => null
    };

    private static QbScriptParameters Parameters(List<QbStructBuffer.Component> fields)
    {
        var parameters = new QbScriptParameters();
        parameters.Append(fields);
        return parameters;
    }
}
