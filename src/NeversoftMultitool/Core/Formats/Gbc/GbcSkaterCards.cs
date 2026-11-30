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
            0x100000 when rom.AsSpan(0x13F, 4).SequenceEqual("B3TE"u8) => GbcThps3SkaterCards.Read(rom, token),
            0x100000 => GbcThps1SkaterCards.Read(rom, token),
            0x200000 => GbcThps2SkaterCards.Read(rom, token),
            _ => []
        };
    }

    internal static DecodedImage CompositeArtwork(DecodedImage background, DecodedImage overlay, int left, int top,
        CancellationToken token)
    {
        var pixels = background.Pixels.ToArray();
        var rowBytes = background.Width * 4;
        for (var y = 0; y < background.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = overlay.Pixels.Span.Slice(((y + top) * overlay.Width + left) * 4, rowBytes);
            var destination = pixels.AsSpan(y * rowBytes, rowBytes);
            for (var x = 0; x < rowBytes; x += 4)
            {
                if (row[x + 3] != 0)
                {
                    row.Slice(x, 4).CopyTo(destination[x..]);
                }
            }
        }

        return new DecodedImage(background.Width, background.Height, pixels);
    }
}
