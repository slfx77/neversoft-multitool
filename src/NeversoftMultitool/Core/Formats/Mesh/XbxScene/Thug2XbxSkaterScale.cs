// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using Value = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>The stock model builder's object scale and the selected body's local and inherited joint scales.</summary>
internal sealed class Thug2XbxSkaterScale
{
    private readonly Dictionary<uint, Vector3> _jointScales = [];
    private readonly HashSet<uint> _nonlocal = [];
    private readonly bool _fromOrigin;
    internal Vector3 ObjectScale { get; }

    private Thug2XbxSkaterScale(Vector3 objectScale, bool fromOrigin = false)
    {
        ObjectScale = objectScale;
        _fromOrigin = fromOrigin;
    }

    internal static Thug2XbxSkaterScale Read(Func<string, byte[]?> readScript, Value appearance, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(readScript);
        token.ThrowIfCancellationRequested();
        foreach (var (name, slot) in appearance.Fields())
        {
            if (name.Key == QbChecksum.HashLower("board_bone_group"))
            {
                // The engine multiplies the board joint scales by each authored percent divided by 100.
                if (slot is not { Kind: QbTokenType.StartStruct } boardScale ||
                    boardScale.InlineScripts().Any() || boardScale.Fields().Count() != 4 ||
                    boardScale.Field("x") is not { Kind: QbTokenType.Integer, Integer: 100 } ||
                    boardScale.Field("y") is not { Kind: QbTokenType.Integer, Integer: 100 } ||
                    boardScale.Field("z") is not { Kind: QbTokenType.Integer, Integer: 100 } ||
                    boardScale.Field("use_default_scale") is not { Kind: QbTokenType.Integer, Integer: 0 })
                {
                    throw appearance.Source.Bad("The selected outfit requires a non-neutral board joint scale.");
                }
                continue;
            }
            if (slot is { Kind: QbTokenType.StartStruct } selection &&
                selection.Field("use_default_scale") is { Boolean: false })
            {
                throw appearance.Source.Bad("The selected outfit requires a custom editable-slot scale.");
            }
        }
        var direct = ReadObjectScale(appearance);
        if (appearance.Field("body_shape") is not { } shapeId)
        {
            return new Thug2XbxSkaterScale(direct ?? Vector3.One);
        }
        const string path = "scripts/game/scaling.qb";
        var bytes = readScript(path) ?? throw appearance.Source.Bad($"Missing original body-shape script '{path}'.");
        var source = new Thps3ProQb(Thug2XbxSkaterRoster.Parse(bytes, path, token), token);
        var shape = source.Global(shapeId.Key) ?? throw source.Bad($"Missing body shape '{shapeId.Name}'.");
        // The retail model builder tests the appearance itself before consulting its named shape for the object scale.
        var result = new Thug2XbxSkaterScale(direct ?? ReadObjectScale(shape) ?? Vector3.One,
            shape.Field("scaleFromOrigin") is { Integer: not 0 });
        var nonlocal = source.Global(QbChecksum.HashLower("nonlocal_bones"));
        if (nonlocal is { } group)
        {
            foreach (var joint in group.Elements())
            {
                result._nonlocal.Add(joint.Key);
            }
        }
        foreach (var (name, value) in shape.Fields())
        {
            token.ThrowIfCancellationRequested();
            if (name.Key == QbChecksum.HashLower("scale") || name.Key == QbChecksum.HashLower("scaleFromOrigin") ||
                name.Key == QbChecksum.HashLower("x") || name.Key == QbChecksum.HashLower("y") || name.Key == QbChecksum.HashLower("z"))
            {
                continue;
            }
            if (value is not { Kind: QbTokenType.Vector } vector ||
                !result._jointScales.TryAdd(name.Key, Validate(vector.Vector)))
            {
                throw source.Bad($"Invalid or repeated joint scale '{name.Name}'.");
            }
        }
        return result;
    }

    private static Vector3? ReadObjectScale(Value declaration)
    {
        if (declaration.Field("scale") is { } scale)
        {
            return Validate(scale.Kind == QbTokenType.Vector ? scale.Vector : new Vector3(scale.Number));
        }
        var x = declaration.Field("x");
        var y = declaration.Field("y");
        var z = declaration.Field("z");
        return x.HasValue || y.HasValue || z.HasValue
            ? Validate(new Vector3(x?.Number ?? 1, y?.Number ?? 1, z?.Number ?? 1)) : null;
    }

    private static Vector3 Validate(Vector3 scale)
    {
        if (!float.IsFinite(scale.X) || !float.IsFinite(scale.Y) || !float.IsFinite(scale.Z) ||
            scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0)
        {
            throw new InvalidDataException("Unsupported nonpositive or nonfinite THUG2 body scale.");
        }
        return scale;
    }

    /// <summary>Prepares the fresh native-order rig once, before any skin binds. Native joint and animation indices stay stable.</summary>
    internal Matrix4x4[]? BuildInverseBinds(ModelSkeleton skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        if (_jointScales.Count == 0)
        {
            return null;
        }
        var count = skeleton.Bones.Count;
        var inherited = _fromOrigin;
        var inverse = skeleton.Bones.Select(bone => bone.InverseBindMatrix).ToList();
        // THUG2.exe 0x4A3570 walks the actual rig. Missing joint names are ignored and
        // reaching any named nonlocal joint changes the mode for the remainder of this shape.
        for (var index = 0; index < count; index++)
        {
            var bone = skeleton.Bones[index];
            if (!_jointScales.TryGetValue(bone.NativeChecksum, out var scale))
            {
                continue;
            }
            inherited |= _nonlocal.Contains(bone.NativeChecksum);
            if (scale == Vector3.One)
            {
                continue;
            }
            var transform = Matrix4x4.CreateScale(scale);
            if (!inherited)
            {
                // Local basis-row scale is applied after building the animated hierarchy, before inverse-neutral multiplication.
                inverse[index] *= transform;
                continue;
            }
            // Native row vectors use localAnimated * scale * parentWorld here. A static parent
            // preserves this order, including animated translations and shear from nonuniform scales.
            var parent = skeleton.Bones.Count;
            skeleton.Bones.Add(new ModelBone
            {
                Name = $"{bone.Name}__body_scale",
                ParentIndex = bone.ParentIndex,
                LocalTransform = transform
            });
            inverse.Add(Matrix4x4.Identity);
            skeleton.Bones[index] = new ModelBone
            {
                Name = bone.Name,
                NativeChecksum = bone.NativeChecksum,
                ParentIndex = parent,
                LocalTransform = bone.LocalTransform,
                InverseBindMatrix = bone.InverseBindMatrix
            };
        }
        return inverse.ToArray();
    }
}
