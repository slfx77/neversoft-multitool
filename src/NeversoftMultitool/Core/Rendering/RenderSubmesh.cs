using System.Numerics;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>
///     Flat-array mesh data extracted from a glTF primitive, ready for rendering.
///     Mirrors Xbox360MemoryCarver's RenderableSubmesh layout.
/// </summary>
internal sealed class RenderSubmesh
{
    /// <summary>X, Y, Z per vertex (length = vertexCount * 3).</summary>
    public required float[] Positions { get; init; }

    /// <summary>3 indices per triangle (length = triangleCount * 3).</summary>
    public required int[] Triangles { get; init; }

    /// <summary>X, Y, Z per vertex (optional, for shading). Same length as Positions.</summary>
    public float[]? Normals { get; init; }

    /// <summary>
    ///     Linear R, G, B, A multipliers per vertex (optional). Standard glTF
    ///     colors are 0..1; the PSX custom attribute can intentionally exceed
    ///     one. Length = vertexCount * 4.
    /// </summary>
    public float[]? VertexColors { get; init; }

    /// <summary>Whether this primitive's material is double-sided.</summary>
    public bool IsDoubleSided { get; init; }

    /// <summary>Whether this primitive displays its base color without lighting.</summary>
    public bool IsUnlit { get; init; }

    /// <summary>U, V per vertex (length = vertexCount * 2). Null if no UVs.</summary>
    public float[]? TexCoords { get; init; }
    internal WiiGxOverlayRaster? WiiOverlay { get; init; }
    internal WiiGxFourLayerRaster? WiiFourLayer { get; init; }
    internal WiiGxIndirectGeometry? WiiIndirect { get; init; }

    /// <summary>Decoded RGBA pixels of the base color texture. Null if untextured.</summary>
    public byte[]? TextureData { get; init; }

    public int TextureWidth { get; init; }
    public int TextureHeight { get; init; }

    /// <summary>Material base color factor (linear RGBA, default white).</summary>
    public float BaseColorR { get; init; } = 1f;

    public float BaseColorG { get; init; } = 1f;
    public float BaseColorB { get; init; } = 1f;
    public float BaseColorA { get; init; } = 1f;

    /// <summary>0 = OPAQUE, 1 = MASK, 2 = BLEND.</summary>
    public int AlphaMode { get; init; }

    public bool IsBlended => AlphaMode == 2;

    public float AlphaCutoff { get; init; } = 0.5f;

    /// <summary>Whether the material asks for its texels unmixed, as on a console that has no texture filter.</summary>
    public bool IsNearestFiltered { get; init; }

    /// <summary>How the texture goes on to the left and right of its edges.</summary>
    public TextureWrapMode WrapU { get; init; } = TextureWrapMode.REPEAT;

    /// <summary>How the texture goes on above and below its edges.</summary>
    public TextureWrapMode WrapV { get; init; } = TextureWrapMode.REPEAT;

    /// <summary>
    ///     Name of the glTF node that placed this primitive, when it has one.
    /// </summary>
    /// <remarks>
    ///     Carried purely so a render can be diagnosed: the exporters encode meaning in
    ///     node names (<c>__overlay12</c> draw-order splits, <c>__ghost</c> apparitions,
    ///     <c>sky__</c> backdrop layers), and the crosshair probe reports them.
    /// </remarks>
    public string? NodeName { get; init; }

    /// <summary>Name of the glTF mesh this primitive belongs to, when it has one.</summary>
    public string? MeshName { get; init; }

    /// <summary>Paint rank of a sky layer that follows the camera (0 is furthest back), or null for anything else.</summary>
    internal int? SkyLayer { get; init; }

    /// <summary>Where the sky node's origin sits in the file. The sky pass moves this point onto the eye.</summary>
    internal Vector3 SkyOrigin { get; init; }

    public int VertexCount => Positions.Length / 3;
    public int TriangleCount => Triangles.Length / 3;
}
