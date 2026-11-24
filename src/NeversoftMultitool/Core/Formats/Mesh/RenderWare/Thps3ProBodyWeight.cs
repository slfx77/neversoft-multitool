using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Applies THPS3 PS2's authored bone and weight scales to the assembled skater in the original bind space.</summary>
internal static class Thps3ProBodyWeight
{
    /// <summary>Reads the selected installation's scaling.qb. Only the morph target's positions are written by the game.</summary>
    internal static Thps3ProComposedModel Apply(Thps3ProComposedModel model, QbFile scalingScript, float weightScale,
        CancellationToken token = default) =>
        Apply(model, new Thps3ProQb(scalingScript, token), weightScale, null, token);

    internal static Thps3ProComposedModel Apply(Thps3ProComposedModel model, Thps3ProQb script, float weightScale,
        string? mode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!float.IsFinite(weightScale))
        {
            throw new InvalidDataException("The skater weight scale must be finite.");
        }
        var boneScales = ReadScaleMode(script, mode);
        if (weightScale == 1f && boneScales.Values.All(scale => scale == Vector3.One))
        {
            return model;
        }
        var coefficients = new Dictionary<uint, Vector3>();
        foreach (var row in script.RequireGlobal("weight_table").Elements())
        {
            token.ThrowIfCancellationRequested();
            var bone = row.Require("bone").Text;
            var values = new Vector3(row.Require("x").Number, row.Require("y").Number, row.Require("z").Number);
            if (!coefficients.TryAdd(QbChecksum.HashLower(bone), values))
            {
                throw script.Bad($"Duplicate weight coefficient for bone '{bone}'.");
            }
        }
        var clump = model.Clump;
        var geometries = new RwGeometry[clump.Geometries.Length];
        foreach (var atomic in clump.Atomics)
        {
            var geometry = clump.Geometries[atomic.GeometryIndex];
            var positions = new Vector3[geometry.Vertices.Length];
            var skin = atomic.SkinData!;
            var pivots = PreparePivots(skin, model.BoneHashes.Span, coefficients, boneScales, weightScale);
            for (var index = 0; index < positions.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                positions[index] = Adjust(geometry.Vertices[index], index, skin, pivots);
            }
            geometries[atomic.GeometryIndex] = new RwGeometry
            {
                Vertices = positions, Normals = geometry.Normals, UVs = geometry.UVs, Colors = geometry.Colors,
                Flags = geometry.Flags, Materials = geometry.Materials, Triangles = geometry.Triangles,
                BoundingSphere = geometry.BoundingSphere, SourceBinMesh = geometry.SourceBinMesh,
                SourceMorphTargetCount = geometry.SourceMorphTargetCount, NeversoftGeometry = geometry.NeversoftGeometry
            };
        }
        return model with
        {
            Clump = new RwDffClump
            {
                Frames = clump.Frames, Atomics = clump.Atomics, Geometries = geometries,
                FreshPs2Metadata = clump.FreshPs2Metadata, SourceLibraryId = clump.SourceLibraryId,
                BaseHierarchySkin = clump.BaseHierarchySkin, NativePreviewUnsupportedReason = clump.NativePreviewUnsupportedReason
            }
        };
    }

    internal static IReadOnlyDictionary<uint, Vector3> ReadScaleMode(Thps3ProQb script, string? mode)
    {
        var scales = new Dictionary<uint, Vector3>();
        if (mode is null) return scales;
        var body = script.Function(QbChecksum.HashLower(mode)) ?? throw script.Bad($"Missing scaling mode '{mode}'.");
        var tokens = body.Span;
        if (Thps3ProHeadCallback.IsUnitScaleReset(tokens)) return scales;
        if (tokens.IsEmpty) throw script.Bad($"Scaling mode '{mode}' has no instructions.");
        while (!tokens.IsEmpty)
        {
            if (tokens.Length < 15 || !Thps3ProQb.Named(tokens[0], "applyscale") ||
                tokens[1].Type != QbTokenType.StartStruct || tokens[14].Type != QbTokenType.EndStruct ||
                !Thps3ProQb.Assigns(tokens, 11, "bone", QbTokenType.String) ||
                tokens[13].StringValue is not { } bone)
                throw script.Bad($"Unsupported instruction in scaling mode '{mode}'.");
            scales[QbChecksum.HashLower(bone)] = new Vector3(
                ReadAxis(tokens, 2, "x"), ReadAxis(tokens, 5, "y"), ReadAxis(tokens, 8, "z"));
            tokens = tokens[15..];
        }
        return scales;

        float ReadAxis(ReadOnlySpan<QbToken> command, int index, string axis)
        {
            if (Thps3ProQb.Assigns(command, index, axis, QbTokenType.Integer)) return command[index + 2].IntValue;
            if (Thps3ProQb.Assigns(command, index, axis, QbTokenType.Float) && float.IsFinite(command[index + 2].FloatValue))
                return command[index + 2].FloatValue;
            throw script.Bad($"Scaling mode '{mode}' has an invalid '{axis}' factor.");
        }
    }

    // The process builds a parent lookup using the HAnim push/pop bits. The scale coefficient
    // belongs to the influenced bone, but both space conversions use its parent's bind matrix.
    private static Pivot?[] PreparePivots(RwSkinData palette, ReadOnlySpan<uint> hashes,
        IReadOnlyDictionary<uint, Vector3> coefficients, IReadOnlyDictionary<uint, Vector3> boneScales, float weight)
    {
        var pivots = new Pivot?[palette.NumBones];
        var ancestors = new Stack<int>();
        var parent = -1;
        for (var index = 0; index < pivots.Length; index++)
        {
            var bone = palette.Bones[index];
            if (parent >= 0)
            {
                var toParent = palette.Bones[parent].InverseBindMatrix;
                if (!Matrix4x4.Invert(toParent, out var toModel))
                {
                    throw new InvalidDataException($"The body-weight pivot at parent bone {parent} is singular.");
                }
                // Bones absent from weight_table retain unit factors.
                coefficients.TryGetValue(hashes[index], out var coefficient);
                var authored = boneScales.GetValueOrDefault(hashes[index], Vector3.One);
                pivots[index] = new(toParent, toModel, authored * (Vector3.One + coefficient * (weight - 1f)));
            }
            if ((bone.Flags & 2) != 0) ancestors.Push(parent);
            parent = index;
            if ((bone.Flags & 1) != 0) parent = ancestors.TryPop(out var ancestor) ? ancestor : -1;
        }
        return pivots;
    }

    private static Vector3 Adjust(Vector3 position, int vertex, RwSkinData skin, Pivot?[] pivots)
    {
        var result = Vector3.Zero;
        for (var slot = 0; slot < 4; slot++)
        {
            var index = vertex * 4 + slot;
            var contribution = skin.BoneWeights[index];
            if (contribution == 0f) continue;
            var bone = skin.BoneIndices[index];
            if (bone >= pivots.Length || pivots[bone] is not { } pivot)
            {
                throw new InvalidDataException($"No parent bind pivot for body-weight vertex {vertex}, bone slot {bone}.");
            }
            if (contribution < 0 || !float.IsFinite(contribution))
            {
                throw new InvalidDataException($"Invalid body-weight influence on vertex {vertex}.");
            }
            var local = Vector3.Transform(position, pivot.ToParent) * pivot.Factors;
            result += Vector3.Transform(local, pivot.ToModel) * contribution;
        }
        if (!float.IsFinite(result.X) || !float.IsFinite(result.Y) || !float.IsFinite(result.Z))
        {
            throw new InvalidDataException($"Body-weight adjustment produced a nonfinite position at vertex {vertex}.");
        }
        return result;
    }

    private readonly record struct Pivot(Matrix4x4 ToParent, Matrix4x4 ToModel, Vector3 Factors);
}
