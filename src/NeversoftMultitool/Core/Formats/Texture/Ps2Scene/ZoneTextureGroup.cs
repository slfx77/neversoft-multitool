// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2Scene;

/// <summary>A source owner's primary slot and finite insertion priority, independent of texture identity.</summary>
internal readonly record struct ZoneTextureGroup(int Source, string Member, uint Slot, float Priority)
{
    /// <summary>Validates the owner table and the requested slot's original equal-priority order.</summary>
    internal static ZoneTextureGroup? Read(byte[] data, int header, int primaryCount, int secondaryCount,
        int source, string member, uint slot)
    {
        if (primaryCount <= 0 || secondaryCount < 0 || slot == 0 || slot > primaryCount || header < 0 ||
            (long)header + 16 + primaryCount * 80L + secondaryCount * 64L > data.Length)
        {
            return null;
        }
        var selected = header + 16 + checked((int)(slot - 1)) * 80;
        var priority = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(selected + 4));
        for (var index = 0; index < primaryCount; index++)
        {
            var row = data.AsSpan(header + 16 + index * 80, 80);
            var otherPriority = BinaryPrimitives.ReadSingleLittleEndian(row[4..]);
            // SLUS_212.95 001C4A08–001C4A38 tests mask 8 when regrouping equal priorities.
            // The shipped group flag 4 leaves the insertion order intact.
            var flags = BinaryPrimitives.ReadUInt32LittleEndian(row[12..]);
            if (!float.IsFinite(otherPriority) ||
                (otherPriority == priority && flags is not (0 or 4)) ||
                (ulong)BinaryPrimitives.ReadUInt32LittleEndian(row[64..]) +
                BinaryPrimitives.ReadUInt32LittleEndian(row[60..]) > (uint)secondaryCount)
            {
                return null;
            }
        }
        return new ZoneTextureGroup(source, member, slot, priority);
    }
}
