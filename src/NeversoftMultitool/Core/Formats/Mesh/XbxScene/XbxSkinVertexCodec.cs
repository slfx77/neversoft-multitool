namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal static class XbxSkinVertexCodec
{
    public static void ReadSkinningData(BinaryReader r, ref XbxVertex vertex)
    {
        var packedWeights = r.ReadUInt32();
        // Bone indices are 4×u16, stored pre-multiplied by 3 (the engine's
        // matrix-row stride; nxtools fmt_thscene_import.py divides by 3). The
        // old 4×u8 read under-consumed the record by 4 bytes and shifted every
        // later field: the packed normal was read from bone indices 2/3
        // (cardinal-axis garbage), the vertex colour from the packed-normal
        // bits (per-vertex rainbow noise), and UV0.u from the colour dword —
        // confirmed against ped_boone_full.skin.wpc, whose sMesh stride (48)
        // only fits the u16 layout.
        var boneIndex0 = ReadBoneIndex(r);
        var boneIndex1 = ReadBoneIndex(r);
        var boneIndex2 = ReadBoneIndex(r);
        var boneIndex3 = ReadBoneIndex(r);

        // Xbox NORMPACKED3 stores three nonnegative weights in signed 11/11/10-bit
        // lanes. The shader reads at most three matrices; the fourth SHORT4 index
        // has no authored weight. Normalize only the packed lanes for quantization.
        var weight0 = (packedWeights & 0x7FF) / 1023f;
        var weight1 = ((packedWeights >> 11) & 0x7FF) / 1023f;
        var weight2 = ((packedWeights >> 22) & 0x3FF) / 511f;

        var sum = weight0 + weight1 + weight2;
        if (sum > 0)
        {
            var invSum = 1f / sum;
            weight0 *= invSum;
            weight1 *= invSum;
            weight2 *= invSum;
        }

        vertex.BoneIndex0 = boneIndex0;
        vertex.BoneIndex1 = boneIndex1;
        vertex.BoneIndex2 = boneIndex2;
        vertex.BoneIndex3 = boneIndex3;
        vertex.BoneWeight0 = weight0;
        vertex.BoneWeight1 = weight1;
        vertex.BoneWeight2 = weight2;
        vertex.BoneWeight3 = 0f;
        vertex.HasSkinData = packedWeights != 0 || boneIndex0 != 0 || boneIndex1 != 0 || boneIndex2 != 0 ||
                             boneIndex3 != 0;
    }

    private static byte ReadBoneIndex(BinaryReader r)
    {
        var storedIndex = r.ReadUInt16();
        if (storedIndex % 3 != 0 || storedIndex / 3 > byte.MaxValue)
        {
            throw new InvalidDataException($"Invalid pre-multiplied bone index: {storedIndex}");
        }

        return (byte)(storedIndex / 3);
    }
}
