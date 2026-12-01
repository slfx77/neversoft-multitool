// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.N64;

namespace NeversoftMultitool.Core.Formats.Mesh.N64;

/// <summary>Named skater model variants in the verified US THPS2 cartridge.</summary>
internal static class Thps2N64SkaterCatalog
{
    private const int RosterOffset = 0xD8150;
    private const int RecordSize = 0x190;
    private const int ProfileCount = 20;
    private const int OutfitSize = 0x10;
    private const int DisplayNameOffset = 0x40;
    private const int MaximumNameBytes = 64;

    internal static bool IsSupportedCartridge(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[64];
        if (stream.Length < header.Length)
        {
            return false;
        }

        stream.ReadExactly(header);
        return IsSupportedHeader(header);
    }

    internal static bool IsSupportedHeader(ReadOnlySpan<byte> header) =>
        header.Length >= 64 && BinaryPrimitives.ReadUInt32BigEndian(header) == 0x80371240 &&
        BinaryPrimitives.ReadUInt64BigEndian(header[0x10..]) == 0x99150E181266E6A5 &&
        header.Slice(0x3B, 4).SequenceEqual("NTQE"u8) && header[0x3F] == 0;

    internal static IReadOnlyList<Entry> Read(ArchiveAssetBackend archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (archive.Type != ArchiveAssetType.N64 || Find(archive, N64AssetCarver.BootAssetPath) is not { } bootSource)
        {
            return [];
        }
        var bytes = bootSource.ReadBytes();
        if (bytes.Length < RosterOffset + ProfileCount * RecordSize || N64BootImage.TryOpen(bytes) is not { } boot)
        {
            return [];
        }

        var slots = N64BundleNameTable.Resolve(boot).ToLookup(row => row.Value, StringComparer.OrdinalIgnoreCase);
        var entries = new List<Entry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < ProfileCount; index++)
        {
            token.ThrowIfCancellationRequested();
            // Four create-a-skater slots point at Jamie's starting model. Slot 18 has no named profile.
            if (index is >= 13 and <= 16 or 18)
            {
                continue;
            }
            var row = RosterOffset + index * RecordSize;
            if (ReadDisplayName(boot, bytes, boot.ReadUInt32(row + DisplayNameOffset)) is not { } name)
            {
                continue;
            }
            for (var offset = row; offset < row + DisplayNameOffset; offset += OutfitSize)
            {
                var id = boot.TryReadCString(boot.ReadUInt32(offset));
                var bank = boot.ReadUInt32(offset + 8);
                if (id is null || bank == uint.MaxValue || slots[id].Take(2).ToArray() is not [var slot])
                {
                    continue;
                }
                var member = FormattableString.Invariant($"models/{slot.Key:D3}/{slot.Key:D3}_{slot.Value}.psx.n64");
                if (Find(archive, member) is { } shell && N64ModelCompanions.TryReadRenderBankId(shell) == bank &&
                    seen.Add(id))
                {
                    entries.Add(new Entry(id, name, shell));
                }
            }
        }
        return entries;
    }

    internal sealed record Entry(string Id, string Name, ArchiveAssetSource Source);

    private static ArchiveAssetSource? Find(ArchiveAssetBackend archive, string path)
    {
        var matches = archive.FindAllByName(Path.GetFileName(path))
            .Where(entry => entry.FullName.Equals(path, StringComparison.Ordinal)).Take(2).ToArray();
        return matches is [{ Size: > 0 } entry] ? new ArchiveAssetSource(archive, entry) : null;
    }

    private static string? ReadDisplayName(N64BootImage boot, byte[] bytes, uint address)
    {
        if (!boot.TryGetOffset(address, out var offset))
        {
            return null;
        }
        var text = bytes.AsSpan(offset, Math.Min(MaximumNameBytes, bytes.Length - offset));
        var terminator = text.IndexOf((byte)0);
        if (terminator <= 0)
        {
            return null;
        }
        foreach (var value in text[..terminator])
        {
            if (value != (byte)'\n' && value is (< 0x20 or > 0x7E))
            {
                return null;
            }
        }
        // The line break in "Tony\n Hawk" or "Spider-\nMan" does not add whitespace to the displayed name.
        var name = Encoding.ASCII.GetString(text[..terminator]).Replace("\n", "", StringComparison.Ordinal).Trim();
        return name.Length > 0 ? name : null;
    }
}
