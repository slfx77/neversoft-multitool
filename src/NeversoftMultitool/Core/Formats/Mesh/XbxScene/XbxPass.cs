using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

public sealed class XbxPass
{
    /// <summary>The picture repeats beyond its edges.</summary>
    internal const uint Wrap = 1;

    /// <summary>The picture goes on with its edge beyond it.</summary>
    internal const uint Clamp = 3;

    public uint TextureChecksum { get; init; }
    public uint Flags { get; init; }
    public bool HasColor { get; init; }
    public Vector3 Color { get; init; }

    /// <summary>What the game multiplies the picture with besides the corner's colour. A colour of a half leaves it as it is.</summary>
    /// <remarks>
    ///     It does so whether or not <see cref="HasColor" /> is set (THUG source, material.cpp reads that flag and drops it). The PS2
    ///     levels have the product in their corners. A black colour without the flag comes from a reader that does not know the colour.
    /// </remarks>
    internal Vector3 Tint
    {
        get
        {
            var tint = Color * 2f;
            var difference = Vector3.Abs(tint - Vector3.One);
            return (!HasColor && Color == Vector3.Zero) || MathF.Max(difference.X, MathF.Max(difference.Y, difference.Z)) < 0.005f
                ? Vector3.One : tint;
        }
    }

    public uint BlendMode { get; init; }
    public uint FixedAlpha { get; init; }

    /// <summary><see cref="Wrap" /> or <see cref="Clamp" /> across the picture.</summary>
    public uint UAddressing { get; init; }

    /// <summary><see cref="Wrap" /> or <see cref="Clamp" /> down the picture.</summary>
    public uint VAddressing { get; init; }
    public Vector2 EnvmapTiling { get; init; }
    public uint FilteringMode { get; init; }

    /// <summary>
    ///     The 4th component of the pass colour as serialized by THAW PC
    ///     (ThawSceneMeshSupport). The record mirrors the engine's in-memory
    ///     material, where m_color[pass][3] = fixed_alpha / 128 (THUG
    ///     material.cpp:671). It is retained as the candidate FixedAlpha source
    ///     for the *_FIXED blend modes. THUG2 records read by
    ///     XbxSceneMaterialReader store zero here and carry FixedAlpha directly.
    /// </summary>
    public float ColorW { get; init; }

    /// <summary>
    ///     The 16 bits following the u16 blend mode in the THAW PC pass record.
    ///     Corpus observations found zero in this field, consistent with the
    ///     high half of a 32-bit blend-mode value; it remains exposed in case a
    ///     build uses it as a packed second value.
    /// </summary>
    public short BlendModeExtra { get; init; }

    /// <summary>Reads the number that a game stores: 0 for a picture that repeats, 1 for one that does not.</summary>
    /// <remarks>THUG source, RS_UVADDRESSMODE0 in render.cpp. Its 2, a border without a colour, is for pictures the game makes itself.</remarks>
    internal static uint AddressMode(uint stored) => stored == 0 ? Wrap : Clamp;
}
