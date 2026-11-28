namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Reads Project 8's PS3 v3 material list, independently of mesh order.
///     Offsets are relative to the list or its individual property block, never
///     to the geometry/VRAM payload. Work is O(M log M + P) for M records and P
///     shader inputs; storage is O(M + P), bounded by the material-list extent.
/// </summary>
internal static class NextGenPs3Materials
{
    internal const int RecordSize = 0x414;

    /// <summary>
    ///     Optional enrichment must not withdraw otherwise valid geometry or its
    ///     editable rig. A malformed material list retains the previous untextured
    ///     recovery; the strict reader remains available for diagnostics/tests.
    /// </summary>
    internal static Dictionary<uint, XbxMaterial>? ReadOptional(byte[] data)
    {
        try
        {
            return Read(data);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Returns null for a different material dialect or an empty geometry-only
    ///     list. Recognized lists are validated completely before publication.
    /// </summary>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="InvalidDataException">A recognized list is malformed.</exception>
    internal static Dictionary<uint, XbxMaterial>? Read(byte[] data) => ReadList(data, false, default);

    internal static Dictionary<uint, XbxMaterial>? ReadList(byte[] data, bool park, CancellationToken token) =>
        NextGenMaterialList.Read(data, RecordSize, 0x40C,
            (checksum, record, start, end, last) => park
                ? P8Ps3ParkMaterials.ReadRecord(data, checksum, record, start, end, last)
                : ReadSkinMaterial(checksum, ReadInputs(data, start, end)), token);

    internal static NextGenPs3MaterialInfo ReadInputs(byte[] data, int start, int end)
    {
        var inputs = NextGenMaterialList.ReadInputs(data, start, end, 0xBEEF0B0E);
        return new NextGenPs3MaterialInfo(inputs.ShaderChecksum, inputs.TextureChecksums, inputs.VertexProperties,
            inputs.PixelProperties, inputs.RenderState, null);
    }

    private static XbxMaterial ReadSkinMaterial(uint checksum, NextGenPs3MaterialInfo inputs)
    {
        // Original PS3 materiallibrary.bin.ps3 names both templates and maps
        // source samples to m_TopSampler. SkinShader: sample 1 / m_d vector 5;
        // NormalMapCharacter_SeperateChannels: sample 0 / m_d vector 1.
        // Their normal/diffuse order differs; texture appearance is not a key.
        var (diffuse, colorIndex) = inputs.ShaderChecksum switch
        {
            0x852105C8 => (1, 5),
            0xCC90770A => (0, 1),
            _ => (-1, -1)
        };
        var values = new NextGenMaterialList.Inputs(inputs.ShaderChecksum, inputs.TextureChecksums,
            inputs.VertexProperties, inputs.PixelProperties, inputs.RenderState);
        return new XbxMaterial
        {
            Checksum = checksum,
            NameChecksum = checksum,
            NumPasses = 1,
            SingleSided = false,
            Passes = [NextGenMaterialList.DiffusePass(values, diffuse, colorIndex)],
            NextGenPs3 = inputs with { DiffuseTextureIndex = diffuse >= 0 ? diffuse : null }
        };
    }
}
