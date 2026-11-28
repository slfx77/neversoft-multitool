// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2Scene;

/// <summary>A source owner's primary slot and finite insertion priority, independent of texture identity.</summary>
internal readonly record struct ZoneTextureGroup(int Source, string Member, uint Slot, float Priority)
{
    /// <summary>Validates the plain owner profile and the requested one-based primary slot.</summary>
    internal static ZoneTextureGroup? Read(byte[] data, int header, int primaryCount, int secondaryCount,
        int source, string member, uint slot)
    {
        if (primaryCount <= 0 || secondaryCount < 0 || slot == 0 || slot > primaryCount || header < 0 ||
            (long)header + 16 + primaryCount * 80L + secondaryCount * 64L > data.Length)
        {
            return null;
        }
        var selected = header + 16 + checked((int)(slot - 1)) * 80;
        for (var index = 0; index < primaryCount; index++)
        {
            var row = data.AsSpan(header + 16 + index * 80, 80);
            // Retail can regroup equal priorities using flags, and sort marked groups internally.
            // Admit only uniform plain source groups; runtime scene flag 8 is applied to the owner.
            if (BinaryPrimitives.ReadUInt32LittleEndian(row[12..]) != 0 ||
                !float.IsFinite(BinaryPrimitives.ReadSingleLittleEndian(row[4..])) ||
                (ulong)BinaryPrimitives.ReadUInt32LittleEndian(row[64..]) +
                BinaryPrimitives.ReadUInt32LittleEndian(row[60..]) > (uint)secondaryCount)
            {
                return null;
            }
        }
        var group = data.AsSpan(selected, 80);
        return new ZoneTextureGroup(source, member, slot, BinaryPrimitives.ReadSingleLittleEndian(group[4..]));
    }
}
