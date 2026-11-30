namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Original Xbox 360 v3 material records and the shader inputs owned by each record.</summary>
internal static class NextGenXenMaterials
{
    internal const int RecordSize = 0x134;

    internal static Dictionary<uint, XbxMaterial>? ReadOptional(byte[] data)
    {
        try
        {
            return Read(data);
        }
        catch (InvalidDataException)
        {
            // Optional material enrichment never removes a previously editable native skin.
            return null;
        }
    }

    internal static Dictionary<uint, XbxMaterial>? Read(byte[] data) =>
        NextGenMaterialList.Read(data, RecordSize, 0x12C,
            (checksum, _, start, end, _) => ReadMaterial(checksum, NextGenMaterialList.ReadInputs(data, start, end, 0)),
            default);

    internal static Dictionary<uint, XbxMaterial>? ReadRigid(byte[] data, CancellationToken token) =>
        NextGenMaterialList.Read(data, RecordSize, 0x12C, (checksum, _, start, end, last) =>
        {
            // The last zero-key record has no shader arrays. Skate Park references it from one draw.
            if (last && checksum == 0 && end - start == 16 && NextGenSceneBinary.ReadUInt32(data, start) == 0)
            {
                return new XbxMaterial { Checksum = checksum, NumPasses = 1, Passes = [new XbxPass()] };
            }
            // Preserve all original shader inputs for inspection. The park shaders use
            // different techniques from the qualified skater diffuse projections.
            var inputs = NextGenMaterialList.ReadInputs(data, start, end, 0);
            return CreateMaterial(checksum, inputs, -1, -1);
        }, token);

    private static XbxMaterial ReadMaterial(uint checksum, NextGenMaterialList.Inputs inputs)
    {
        // The shipped Xen MATL library independently maps m_TopSampler and m_d.
        // Other techniques (including SeparateChannels 3/4/7/8) have no such sampler.
        var (diffuse, color) = (inputs.ShaderChecksum, inputs.RenderState[0]) switch
        {
            (0x852105C8, 1 or 2 or 3 or 4) => (1, 5),
            (0xCC90770A, 1 or 2 or 5 or 6) => (0, 1),
            _ => (-1, -1)
        };
        return CreateMaterial(checksum, inputs, diffuse, color);
    }

    private static XbxMaterial CreateMaterial(uint checksum, NextGenMaterialList.Inputs inputs, int diffuse, int color)
    {
        return new XbxMaterial
        {
            Checksum = checksum,
            NameChecksum = checksum,
            NumPasses = 1,
            SingleSided = false,
            Passes = [NextGenMaterialList.DiffusePass(inputs, diffuse, color)],
            NextGenXen = new NextGenXenMaterialInfo(inputs.ShaderChecksum, inputs.TextureChecksums,
                inputs.VertexProperties, inputs.PixelProperties, inputs.RenderState, diffuse >= 0 ? diffuse : null)
        };
    }
}
