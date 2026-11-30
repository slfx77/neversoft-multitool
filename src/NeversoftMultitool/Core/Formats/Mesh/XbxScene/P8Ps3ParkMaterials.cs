// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Reads the original v3 list from a Project 8 PS3 rigid scene selected by its park owner.</summary>
internal static class P8Ps3ParkMaterials
{
    internal static Dictionary<uint, XbxMaterial> Read(byte[] scene, CancellationToken token = default)
        => NextGenPs3Materials.ReadList(scene, true, token)
           ?? throw new InvalidDataException("Project 8 PS3 park has no recognized v3 material table.");

    internal static XbxMaterial ReadRecord(byte[] data, uint checksum, int record, int start, int end, bool last)
    {
        var raw = data.AsMemory(record, NextGenPs3Materials.RecordSize).ToArray();
        var properties = data.AsMemory(start, end - start).ToArray();
        if (last && checksum == 0 && properties.Length == 16 && BinaryPrimitives.ReadUInt32BigEndian(properties) == 0)
        {
            // The final zero-key entry owns a short block with no shader-input header.
            return new XbxMaterial
            {
                Checksum = checksum,
                NameChecksum = checksum,
                NumPasses = 1,
                Passes = [new XbxPass()],
                P8Ps3Park = new P8Ps3ParkMaterialInfo(raw, properties, [], true)
            };
        }

        var inputs = NextGenPs3Materials.ReadInputs(data, start, end);
        var roles = P8Ps3ParkSamplerBindings.Find(inputs.ShaderChecksum, inputs.RenderState[0],
            inputs.TextureChecksums.Count);
        // The primary diffuse can be a later terrain layer when an authored technique omits pass zero.
        var diffuse = P8Ps3ParkSamplerBindings.PrimaryDiffuse(roles);
        (int? Set, float Scale) uv = diffuse is { } index
            ? P8Ps3ParkSamplerBindings.DiffuseCoordinates(inputs, roles[index])
            : (null, 1f);
        if (uv.Set is null)
        {
            diffuse = null;
        }
        inputs = inputs with { DiffuseTextureIndex = diffuse };
        var pass0Color = P8Ps3ParkSamplerBindings.Pass0Color(inputs);
        var color = pass0Color.GetValueOrDefault();
        return new XbxMaterial
        {
            Checksum = checksum,
            NameChecksum = checksum,
            NumPasses = 1,
            Passes = [new XbxPass
            {
                TextureChecksum = diffuse is { } slot ? inputs.TextureChecksums[slot] : 0,
                HasColor = pass0Color.HasValue,
                Color = new Vector3(color.X, color.Y, color.Z),
                ColorW = color.W
            }],
            NextGenPs3 = inputs,
            P8Ps3Park = new P8Ps3ParkMaterialInfo(raw, properties, roles, false, uv.Set, uv.Scale)
        };
    }
}
