// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Original named character-select artwork used by the Models browser and portable thumbnail exporter.</summary>
internal static class GbcSkaterCards
{
    internal sealed record Actor(string Id, string Name, DecodedImage Image);

    internal static IReadOnlyList<Actor> Read(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long? length = source switch
        {
            ArchiveAssetSource archived => archived.Entry.Size,
            { FileSystemPath: { } path } => new FileInfo(path).Length,
            _ => null
        };
        if (length is not null and not (0x100000 or 0x200000))
        {
            return [];
        }

        var rom = source.ReadBytes();
        return rom.Length switch
        {
            0x100000 => GbcThps1SkaterCards.Read(rom, token),
            0x200000 => GbcThps2SkaterCards.Read(rom, token),
            _ => []
        };
    }
}
