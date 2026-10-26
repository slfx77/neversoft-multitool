using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The original Xbox material state, independently of the portable export summary.</summary>
internal enum DdmSourceAlphaMode
{
    /// <summary>Required source declarations are absent or unsupported.</summary>
    Unknown,
    /// <summary>Blending and alpha testing are disabled, with depth writes enabled.</summary>
    Opaque,
    /// <summary>Blending is disabled; alpha must be strictly greater than 149/255.</summary>
    Cutout,
    /// <summary>Source-alpha/inverse-source-alpha blending with alpha greater than zero and no depth writes.</summary>
    AlphaBlend,
    /// <summary>Source-alpha/one blending, no alpha test and no depth writes.</summary>
    Additive
}

/// <summary>Interprets the retained THPS2X loader and render-state declarations without inferring from decoded pixels.</summary>
internal static class DdmSourceMaterialState
{
    /// <summary>Maps logical texture-name indices, not physical DDX ordinals; conflicting duplicates remain unknown.</summary>
    /// <param name="companion">Already retained original PSX bytes, or no companion.</param>
    /// <returns>Logical texture indices mapped to raw flags; absent or conflicting declarations stay unknown.</returns>
    internal static IReadOnlyDictionary<uint, uint?> ReadTextureFlags(byte[]? companion)
    {
        if (companion is null)
        {
            return new Dictionary<uint, uint?>();
        }
        try
        {
            return IndexTextureFlags(PsxLibraryLookup.EnumerateXboxTextureHeaders(companion));
        }
        catch (Exception exception) when (exception is EndOfStreamException or InvalidDataException or ArgumentOutOfRangeException)
        {
            // A layout-only/truncated texture catalog supplies no alpha declaration. Geometry remains independently usable.
            return new Dictionary<uint, uint?>();
        }
    }

    /// <summary>Preserves the original logical index and first header word without silently accepting ambiguity.</summary>
    /// <param name="headers">Original parsed texture headers in physical order.</param>
    /// <returns>A logical-index map which never conflates index and physical ordinal.</returns>
    internal static IReadOnlyDictionary<uint, uint?> IndexTextureFlags(IEnumerable<PsxTextureHeader> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var result = new Dictionary<uint, uint?>();
        foreach (var header in headers)
        {
            if (result.TryGetValue(header.Index, out var existing) && existing != header.Unk)
            {
                result[header.Index] = null;
            }
            else
            {
                result[header.Index] = header.Unk;
            }
        }
        return result;
    }

    /// <summary>Reads only proven DDS encodings from the source header; PNG alpha and unknown formats are not evidence.</summary>
    /// <param name="dds">The original encoded DDS payload.</param>
    /// <returns>The original loader's alpha class, or null for an unproved encoding.</returns>
    internal static byte? ReadAlphaBits(ReadOnlySpan<byte> dds)
    {
        if (dds.Length < 128 || !dds[..4].SequenceEqual("DDS "u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(dds[4..]) != 124 ||
            BinaryPrimitives.ReadUInt32LittleEndian(dds[76..]) != 32)
        {
            return null;
        }
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(dds[80..]);
        if ((flags & 4) == 0)
        {
            // Original DDS loader 0x2E075..0x2E08C selects Xbox format 6 for this ARGB32
            // descriptor; the original format classifier maps 6 to eight alpha bits.
            return flags == 0x41 && BinaryPrimitives.ReadUInt32LittleEndian(dds[84..]) == 0 &&
                BinaryPrimitives.ReadUInt32LittleEndian(dds[88..]) == 32 &&
                BinaryPrimitives.ReadUInt32LittleEndian(dds[92..]) == 0x00ff0000 &&
                BinaryPrimitives.ReadUInt32LittleEndian(dds[96..]) == 0x0000ff00 &&
                BinaryPrimitives.ReadUInt32LittleEndian(dds[100..]) == 0x000000ff &&
                BinaryPrimitives.ReadUInt32LittleEndian(dds[104..]) == 0xff000000
                ? (byte)8 : null;
        }
        return BinaryPrimitives.ReadUInt32LittleEndian(dds[84..]) switch
        {
            0x31545844 => 1, // DXT1 -> XDK format 12 -> alpha class 1.
            0x33545844 or 0x35545844 => 4, // DXT3/5 -> formats 14/15 -> alpha class 4.
            _ => null
        };
    }

    /// <summary>Applies the companion force-cutout flag before the DDM additive override, matching the original loader.</summary>
    /// <param name="ddmFlags">Unmodified DDM material flags.</param>
    /// <param name="alphaBits">Proven DDS alpha class, or unknown.</param>
    /// <param name="psxTextureFlags">The logical companion texture header's first word, or unknown.</param>
    /// <returns>The original state after ordered source overrides.</returns>
    internal static DdmSourceAlphaMode Resolve(uint ddmFlags, byte? alphaBits, uint? psxTextureFlags)
    {
        if ((ddmFlags & ~3u) != 0)
        {
            return DdmSourceAlphaMode.Unknown;
        }
        if ((ddmFlags & 1) != 0)
        {
            return DdmSourceAlphaMode.Additive;
        }
        if (alphaBits == 1)
        {
            // The companion override can only choose the same cutout state.
            return DdmSourceAlphaMode.Cutout;
        }
        if (psxTextureFlags is null)
        {
            return DdmSourceAlphaMode.Unknown;
        }
        if ((psxTextureFlags.Value & 0x100) != 0)
        {
            return DdmSourceAlphaMode.Cutout;
        }
        return alphaBits switch
        {
            0 => DdmSourceAlphaMode.Opaque,
            1 => DdmSourceAlphaMode.Cutout,
            > 1 => DdmSourceAlphaMode.AlphaBlend,
            _ => DdmSourceAlphaMode.Unknown
        };
    }
}
