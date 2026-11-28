namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Reads an owner-qualified THAW Xbox 360 rigid scene with its original v3
///     base diffuse bindings. The caller establishes the park main and texture
///     bank identity; neither the suffix nor this parser identifies a park.
///     Additional source passes remain metadata, not a claim of shader parity.
/// </summary>
internal static class ThawXenRigidSceneFile
{
    internal static bool IsSceneName(string fileName)
    {
        return fileName.EndsWith(".scn.xen", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".scn.mdl.xen", StringComparison.OrdinalIgnoreCase);
    }

    internal static XbxScene Parse(string fileName, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(data);
        if (!IsSceneName(fileName))
        {
            throw new InvalidDataException("THAW Xbox 360 rigid parsing requires an original SCN entry");
        }

        try
        {
            var materials = ThawXenV3MaterialTable.Read(data, allowTableExtensions: true);
            return NextGenSceneFile.ParseThawXenRigid(data, materials);
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("THAW Xbox 360 rigid scene contains overflowing counts or pointers", ex);
        }
    }
}
