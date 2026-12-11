using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Retains authored PSP GE registers alongside a deliberately bounded
///     portable base-texture projection. Missing registers remain null;
///     portable rendering does not reproduce the native lighting pipeline.
/// </summary>
public sealed record PspGeMaterialRenderMetadata(
    uint Checksum,
    uint? TextureChecksum,
    PspGeMaterialInfo State)
    : NativeRenderMetadata("psp_ge_material")
{
    /// <summary>
    ///     The native base level was decoded into the intermediate
    ///     <see cref="ModelDocument" /> texture collection. This does not promise
    ///     that an exporter embeds the image: GLB omits unbound resources.
    /// </summary>
    public bool BaseTextureDecoded { get; init; }

    public bool BaseTextureBound { get; init; }

    /// <summary>Every source draw using this material supplies valid authored vertex normals.</summary>
    internal bool HasAuthoredNormals { get; init; }

    public string PortableAppearance => "base_texture_approximation";

    /// <summary>
    ///     Why the base texture is or is not bound. First match wins, so the order is
    ///     from the most specific reason to the general fallback.
    /// </summary>
    public string BindingStatus
    {
        get
        {
            if (BaseTextureBound)
            {
                return "bound_authored_uv";
            }

            if (State.TextureEnable != 1)
            {
                return "texturing_disabled_or_unspecified";
            }

            if (State.MapMode == null)
            {
                return "mapping_unspecified";
            }

            if (GeneratedCoordinatesUnapplied)
            {
                return "generated_coordinates_unapplied";
            }

            return TextureFunctionUnapplied ? "texture_function_unapplied" : "base_texture_unavailable";
        }
    }

    // C9 is inactive when texturing is explicitly disabled. When enabled,
    // doubling acts on the texture-function result, not the stored RGBA4444
    // pre-lighting vertex colour. All authored double draws also enable GE
    // lighting, whose runtime primary-colour setup is not reconstructed yet.
    public bool RgbDoublingUnapplied => State.TextureEnable != 0
                                        && (State.TextureFunction.GetValueOrDefault() & 0x10000) != 0;

    public bool LightingUnapplied => State.LightingEnable != 0;
    public bool GeneratedCoordinatesUnapplied => State.MapMode is { } mode && (mode & 3) != 0;

    public bool TextureFunctionUnapplied => State.TextureFunction is not { } function
                                            || (function & 7) != 0 || (function & 0x100) == 0;

    public bool BlendUnapplied => State.AlphaBlendEnable == 1 && State.Blend != 0x32;

    public bool AlphaTestUnapplied => State.AlphaTestEnable == 1
                                      && (!IsPortableAlphaTest(State.AlphaTest)
                                          || State.AlphaBlendEnable != 0);

    // The native scene can apply the authored test to its bound RGBA texture and vertex alpha before blending.
    internal float? BoundBlendAlphaCutoff => BaseTextureBound && !TextureFunctionUnapplied &&
        State is { AlphaBlendEnable: 1, Blend: 0x32, AlphaTestEnable: 1 } && IsPortableAlphaTest(State.AlphaTest)
        ? ((State.AlphaTest.GetValueOrDefault() >> 8) & 0xFF) / 255f
        : null;

    public bool SamplerUnapplied => !IsPortableFilter(State.TextureFilter)
                                    || State.TextureWrap is not { } wrap || (wrap & ~0x101u) != 0;

    // Standard glTF and the ordinary Blender shader expose only level zero.
    // Separate authored-image metadata enables the native-aware viewer; it
    // does not promote this portable shader or native GE LOD arithmetic.
    public bool NativeMipChainUnapplied => State.TextureMode is { } mode && ((mode >> 16) & 7) != 0;

    internal float? AutomaticMipBias(uint? inheritedTextureLevel)
    {
        var level = State.TextureLevel ?? inheritedTextureLevel;
        // GE C8 mode zero adds a signed 4.4 bias to the automatically selected level.
        return BaseTextureBound && State.TextureFilter == 0x107
                                && level is { } value && (value & ~0xFF0000u) == 0
            ? unchecked((sbyte)(value >> 16)) / 16f
            : null;
    }

    // PSPSDK sceGuFrontFace maps GU_CCW to GE 9B=0 and GU_CW to 9B=1.
    // The writer reverses final triangles only for explicitly enabled CW
    // culling; missing/unknown state is not treated as a hardware default.
    public bool CullUnapplied => State.CullEnable != 0
                                 && (State.CullEnable != 1 || State.CullMode is not (0 or 1));

    internal static bool IsPortableFilter(uint? filter)
    {
        return filter is { } value
               && (value & ~0x107u) == 0 && (value & 7) is 0 or 1 or 4 or 5 or 6 or 7;
    }

    internal static bool IsPortableAlphaTest(uint? test)
    {
        return test is { } value && (value & 7) == 7 && ((value >> 16) & 0xFF) == 0xFF;
    }
}
