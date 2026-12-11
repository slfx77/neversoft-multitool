// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Binds the park's v4 scene inputs to the corresponding Xbox 360 MATL declarations.</summary>
internal static class ProvingGroundXenParkMaterials
{
    internal static Dictionary<uint, XbxMaterial> Read(byte[] scene, byte[] materialLibrary, CancellationToken token = default,
        bool bell = false)
    {
        token.ThrowIfCancellationRequested();
        var library = new ProvingGroundXenMaterialLibrary(materialLibrary, token, bell);
        return ProvingGroundSkinMaterials.ReadRecords(scene, library.FindBase, park: true, xbox: true, token)
            ?? throw new InvalidDataException("Invalid Proving Ground Xbox 360 v4 scene material list.");
    }
}
