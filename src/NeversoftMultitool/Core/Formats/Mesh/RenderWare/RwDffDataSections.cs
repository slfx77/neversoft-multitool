using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

using static RwChunkReader;

internal static class RwDffDataSections
{
    /// <summary>Preserves the existing material parser and discards only the optional native-preview admission observation.</summary>
    public static RwMaterial[] ParseMaterialList(byte[] data, ref int offset, int endOffset) =>
        ParseMaterialList(data, ref offset, endOffset, out _);

    /// <summary>Parses the same material records while reporting source extensions not represented by static preview.</summary>
    /// <param name="data">The original DFF bytes, borrowed for this parse.</param>
    /// <param name="offset">The existing material-list cursor, advanced with unchanged compatibility semantics.</param>
    /// <param name="endOffset">The original enclosing material-list limit.</param>
    /// <param name="nativePreviewUnsupportedReason">The first unsupported or incomplete source declaration.</param>
    /// <returns>The original parsed materials; the observation never filters or changes them.</returns>
    internal static RwMaterial[] ParseMaterialList(byte[] data, ref int offset, int endOffset,
        out string? nativePreviewUnsupportedReason)
    {
        nativePreviewUnsupportedReason = null;
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var structSize))
        {
            nativePreviewUnsupportedReason = "An unobserved DFF material list retains the compatibility viewer.";
            return [];
        }

        if (structSize < sizeof(int)
            || structSize > (long)endOffset - offset
            || structSize > (long)data.Length - offset)
        {
            nativePreviewUnsupportedReason = "An incomplete DFF material-list header retains the compatibility viewer.";
            return [];
        }

        var numMaterials = BitConverter.ToInt32(data, offset);
        if (numMaterials <= 0 || numMaterials > 1000)
        {
            nativePreviewUnsupportedReason = "An unsupported DFF material count retains the compatibility viewer.";
            return [];
        }

        var requiredStructSize = sizeof(int) + (long)numMaterials * sizeof(int);
        if (structSize < requiredStructSize)
        {
            nativePreviewUnsupportedReason = "An incomplete DFF material table retains the compatibility viewer.";
            return [];
        }
        if (structSize != requiredStructSize)
        {
            nativePreviewUnsupportedReason ??= "The DFF material-list struct extent contains unrepresented declarations.";
        }
        for (var index = 0; index < numMaterials; index++)
        {
            if (BitConverter.ToInt32(data, offset + sizeof(int) + index * sizeof(int)) != -1)
            {
                nativePreviewUnsupportedReason ??= "DFF material reference-table declarations retain the compatibility viewer.";
                break;
            }
        }

        offset += (int)structSize;

        var materials = new List<RwMaterial>(numMaterials);
        for (var i = 0; i < numMaterials && offset < endOffset; i++)
        {
            if (offset + 12 <= data.Length && BitConverter.ToUInt32(data, offset) != RW_MATERIAL)
            {
                nativePreviewUnsupportedReason ??= "A recovered DFF material list retains the compatibility viewer.";
                var found = false;
                for (var scan = offset + 1; scan + 12 <= endOffset && scan + 12 <= data.Length; scan++)
                {
                    if (BitConverter.ToUInt32(data, scan) == RW_MATERIAL)
                    {
                        offset = scan;
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    break;
                }
            }

            if (!TryReadAnyChunk(data, ref offset, endOffset, out var materialType, out var materialSize))
            {
                break;
            }

            var materialEnd = offset + (int)materialSize;
            if (materialSize > endOffset - (long)offset)
            {
                nativePreviewUnsupportedReason ??= "An out-of-range DFF material retains the compatibility viewer.";
            }
            if (materialEnd > data.Length)
            {
                break;
            }

            if (materialType == RW_MATERIAL)
            {
                materials.Add(ParseMaterial(data, ref offset, materialEnd, Math.Min(materialEnd, endOffset),
                    ref nativePreviewUnsupportedReason));
            }
            else
            {
                nativePreviewUnsupportedReason ??= $"DFF material-list chunk 0x{materialType:X8} requires the compatibility viewer.";
            }

            offset = materialEnd;
        }

        if (materials.Count != numMaterials || offset != endOffset)
        {
            nativePreviewUnsupportedReason ??= "Incomplete DFF material declarations retain the compatibility viewer.";
        }
        return materials.ToArray();
    }

    public static RwSkinData? ParseSkinPlg(byte[] data, int offset, int size)
    {
        if (offset < 0 || size < 8 || offset > data.Length - 8)
        {
            return null;
        }

        var numBones = BitConverter.ToInt32(data, offset);
        var numVerts = BitConverter.ToInt32(data, offset + 4);
        if (numBones <= 0 || numBones > 256 || numVerts <= 0)
        {
            return null;
        }

        var expectedSize = 8L + (long)numVerts * 4 + (long)numVerts * 16 + (long)numBones * 76;
        if (expectedSize > size || expectedSize > data.Length - (long)offset)
        {
            return null;
        }

        var pos = offset + 8;
        var boneIndices = new byte[numVerts * 4];
        Buffer.BlockCopy(data, pos, boneIndices, 0, numVerts * 4);
        pos += numVerts * 4;

        var boneWeights = new float[numVerts * 4];
        Buffer.BlockCopy(data, pos, boneWeights, 0, numVerts * 16);
        pos += numVerts * 16;

        var bones = new RwSkinBone[numBones];
        for (var i = 0; i < numBones; i++)
        {
            var id = BitConverter.ToInt32(data, pos);
            var index = BitConverter.ToInt32(data, pos + 4);
            var boneFlags = BitConverter.ToInt32(data, pos + 8);
            var transform = new Matrix4x4(
                BitConverter.ToSingle(data, pos + 12), BitConverter.ToSingle(data, pos + 16),
                BitConverter.ToSingle(data, pos + 20), 0f,
                BitConverter.ToSingle(data, pos + 28), BitConverter.ToSingle(data, pos + 32),
                BitConverter.ToSingle(data, pos + 36), 0f,
                BitConverter.ToSingle(data, pos + 44), BitConverter.ToSingle(data, pos + 48),
                BitConverter.ToSingle(data, pos + 52), 0f,
                BitConverter.ToSingle(data, pos + 60), BitConverter.ToSingle(data, pos + 64),
                BitConverter.ToSingle(data, pos + 68), 1f);

            bones[i] = new RwSkinBone(id, index, boneFlags, transform);
            pos += 76;
        }

        return new RwSkinData
        {
            NumBones = numBones,
            NumVertices = numVerts,
            BoneIndices = boneIndices,
            BoneWeights = boneWeights,
            Bones = bones
        };
    }

    /// <summary>Retains compatibility material factors and observes otherwise skipped effect/texture declarations.</summary>
    /// <param name="data">The borrowed DFF bytes.</param>
    /// <param name="offset">The existing cursor advanced through the material header and texture.</param>
    /// <param name="endOffset">The declared material boundary used by compatibility parsing.</param>
    /// <param name="observationEnd">The material boundary intersected with its enclosing material list.</param>
    /// <param name="nativePreviewUnsupportedReason">Retains the first unrepresented or malformed declaration.</param>
    /// <returns>The material factors and bounded source metadata without qualifying unknown effects.</returns>
    private static RwMaterial ParseMaterial(byte[] data, ref int offset, int endOffset, int observationEnd,
        ref string? nativePreviewUnsupportedReason)
    {
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var structSize))
        {
            nativePreviewUnsupportedReason ??= "An unobserved DFF material retains the compatibility viewer.";
            return DefaultMaterial();
        }

        if (structSize != 28)
        {
            nativePreviewUnsupportedReason ??= "The DFF material struct extent is not the supported source declaration.";
        }
        var pos = offset + 4;
        if (structSize > endOffset - (long)offset || structSize > data.Length - (long)offset)
        {
            nativePreviewUnsupportedReason ??= "An out-of-range DFF material header retains the compatibility viewer.";
        }
        var red = data[pos];
        var green = data[pos + 1];
        var blue = data[pos + 2];
        var alpha = data[pos + 3];
        pos += 8;
        var isTextured = BitConverter.ToInt32(data, pos) != 0;
        pos += 4;
        var ambient = BitConverter.ToSingle(data, pos);
        pos += 4;
        var specular = BitConverter.ToSingle(data, pos);
        pos += 4;
        var diffuse = BitConverter.ToSingle(data, pos);

        offset += (int)structSize;
        RwNeversoftMaterialPayload.ReadFirstExtension(data, offset, observationEnd, out var gsAlpha, out var gsAlphaFix);
        var pluginReason = RwDffNeversoftObservation.Read(data, offset, observationEnd, RW_MATERIAL,
            out var neversoftMaterial, out _);
        nativePreviewUnsupportedReason ??= pluginReason;

        string? textureName = null;
        string? maskName = null;
        RwTextureSampler? textureSampler = null;
        RwNeversoftTextureWords? neversoftTexture = null;
        if (isTextured)
        {
            while (offset < endOffset && offset + 12 <= data.Length)
            {
                if (!TryReadAnyChunk(data, ref offset, endOffset, out var childType, out var childSize))
                {
                    break;
                }

                var childEnd = offset + (int)childSize;
                if (childSize > endOffset - (long)offset)
                {
                    nativePreviewUnsupportedReason ??= "An out-of-range DFF material child retains the compatibility viewer.";
                }
                if (childType == RW_TEXTURE)
                {
                    (textureName, maskName, textureSampler, neversoftTexture) = ParseTexture(data, ref offset, childEnd, ref nativePreviewUnsupportedReason);
                    offset = childEnd;
                    break;
                }

                nativePreviewUnsupportedReason ??= childType == RW_EXTENSION
                    ? RwDffFile.StaticPreviewExtensionReason(data, offset, childSize, RW_MATERIAL)
                    : $"DFF material chunk 0x{childType:X8} requires the compatibility viewer.";
                offset = childEnd;
            }
        }
        if (isTextured && string.IsNullOrWhiteSpace(textureName))
        {
            nativePreviewUnsupportedReason ??= "An unresolved DFF texture declaration retains the compatibility viewer.";
        }
        if (!string.IsNullOrEmpty(maskName))
        {
            nativePreviewUnsupportedReason ??= "A separate DFF texture mask retains the compatibility viewer.";
        }
        nativePreviewUnsupportedReason ??= RwDffFile.StaticPreviewRemainingChildrenReason(data, offset, endOffset, RW_MATERIAL);

        return new RwMaterial
        {
            R = red,
            G = green,
            B = blue,
            A = alpha,
            TextureName = textureName,
            MaskName = maskName,
            TextureSampler = textureSampler,
            Ambient = ambient,
            Specular = specular,
            Diffuse = diffuse,
            GsAlpha = gsAlpha,
            GsAlphaFix = gsAlphaFix,
            NeversoftMaterial = neversoftMaterial,
            NeversoftTexture = neversoftTexture
        };
    }

    /// <summary>Retains bounded texture names and the complete original sampler without inventing missing values.</summary>
    /// <param name="data">The borrowed DFF bytes.</param>
    /// <param name="offset">The texture payload position, advanced through observed children.</param>
    /// <param name="endOffset">The original texture chunk boundary.</param>
    /// <param name="nativePreviewUnsupportedReason">Retains the first unsupported or malformed source declaration.</param>
    /// <returns>The compatibility names and a sampler only when its complete four-byte declaration was observed.</returns>
    private static (string? name, string? mask, RwTextureSampler? sampler, RwNeversoftTextureWords? plugin) ParseTexture(byte[] data, ref int offset, int endOffset,
        ref string? nativePreviewUnsupportedReason)
    {
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var structSize))
        {
            nativePreviewUnsupportedReason ??= "An unobserved DFF texture retains the compatibility viewer.";
            return (null, null, null, null);
        }
        if (structSize > endOffset - (long)offset || structSize > data.Length - (long)offset)
        {
            nativePreviewUnsupportedReason ??= "An out-of-range DFF texture header retains the compatibility viewer.";
            return (null, null, null, null);
        }
        RwTextureSampler? sampler = null;
        if (structSize == sizeof(uint))
        {
            sampler = new RwTextureSampler(BitConverter.ToUInt32(data, offset));
            if ((sampler.RawWord & 0xFFFE0000) != 0 || sampler.FilterMode is < 1 or > 6 ||
                sampler.AddressU is < 1 or > 3 || sampler.AddressV is < 1 or > 3)
            {
                nativePreviewUnsupportedReason ??= "DFF texture sampler values require the compatibility viewer.";
            }
        }
        else
        {
            nativePreviewUnsupportedReason ??= "The DFF texture sampler struct is not a complete four-byte declaration.";
        }
        offset += (int)structSize;

        string? name = null;
        if (TryReadChunk(data, ref offset, endOffset, RW_STRING, out var nameSize))
        {
            if (nameSize > endOffset - (long)offset || nameSize > data.Length - (long)offset)
            {
                nativePreviewUnsupportedReason ??= "An out-of-range DFF texture name retains the compatibility viewer.";
                return (null, null, sampler, null);
            }
            if (Array.IndexOf(data, (byte)0, offset, (int)nameSize) < 0)
            {
                nativePreviewUnsupportedReason ??= "An unterminated DFF texture name retains the compatibility viewer.";
            }
            name = ReadNullTerminatedString(data, offset, (int)nameSize);
            offset += (int)nameSize;
        }
        else
        {
            nativePreviewUnsupportedReason ??= "An unobserved DFF texture name retains the compatibility viewer.";
        }

        string? mask = null;
        if (TryReadChunk(data, ref offset, endOffset, RW_STRING, out var maskSize))
        {
            if (maskSize > endOffset - (long)offset || maskSize > data.Length - (long)offset)
            {
                nativePreviewUnsupportedReason ??= "An out-of-range DFF texture mask retains the compatibility viewer.";
                return (name, null, sampler, null);
            }
            if (Array.IndexOf(data, (byte)0, offset, (int)maskSize) < 0)
            {
                nativePreviewUnsupportedReason ??= "An unterminated DFF texture mask retains the compatibility viewer.";
            }
            mask = ReadNullTerminatedString(data, offset, (int)maskSize);
            if (string.IsNullOrEmpty(mask))
            {
                mask = null;
            }

            offset += (int)maskSize;
        }
        else
        {
            nativePreviewUnsupportedReason ??= "An unobserved DFF texture mask retains the compatibility viewer.";
        }

        nativePreviewUnsupportedReason ??= RwDffFile.StaticPreviewRemainingChildrenReason(data, offset, endOffset, RW_TEXTURE);
        var pluginReason = RwDffNeversoftObservation.Read(data, offset, endOffset, RW_TEXTURE, out _, out var plugin);
        nativePreviewUnsupportedReason ??= pluginReason;
        return (name, mask, sampler, plugin);
    }

    private static RwMaterial DefaultMaterial()
    {
        return new RwMaterial
        {
            R = 255,
            G = 255,
            B = 255,
            A = 255,
            TextureName = null,
            MaskName = null
        };
    }
}
