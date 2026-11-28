namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Original Xbox 360 0x134-byte material records in the qualified later native skin route.</summary>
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
