using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;

internal static class ThawPs2SkinSetupMapping
{
    internal static GsRegisters ParseDirectBlockRegisters(byte[] data, int directOffset)
    {
        var result = new GsRegisters();
        if (directOffset < 0 || (long)directOffset + 4 > data.Length)
        {
            return result;
        }

        var qwc = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(directOffset));
        var gifStart = directOffset + 4;
        var gifEnd = (long)gifStart + (qwc << 4);
        if (gifEnd > data.Length || qwc == 0 || gifStart + 16 > data.Length)
        {
            return result;
        }

        var gifLo = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(gifStart));
        var nloop = (int)(gifLo & 0x7FFF);
        var flg = (int)((gifLo >> 58) & 3);
        var nreg = (int)((gifLo >> 60) & 0xF);
        if (nreg == 0)
        {
            nreg = 16;
        }

        var gifHi = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(gifStart + 8));
        if (flg != 0 || nreg != 1 || (gifHi & 0xFF) != 0x0E)
        {
            return result;
        }

        var writes = new List<Ps2GsRegisterWrite>();
        for (var i = 0; i < nloop; i++)
        {
            var offset = gifStart + 16 + i * 16;
            if (offset + 16 > gifEnd)
            {
                break;
            }

            var dataVal = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset));
            var regHi = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset + 8));
            var regAddr = (int)(regHi & 0xFF);
            writes.Add(new Ps2GsRegisterWrite(regHi, dataVal));

            switch (regAddr)
            {
                case 0x06:
                    result.Tex0 = dataVal;
                    result.Tex0Cbp = (uint)((dataVal >> 37) & 0x3FFF);
                    break;
                case 0x42:
                    result.Alpha1 = dataVal;
                    break;
                case 0x47:
                    if ((dataVal & 1) != 0)
                    {
                        result.AlphaRef = (byte)((dataVal >> 4) & 0xFF);
                    }

                    break;
            }
        }

        result.SetupState = new Ps2GsSetupState(directOffset, gifLo, gifHi,
            writes.Count == nloop && gifStart + 16L * (nloop + 1) == gifEnd, writes);

        return result;
    }

    /// <summary>
    ///     What each setup of the drawing commands draws: setup 0 is whatever comes before the first section,
    ///     and setup i + 1 is section i, whose material the section table names.
    /// </summary>
    internal static SetupMappingInfo BuildSetupMappingInfo(
        byte[] data,
        byte[]? companionTexData,
        EntryRecord[] entries,
        IReadOnlyList<ThawSkinSection> sections)
    {
        var setupEntryIndices = new int[sections.Count + 1];
        for (var i = 0; i < sections.Count; i++)
        {
            var material = sections[i].MaterialChecksum;
            setupEntryIndices[i + 1] = Math.Max(0, Array.FindIndex(entries, e => e.MaterialChecksum == material));
        }

        int[] setupStarts = [.. sections.Select(section => section.SetupStart)];
        return new SetupMappingInfo(
            setupEntryIndices,
            AugmentTextureOverridesWithTex0Fallback(data, companionTexData, entries,
                BuildSlotDirectOffsets(setupStarts), setupEntryIndices));
    }

    /// <summary>
    ///     Setup-slot → DIRECT-block offset list for the branches whose slot 0 is
    ///     the VIF preamble (which has no DIRECT block of its own): slot i+1 maps
    ///     to setup boundary i (the 0x50/0x51 DIRECT VIF code offset).
    /// </summary>
    private static int[] BuildSlotDirectOffsets(int[] setupStarts)
    {
        var slots = new int[setupStarts.Length + 1];
        slots[0] = -1;
        for (var i = 0; i < setupStarts.Length; i++)
        {
            slots[i + 1] = setupStarts[i];
        }

        return slots;
    }

    /// <summary>
    ///     Fallback texture join: when an entry-table TextureChecksum is absent
    ///     from the companion .tex.ps2 (checksum mismatch, or a zeroed entry),
    ///     resolve the texture from GS state instead — the TEX0 register in the
    ///     setup's DIRECT block is what the engine binds before drawing, and the
    ///     companion metadata records carry the same TBP/CBP values. The direct
    ///     checksum join always wins: entries whose table checksum exists in the
    ///     companion are never touched, so currently-working files cannot change.
    /// </summary>
    private static Dictionary<int, uint>? AugmentTextureOverridesWithTex0Fallback(
        byte[] data,
        byte[]? companionTexData,
        EntryRecord[] entries,
        int[] slotDirectOffsets,
        int[] setupEntryIndices)
    {
        Dictionary<int, uint>? overrides = null;
        if (companionTexData is null || entries.Length == 0)
        {
            return null;
        }

        Dictionary<(uint, uint), uint>? tbpCbpToChecksum = null;
        HashSet<uint>? companionChecksums = null;
        Dictionary<uint, uint>? tbpToChecksum = null;

        var slotCount = Math.Min(setupEntryIndices.Length, slotDirectOffsets.Length);
        for (var slot = 0; slot < slotCount; slot++)
        {
            var directOffset = slotDirectOffsets[slot];
            if (directOffset < 0)
            {
                continue;
            }

            var entryIndex = setupEntryIndices[slot];
            if ((uint)entryIndex >= (uint)entries.Length)
            {
                continue;
            }

            if (overrides != null && overrides.ContainsKey(entryIndex))
            {
                continue;
            }

            tbpCbpToChecksum ??= BuildTbpCbpMap(companionTexData);
            if (tbpCbpToChecksum.Count == 0)
            {
                return overrides;
            }

            companionChecksums ??= [.. tbpCbpToChecksum.Values];
            if (companionChecksums.Contains(entries[entryIndex].TextureChecksum))
            {
                continue;
            }

            var tex0 = ExtractTex0FromDirect(data, directOffset);
            if (tex0 is null)
            {
                continue;
            }

            if (!tbpCbpToChecksum.TryGetValue(tex0.Value, out var rescued))
            {
                tbpToChecksum ??= BuildUnambiguousTbpMap(tbpCbpToChecksum);
                if (!tbpToChecksum.TryGetValue(tex0.Value.Tbp, out rescued))
                {
                    continue;
                }
            }

            overrides ??= [];
            overrides[entryIndex] = rescued;
        }

        return overrides;
    }

    /// <summary>
    ///     TBP-only fallback map for TEX0 joins whose CBP differs from the
    ///     companion record (e.g. relocated CLUTs). TBPs reused by more than one
    ///     distinct texture (VRAM reuse across frames) are ambiguous and dropped.
    /// </summary>
    private static Dictionary<uint, uint> BuildUnambiguousTbpMap(
        Dictionary<(uint Tbp, uint Cbp), uint> tbpCbpToChecksum)
    {
        var map = new Dictionary<uint, uint>();
        var ambiguous = new HashSet<uint>();
        foreach (var ((tbp, _), checksum) in tbpCbpToChecksum)
        {
            if (ambiguous.Contains(tbp))
            {
                continue;
            }

            if (map.TryGetValue(tbp, out var existing))
            {
                if (existing != checksum)
                {
                    map.Remove(tbp);
                    ambiguous.Add(tbp);
                }

                continue;
            }

            map[tbp] = checksum;
        }

        return map;
    }

    internal static byte[]? TryLoadCompanionTexData(string filePath)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (directory == null)
        {
            return null;
        }

        var stem = Path.GetFileName(filePath);
        if (stem.EndsWith(".skin.ps2", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem[..^".skin.ps2".Length];
        }
        else if (stem.EndsWith(".mdl.ps2", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem[..^".mdl.ps2".Length];
        }
        else if (stem.EndsWith(".iskin.ps2", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem[..^".iskin.ps2".Length];
        }
        else
        {
            stem = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(stem));
        }

        var texPath = CompanionSearch.FindCompanion(directory, stem, [".tex.ps2"], ["TEX", "Textures"]);
        return texPath != null && File.Exists(texPath)
            ? File.ReadAllBytes(texPath)
            : null;
    }

    private static (uint Tbp, uint Cbp)? ExtractTex0FromDirect(byte[] data, int directOffset)
    {
        if (directOffset + 4 > data.Length)
        {
            return null;
        }

        var qwc = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(directOffset));
        var gifStart = directOffset + 4;
        var gifEnd = gifStart + (qwc << 4);
        if (gifEnd > data.Length || qwc == 0 || gifStart + 16 > data.Length)
        {
            return null;
        }

        var gifLo = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(gifStart));
        var nloop = (int)(gifLo & 0x7FFF);
        var flg = (int)((gifLo >> 58) & 3);
        var nreg = (int)((gifLo >> 60) & 0xF);
        if (nreg == 0)
        {
            nreg = 16;
        }

        var gifHi = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(gifStart + 8));
        if (flg != 0 || nreg != 1 || (gifHi & 0xFF) != 0x0E)
        {
            return null;
        }

        for (var i = 0; i < nloop; i++)
        {
            var offset = gifStart + 16 + i * 16;
            if (offset + 16 > data.Length)
            {
                break;
            }

            var dataVal = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset));
            var regHi = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset + 8));
            if ((regHi & 0xFF) == 0x06)
            {
                var tbp = (uint)(dataVal & 0x3FFF);
                var cbp = (uint)((dataVal >> 37) & 0x3FFF);
                return (tbp, cbp);
            }
        }

        return null;
    }

    private static Dictionary<(uint, uint), uint> BuildTbpCbpMap(byte[] texData)
    {
        var map = new Dictionary<(uint, uint), uint>();
        if (texData.Length < 0x40)
        {
            return map;
        }

        var version = BitConverter.ToUInt16(texData, 0);
        if (version != 6)
        {
            foreach (var entry in ThawZoneTexFile.ParseHeaderEntries(texData))
            {
                var tbp = (uint)(entry.Tex0 & 0x3FFF);
                var cbp = (uint)((entry.Tex0 >> 37) & 0x3FFF);
                map.TryAdd((tbp, cbp), entry.Checksum);
            }

            return map;
        }

        var off1 = (int)BitConverter.ToUInt32(texData, 8);
        if (off1 <= 0x40 || off1 >= texData.Length)
        {
            return map;
        }

        for (var off = 0x40; off + 8 <= off1; off += 8)
        {
            var value = BitConverter.ToUInt64(texData, off);
            var tbp = (uint)(value & 0x3FFF);
            var tbw = (uint)((value >> 14) & 0x3F);
            var psm = (uint)((value >> 20) & 0x3F);
            var tw = (int)((value >> 26) & 0xF);
            var th = (int)((value >> 30) & 0xF);

            if (!Ps2TexPixelDecoder.IsValidPsm(psm))
            {
                continue;
            }

            if (tw < 1 || tw > 10 || th < 1 || th > 10)
            {
                continue;
            }

            if (tbp < 0x2BC0 || tbw < 1)
            {
                continue;
            }

            var checksumOffset = off - 0x10;
            if (checksumOffset < 0x40)
            {
                continue;
            }

            var checksum = BitConverter.ToUInt32(texData, checksumOffset);
            if (checksum <= 0xFFFF)
            {
                continue;
            }

            var cbp = (uint)((value >> 37) & 0x3FFF);
            map[(tbp, cbp)] = checksum;
        }

        return map;
    }
}
