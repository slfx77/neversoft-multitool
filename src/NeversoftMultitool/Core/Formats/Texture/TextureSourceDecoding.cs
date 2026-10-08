using NeversoftMultitool.Core.Formats.Font;
using NeversoftMultitool.Core.Formats.Texture.N64;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Shares the existing texture parsing and name interpretation between previews and portable exports.</summary>
internal static class TextureSourceDecoding
{
    /// <summary>Existing compound suffixes accepted by texture discovery and removed by output naming.</summary>
    internal static readonly string[] CompoundTextureExtensions =
    [
        ".tex.xbx", ".img.xbx", ".tex.wpc", ".img.wpc",
        ".tex.xen", ".stex.xen", ".img.xen", ".tex.ps3", ".stex.ps3", ".img.ps3", ".tex.dat",
        Thps4PcDatTextureFile.Suffix,
        ".tex.ps2", ".img.ps2", ".tex.stex.ngc", ".stex.ngc", ".tex.ngc", ".img.ngc", ".stex",
        ".tex.n64", ".tex.psp", ".img.psp"
    ];

    /// <summary>Returns the existing parsed font or null for an unsupported font payload.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <returns>The parsed font, or null when the existing parser rejects the payload.</returns>
    internal static FntFile? TryParseFnt(byte[] data)
    {
        return FntFile.TryParse(data, out var font) ? font : null;
    }

    /// <summary>Returns a decoded N64 texture or null for unsupported or invalid texture data.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <returns>The texture and its stored levels, or null for unsupported or invalid data.</returns>
    internal static N64TexFile.N64Texture? TryDecodeN64(byte[] data)
    {
        try
        {
            return N64TexFile.IsN64Texture(data) ? N64TexFile.Decode(data) : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Parses the existing next-generation dictionary using the original companion source.</summary>
    /// <param name="source">The original borrowed source for companion lookup.</param>
    /// <param name="data">The original reader payload.</param>
    /// <returns>The decoded dictionary and its existing reader success or failure state.</returns>
    internal static Ps2TexResult ParseNextGenTextures(AssetSource source, byte[] data)
    {
        return NextGenTexFile.Parse(source, data);
    }

    /// <summary>Preserves Xbox, THAW and PS2 zone texture detection and the resulting format label.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="format">The original detected format.</param>
    /// <returns>The existing decoded texture result, including failures.</returns>
    internal static Ps2TexResult ParseXbxTextures(byte[] data, TextureFileFormat format)
    {
        return ParseXbxTextures(data, format, out _);
    }

    /// <summary>Preserves Xbox, THAW and PS2 zone texture detection and the resulting format label.</summary>
    /// <param name="data">The original reader payload.</param>
    /// <param name="format">The original detected format.</param>
    /// <param name="formatLabel">Receives the existing detected format description.</param>
    /// <returns>The existing decoded texture result, including failures.</returns>
    internal static Ps2TexResult ParseXbxTextures(
        byte[] data,
        TextureFileFormat format,
        out string formatLabel)
    {
        if (format == TextureFileFormat.Thps4PcDatImg)
        {
            formatLabel = "THPS4 PC IMG";
            return Thps4PcDatImageFile.Parse(data);
        }

        if (format == TextureFileFormat.XbxImg)
        {
            formatLabel = "Xbox 360 IMG";
            var xenResult = XenImgFile.Parse(data);
            if (xenResult.Success || XenImgFile.IsXenImg(data))
            {
                return xenResult;
            }

            formatLabel = "Xbox IMG";
            var result = XbxImgFile.Parse(data);
            if (result.Success)
            {
                return result;
            }

            formatLabel = "THAW PC IMG";
            return ThawImgFile.Parse(data);
        }

        formatLabel = "Xbox TEX";
        var texResult = XbxTexFile.Parse(data);
        if (texResult.Success)
        {
            return texResult;
        }

        var thawResult = ThawTexFile.Parse(data);
        if (thawResult.Success)
        {
            formatLabel = "THAW PC TEX";
            return thawResult;
        }

        // THAW PS2 .stex zone textures (per-file decode; the CLI merges VRAM
        // across a zone's files, but every texture also decodes standalone).
        if (ThawZoneTexFile.IsThawZoneTex(data))
        {
            var textures = ThawZoneTexFile.DecodeAllFromFile(data);
            if (textures.Count > 0)
            {
                formatLabel = "THAW Zone TEX (PS2)";
                return new Ps2TexResult(textures);
            }
        }

        return thawResult;
    }

    /// <summary>Removes the existing recognized compound texture suffix from an input name.</summary>
    /// <param name="filename">The original input name including compound suffixes.</param>
    /// <returns>The unchanged filename when no recognized suffix matches, or its output stem.</returns>
    internal static string StripCompoundExtension(string filename)
    {
        if (Thps4PcDatImageFile.IsCandidateFileName(filename))
        {
            return filename[..^Thps4PcDatImageFile.Suffix.Length];
        }

        return OrdinalFileName.StripCompoundSuffix(filename, CompoundTextureExtensions);
    }
}
