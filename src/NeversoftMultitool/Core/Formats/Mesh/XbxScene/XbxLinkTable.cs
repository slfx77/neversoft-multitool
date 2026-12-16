// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>The table at the end of a model of several parts, such as a car with its wheels, that says where each part is.</summary>
internal static class XbxLinkTable
{
    /// <summary>Reads the table of an Xbox or Windows model.</summary>
    /// <param name="reader">Is at the first row.</param>
    /// <param name="count">The number of rows.</param>
    internal static XbxLink[] Read(BinaryReader reader, int count)
    {
        var links = new XbxLink[count];
        for (var i = 0; i < count; i++)
        {
            var part = reader.ReadUInt32();
            var parent = reader.ReadUInt32();
            var parentIndex = reader.ReadInt16();
            var bone = reader.ReadSByte();
            reader.ReadByte();
            reader.ReadUInt32();
            var place = new Matrix4x4();
            for (var cell = 0; cell < 16; cell++)
            {
                place[cell / 4, cell % 4] = reader.ReadSingle();
            }

            links[i] = new XbxLink
            {
                SectorChecksum = part,
                ParentChecksum = parent,
                ParentIndex = parentIndex,
                BoneIndex = bone,
                Index = (ushort)i,
                Transform = place
            };
        }

        return links;
    }

    /// <summary>Whether the table gives every part of a model its place: each row's parent comes before it, and each part has a row.</summary>
    /// <param name="links">The rows.</param>
    /// <param name="sectors">The parts.</param>
    internal static bool PlacesAll(IReadOnlyList<XbxLink> links, IReadOnlyList<XbxSector> sectors)
    {
        var parts = new Dictionary<int, uint>(links.Count);
        for (var i = 0; i < links.Count; i++)
        {
            var parent = links[i].ParentIndex;
            if (parent < -1 || parent >= i || !parts.TryAdd(links[i].BoneIndex, links[i].SectorChecksum))
            {
                return false;
            }
        }

        return links.Count > 0 && sectors.All(sector => parts.TryGetValue(sector.BoneIndex, out var part) && part == sector.Checksum);
    }
}
