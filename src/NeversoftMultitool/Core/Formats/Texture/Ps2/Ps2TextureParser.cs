using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.SceneTex;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>
///     Dispatches PS2 texture data across the standard TEX/IMG formats and
///     THAW's version-6 scene TEX format.
/// </summary>
public static class Ps2TextureParser
{
    public static Ps2TexResult Parse(byte[] data) => Parse(data, fixAllZeroAlpha: true);

    /// <summary>Controls whether a fully transparent texture becomes opaque for standalone viewing.</summary>
    internal static Ps2TexResult Parse(byte[] data, bool fixAllZeroAlpha)
    {
        var result = Ps2TexFile.Parse(data, fixAllZeroAlpha);
        return result.Success ? result : ThawSceneTexFile.Parse(data, fixAllZeroAlpha);
    }
}
