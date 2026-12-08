// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.Numerics;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using Vortice.Direct3D12;
using Vortice.DXGI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using ModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Rendering;

/// <summary>Holds what the PS1 packet route needs to expand a v3 or v4 scene's sprite corners in its vertex stage.</summary>
/// <remarks>
///     <para>
///         A sprite primitive is drawn by the PSX_SPRITE_CORNER variant of <see cref="PsxV3StaticShader" />, which
///         reads each vertex's anchor and mate from two more input slots and the node's world matrix and the
///         build's two expansion scales from the root constants this class writes.
///     </para>
///     <para>
///         That vertex stage holds for a symmetric perspective lens behind a rigid view and for a node of uniform
///         scale. <see cref="Admits" /> checks all three before each draw. When one fails, the sprite primitive is
///         left out of the picture and <see cref="Omission" /> says why; the head-on bake in the posed positions is
///         never drawn in its place. The game has no orthographic camera, so an orthographic view always omits them.
///     </para>
///     <para>
///         Shared's bounds, draw order, selection geometry and collision read the posed positions, which stay the
///         head-on bake. A drawn corner lies within c times its half-width of its anchor (c is 1.6 for the NTSC
///         builds and Apocalypse and 1.7065 for the PAL one), so those consumers are off by at most that distance.
///     </para>
/// </remarks>
internal sealed class PsxSpriteCornerDraw
{
    /// <summary>The root constants a sprite draw adds: the node's world matrix, then c, s and two unused words.</summary>
    internal const int ConstantWordCount = 20;

    /// <summary>The input slot of the anchor stream.</summary>
    internal const int AnchorSlot = 3;

    /// <summary>The input slot of the mate stream.</summary>
    internal const int MateSlot = 4;

    /// <summary>Selects the sprite vertex stage of the packet shader.</summary>
    internal const string ShaderDefine = "#define PSX_SPRITE_CORNER\n";

    /// <summary>Why an orthographic view shows no sprite primitive.</summary>
    internal const string OrthographicOmission =
        "Sprite corners need a perspective camera; this orthographic view omits the scene's sprite primitives.";

    /// <summary>Why a perspective view that is not symmetric, rigid and unmirrored shows no sprite primitive.</summary>
    internal const string CameraOmission =
        "Sprite corners need a symmetric perspective lens behind a rigid, unmirrored view; this view omits the " +
        "scene's sprite primitives.";

    /// <summary>Why a node that does not scale uniformly shows no sprite primitive.</summary>
    internal const string NodeScaleOmission =
        "Sprite corners need a node that scales uniformly; a sprite primitive on a node that does not is omitted.";

    /// <summary>The two vertex inputs a sprite primitive adds to the packet inputs.</summary>
    internal static readonly InputElementDescription[] CornerInputElements =
    [
        new("TEXCOORD", 3, Format.R32G32B32A32_Float, 0, AnchorSlot),
        new("TEXCOORD", 4, Format.R32G32B32A32_Float, 0, MateSlot)
    ];

    private readonly bool[][] _sprite;
    private readonly float _cornerScale;
    private readonly float _aspectScale;
    private volatile string? _omission;

    private PsxSpriteCornerDraw(bool[][] sprite, float cornerScale, float aspectScale)
    {
        _sprite = sprite;
        _cornerScale = cornerScale;
        _aspectScale = aspectScale;
    }

    /// <summary>
    ///     Gets why the most recently recorded sprite primitive was left out of the picture, or null when it was
    ///     drawn or none has been recorded.
    /// </summary>
    internal string? Omission => _omission;

    /// <summary>Reads a validated v3 or v4 packet scene's sprite primitives and expansion scales.</summary>
    /// <param name="scene">
    ///     The scene, after <see cref="PsxV6StaticSceneAdapter.ValidateV3Scene" /> or
    ///     <see cref="PsxV6StaticSceneAdapter.ValidateV4Scene" /> has accepted it.
    /// </param>
    /// <returns>The draw state, or null when the scene holds no sprite primitive.</returns>
    internal static PsxSpriteCornerDraw? TryCreate(ModelDocument scene)
    {
        if (PsxSpriteCornerScene.ReadScene(scene) is not { } expansion)
        {
            return null;
        }

        var sprite = new bool[scene.Meshes.Count][];
        for (var mesh = 0; mesh < sprite.Length; mesh++)
        {
            sprite[mesh] = scene.Meshes[mesh].Primitives
                .Select(static primitive => PsxSpriteCornerStreams.IsDeclared(primitive))
                .ToArray();
        }

        return new PsxSpriteCornerDraw(sprite, expansion.CornerScale, expansion.AspectScale);
    }

    /// <summary>Whether a primitive of the scene is a sprite primitive.</summary>
    /// <param name="meshIndex">The mesh's ordinal.</param>
    /// <param name="primitiveIndex">The primitive's ordinal in the mesh.</param>
    /// <returns>True when the primitive carries the anchor and mate streams.</returns>
    internal bool Draws(int meshIndex, int primitiveIndex) => _sprite[meshIndex][primitiveIndex];

    /// <summary>Checks what the sprite vertex stage assumes about the frame's camera and the primitive's node.</summary>
    /// <param name="context">The active sprite primitive and camera sample.</param>
    /// <returns>True when the primitive can be drawn; false when it is omitted, with <see cref="Omission" /> set.</returns>
    internal bool Admits(in NativeSceneDrawContext context)
    {
        string? omission = null;
        if (!context.IsPerspective)
        {
            omission = OrthographicOmission;
        }
        else if (!PsxSpriteCornerProjection.IsSymmetricRigidPerspective(context.ViewProjection))
        {
            omission = CameraOmission;
        }
        else if (!PsxSpriteCornerProjection.TryReadUniformScale(World(in context), out _))
        {
            omission = NodeScaleOmission;
        }

        _omission = omission;
        return omission is null;
    }

    /// <summary>Writes the sprite vertex stage's root constants for one admitted primitive.</summary>
    /// <param name="context">The active sprite primitive.</param>
    /// <param name="firstWord">The first root constant word after the packet route's own.</param>
    internal void WriteConstants(in NativeSceneDrawContext context, uint firstWord)
    {
        var world = World(in context);
        ReadOnlySpan<float> values = stackalloc float[]
        {
            world.M11, world.M12, world.M13, world.M14, world.M21, world.M22, world.M23, world.M24,
            world.M31, world.M32, world.M33, world.M34, world.M41, world.M42, world.M43, world.M44,
            _cornerScale, _aspectScale, 0f, 0f
        };
        var commands = context.Commands;
        for (var index = 0; index < values.Length; index++)
        {
            commands.SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(values[index]),
                firstWord + checked((uint)index));
        }
    }

    /// <summary>Reads the world matrix that posed the primitive's positions, which also places its anchors and mates.</summary>
    private static Matrix4x4 World(in NativeSceneDrawContext context)
    {
        var matrices = context.Pose.WorldMatrices.Span;
        var node = context.Instance.NodeIndex;
        if ((uint)node >= (uint)matrices.Length)
        {
            throw new InvalidOperationException("The posed scene has no world matrix for a sprite primitive's node.");
        }

        return matrices[node];
    }
}
#endif
