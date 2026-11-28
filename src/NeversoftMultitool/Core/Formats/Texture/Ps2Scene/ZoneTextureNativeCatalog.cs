using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2Scene;

/// <summary>Keeps original texture member bytes only for callers that need GS texels.</summary>
internal sealed class ZoneTextureNativeCatalog
{
    private readonly Dictionary<(int Source, string Member), Owner> _members = [];
    private readonly Dictionary<(NativeRecord Record, ulong Texa), GsTexture?> _decoded = [];
    private readonly Lock _cacheLock = new();

    internal void Add(byte[] data, IReadOnlyList<ThawZoneTexFile.ZoneTexHeaderEntry> entries,
        int sourceIndex, string source, string member, long entryOffset = 0)
    {
        if (!ThawZoneTexOwnerBlobDecoder.TryFindOwnerBlobHeader(data, out var header, out var primaryCount,
                out var secondaryCount,
                out var baseA, out var baseB, out var dmaStart))
        {
            return;
        }

        _members.Add((sourceIndex, member), new Owner(data, header, baseA, baseB, dmaStart, source, entries,
            entryOffset, primaryCount, secondaryCount));
    }

    /// <summary>Resolves a passed owner and slot without consulting texture-checksum fallback rules.</summary>
    internal ZoneTextureGroup? ResolveGroup(int source, long entryOffset, uint slot)
    {
        Owner? selected = null;
        string? member = null;
        foreach (var pair in _members)
        {
            if (pair.Key.Source != source || pair.Value.EntryOffset != entryOffset)
            {
                continue;
            }
            if (selected is not null)
            {
                return null;
            }
            selected = pair.Value;
            member = pair.Key.Member;
        }
        return selected is not null && member is not null
            ? ZoneTextureGroup.Read(selected.Data, selected.Header, selected.PrimaryCount,
                selected.SecondaryCount, source, member, slot)
            : null;
    }

    internal GsTexture? Resolve(Ps2GeomTextureResolution resolution, ulong texa)
    {
        if (resolution.NativeRecord is not { } address
            || !_members.TryGetValue((address.Source, resolution.EntryLabel), out var owner)
            || owner.Source != resolution.SourceLabel || (uint)address.Header >= owner.Entries.Count)
        {
            return null;
        }

        var record = new NativeRecord(owner, owner.Entries[address.Header]);
        var tex0 = new GsTex0(record.Entry.Tex0);
        if (record.Entry.Checksum != resolution.Checksum || tex0.Width > 1024 || tex0.Height > 1024)
        {
            return null;
        }

        var dependsOnTexa = tex0.Psm == Ps2GsVram.PSMCT16
                            || (tex0.Psm == Ps2GsVram.PSMT4 && record.Entry.PaletteBytes == 32)
                            || (tex0.Psm == Ps2GsVram.PSMT8 && record.Entry.PaletteBytes == 512);
        var key = (record, dependsOnTexa ? texa : 0UL);
        lock (_cacheLock)
        {
            if (!_decoded.TryGetValue(key, out var native))
            {
                native = DecodeChain(record, tex0, texa);
                _decoded.Add(key, native);
            }

            return native;
        }
    }

    private static GsTexture? DecodeChain(NativeRecord record, GsTex0 tex0, ulong texa)
    {
        var entry = record.Entry;
        var owner = record.Owner;
        var levelZero = Decode(owner, entry, texa);
        if (levelZero == null || entry.MipLevelCount == 0)
        {
            return levelZero;
        }

        var bits = Ps2TexPixelDecoder.GetBitsPerPixel(tex0.Psm);
        var baseBytes = ((long)tex0.Width * tex0.Height * bits + 7) / 8;
        var offset = entry.BasePixelBytes == 0 ? baseBytes : entry.BasePixelBytes;
        if (offset < baseBytes || bits == 0)
        {
            return levelZero;
        }

        var levels = new List<GsTexture>();
        for (var level = 1; level <= Math.Min(6u, entry.MipLevelCount); level++)
        {
            var tw = Math.Max(0, tex0.Tw - level);
            var th = Math.Max(0, tex0.Th - level);
            var byteCount = ((1L << (tw + th)) * bits + 7) / 8;
            var start = entry.CumulativeOffset + offset;
            if (offset + byteCount > entry.DataSize || start > uint.MaxValue)
            {
                break;
            }

            var mipEntry = entry with
            {
                Tex0 = (entry.Tex0 & ~(0xFFUL << 26)) | ((ulong)tw << 26) | ((ulong)th << 30),
                CumulativeOffset = (uint)start,
                DataSize = (uint)byteCount,
                MipLevelCount = 0
            };
            var mip = Decode(owner, mipEntry, texa, level);
            if (mip == null)
            {
                break;
            }

            levels.Add(mip);
            offset += byteCount;
        }

        return levelZero with { Mipmaps = levels };
    }

    private static GsTexture? Decode(Owner owner, ThawZoneTexFile.ZoneTexHeaderEntry entry, ulong texa,
        int mipLevel = 0)
    {
        var texture = ThawZoneTexOwnerBlobDecoder.DecodeRecord(owner.Data, entry, owner.Header, owner.BaseA,
            owner.BaseB, owner.DmaStart, texa, mipLevel);
        return texture?.Pixels is { } rgba ? new GsTexture(texture.Width, texture.Height, rgba) : null;
    }

    private sealed record Owner(byte[] Data, int Header, int BaseA, int BaseB, int DmaStart, string Source,
        IReadOnlyList<ThawZoneTexFile.ZoneTexHeaderEntry> Entries, long EntryOffset, int PrimaryCount,
        int SecondaryCount);
    private sealed record NativeRecord(Owner Owner, ThawZoneTexFile.ZoneTexHeaderEntry Entry);
}
