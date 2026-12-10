// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Texture.Psx;
using NeversoftMultitool.Core.Formats.Texture.Pvr;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Why the N-Gage route cannot draw a texture's colour key as the port does.</summary>
internal enum NgageKeyDoubt
{
    /// <summary>The port's fast path keys exactly the texels the decoder makes transparent.</summary>
    None,

    /// <summary>Texels use a key entry after the CLUT's first one.</summary>
    LaterKey,

    /// <summary>Texels use a key or black entry, and a black entry comes before the first key, or there is no key.</summary>
    BlackAhead,

    /// <summary>Texels use a key or black entry, and the first key entry carries bit 15 (0xFC1F).</summary>
    MarkedKey,

    /// <summary>The texture's CLUT and texels could not be read again: no origin, or not a 4-bit or 8-bit CLUT page.</summary>
    Unread
}

/// <summary>A texture's key verdict, with its CLUT's key and black entry counts for the census.</summary>
/// <param name="Doubt">Why the route cannot draw it, or <see cref="NgageKeyDoubt.None" />.</param>
/// <param name="KeyEntries">CLUT entries whose colour is 0x7C1F, bit 15 aside.</param>
/// <param name="BlackEntries">CLUT entries whose colour is 0x0000, bit 15 aside.</param>
internal readonly record struct NgageClutKeyFacts(NgageKeyDoubt Doubt, int KeyEntries, int BlackEntries);

/// <summary>
///     Tells which opaque textures the N-Gage port's fast-path colour key draws the way NMT's decoder does, from the
///     texture's own CLUT and texel indices.
/// </summary>
/// <remarks>
///     <para>
///         Every opaque textured level face takes the fast path: the polygon command 0x490D10 forms the mode from the
///         page depth (1 for 4-bit, 2 for 8-bit), adds 0x10 and more for a semi-transparent face and 4 for gouraud,
///         and 0x490F90-0x490FCC sends modes whose value without bit 4 is 1 or 2 to 0x497688 / 0x4974E0. The fast path
///         keys only the first CLUT index whose colour is 0x0000 (0x471CC4 4-bit, 0x471D90 8-bit); a later 0x0000
///         entry draws black, and the shade tables strip bit 15.
///     </para>
///     <para>
///         The port's palette loader was not read. Its key test can only work if it writes the first 0x7C1F entry as
///         0x0000, and the route relies on that and on nothing else the loader does. A texture is drawn when its texels
///         use no key or black entry, or when they use only the first key entry and black entries after it (black
///         either way: a later 0x0000 draws black, and a black entry with bit 15 shades to 0). The decoder makes every
///         0x7C1F entry transparent and draws black opaque, so the two agree there. Otherwise the result depends on the
///         unread loader (whether it writes later keys as 0x0000, whether it sets bit 15 on raw black, whether it keys
///         0xFC1F), and the route leaves the texture's faces out by name.
///     </para>
///     <para>
///         A texture is judged by every texel of its record, not by the texels each face covers. The record and the
///         CLUT are found by the decoder's rules (<see cref="PsxLibraryLookup" />): the first record whose name slot
///         holds the checksum, and the first CLUT with its id.
///     </para>
/// </remarks>
internal static class NgageClutKeys
{
    private const ushort Key = 0x7C1F;

    /// <summary>Judges a CLUT and the entries a texture's texels use.</summary>
    /// <param name="clut">The CLUT's 16-bit entries as stored.</param>
    /// <param name="used">Per entry, whether any texel uses it.</param>
    /// <returns>The verdict and the entry counts.</returns>
    internal static NgageClutKeyFacts Classify(ReadOnlySpan<ushort> clut, ReadOnlySpan<bool> used)
    {
        if (used.Length != clut.Length)
        {
            throw new ArgumentException("One flag per CLUT entry is needed.", nameof(used));
        }

        int firstKey = -1, firstBlack = -1, keys = 0, blacks = 0;
        for (var index = 0; index < clut.Length; index++)
        {
            switch (clut[index] & 0x7FFF)
            {
                case Key:
                    keys++;
                    firstKey = firstKey < 0 ? index : firstKey;
                    break;
                case 0:
                    blacks++;
                    firstBlack = firstBlack < 0 ? index : firstBlack;
                    break;
            }
        }

        bool usesKey = false, usesLaterKey = false, usesBlack = false;
        for (var index = 0; index < clut.Length; index++)
        {
            if (!used[index])
            {
                continue;
            }

            var color = clut[index] & 0x7FFF;
            usesKey |= color == Key && index == firstKey;
            usesLaterKey |= color == Key && index != firstKey;
            usesBlack |= color == 0;
        }

        var doubt = !usesKey && !usesLaterKey && !usesBlack ? NgageKeyDoubt.None
            : usesLaterKey ? NgageKeyDoubt.LaterKey
            : firstKey < 0 || (firstBlack >= 0 && firstBlack < firstKey) ? NgageKeyDoubt.BlackAhead
            : clut[firstKey] != Key ? NgageKeyDoubt.MarkedKey
            : NgageKeyDoubt.None;
        return new NgageClutKeyFacts(doubt, keys, blacks);
    }

    /// <summary>Reads a document texture's CLUT and texels again and judges them.</summary>
    /// <param name="origins">Where the texture was decoded from (<see cref="PsxTextureOriginTable" />).</param>
    /// <param name="size">The bound image's size; the record must have the same.</param>
    /// <param name="libraries">Libraries already opened for this scene, by reference.</param>
    /// <returns>The worst verdict over the origins, <see cref="NgageKeyDoubt.Unread" /> when there are none.</returns>
    internal static NgageClutKeyFacts Read(IReadOnlyList<PsxTextureOrigin> origins, (int Width, int Height) size,
        Dictionary<byte[], PsxLibraryIndex?> libraries)
    {
        ArgumentNullException.ThrowIfNull(origins);
        ArgumentNullException.ThrowIfNull(libraries);
        var worst = new NgageClutKeyFacts(NgageKeyDoubt.Unread, 0, 0);
        for (var at = 0; at < origins.Count; at++)
        {
            var origin = origins[at];
            if (!libraries.TryGetValue(origin.Library, out var library))
            {
                library = PsxLibraryIndex.TryOpen(origin.Library);
                libraries[origin.Library] = library;
            }

            var facts = library?.TryReadTexels(origin.Checksum) is { } texels &&
                        (texels.Width, texels.Height) == size
                ? Classify(texels.Clut, texels.Used)
                : new NgageClutKeyFacts(NgageKeyDoubt.Unread, 0, 0);
            worst = at == 0 || facts.Doubt > worst.Doubt ? facts : worst;
        }

        return worst;
    }
}

/// <summary>
///     The texture records of one PSX library, walked once as the decoder walks them, so a texture's CLUT and texel
///     indices can be read by checksum.
/// </summary>
internal sealed class PsxLibraryIndex
{
    private readonly byte[] _bytes;
    private readonly uint[] _names;
    private readonly List<PsxPalette> _cluts4;
    private readonly List<PsxPalette> _cluts8;
    private readonly List<PsxTextureHeader> _records;

    private PsxLibraryIndex(byte[] bytes, uint[] names, List<PsxPalette> cluts4, List<PsxPalette> cluts8,
        List<PsxTextureHeader> records)
    {
        _bytes = bytes;
        _names = names;
        _cluts4 = cluts4;
        _cluts8 = cluts8;
        _records = records;
    }

    /// <summary>Walks a library's records, stopping where the decoder would stop (a corrupt or truncated record).</summary>
    /// <param name="bytes">The library.</param>
    /// <returns>The index, or null when the library's head cannot be read.</returns>
    internal static PsxLibraryIndex? TryOpen(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        try
        {
            using var reader = new BinaryReader(new MemoryStream(bytes, false));
            if (!PsxLibrary.IsValidMagic(reader.ReadBytes(4)))
            {
                return null;
            }

            PsxLibrary.SkipModelData(reader);
            var names = PsxLibrary.ReadTextureInfo(reader);
            var cluts4 = PsxLibrary.ReadPalettes(reader, 16);
            var cluts8 = PsxLibrary.ReadPalettes(reader, 256);
            var count = reader.ReadUInt32();
            if (count == 0xFFFFFFFF || count > int.MaxValue)
            {
                // The detail and cube-map tables of later libraries never hold a PS1 CLUT page.
                return null;
            }

            reader.BaseStream.Seek(4L * count, SeekOrigin.Current);
            var records = new List<PsxTextureHeader>();
            for (var index = 0; index < count; index++)
            {
                if (bytes.Length - reader.BaseStream.Position < 20)
                {
                    // A header past the end stops the decoder's walk too.
                    break;
                }

                var header = PsxLibrary.GetTextureHeader(reader);
                if (header.PalSize == 65536 &&
                    (!PvrTextureDecoder.IsSupportedFormat((int)(header.PixelFormat & 0xFF00)) ||
                     header.TextureOffset + header.Size > bytes.Length))
                {
                    break;
                }

                records.Add(header);
                if (Payload(header, index == count - 1, bytes.Length) is not { } payload)
                {
                    break;
                }

                reader.BaseStream.Seek(header.TextureOffset + payload, SeekOrigin.Begin);
            }

            return new PsxLibraryIndex(bytes, names, cluts4, cluts8, records);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or
                                       OverflowException)
        {
            return null;
        }
    }

    /// <summary>Reads the CLUT and the entries used by the first record named by a checksum.</summary>
    /// <param name="checksum">The texture's name checksum.</param>
    /// <returns>The CLUT as stored, one flag per entry, and the record's size; null when it is not a CLUT page.</returns>
    internal (ushort[] Clut, bool[] Used, int Width, int Height)? TryReadTexels(uint checksum)
    {
        foreach (var header in _records)
        {
            if (header.Index >= (uint)_names.Length || _names[header.Index] != checksum)
            {
                continue;
            }

            var cluts = header.PalSize switch { 16 => _cluts4, 256 => _cluts8, _ => null };
            var clut = cluts?.Find(candidate => candidate.TexId == header.TexId);
            if (clut is null || header.Width <= 0 || header.Height <= 0)
            {
                return null;
            }

            var four = header.PalSize == 16;
            var row = four ? ((header.Width + 3) & ~3) >> 1 : (header.Width + 1) & ~1;
            if (header.TextureOffset + (long)row * header.Height > _bytes.Length)
            {
                return null;
            }

            var texels = _bytes.AsSpan(checked((int)header.TextureOffset), row * header.Height);
            var used = new bool[clut.ColorData.Length];
            for (var y = 0; y < header.Height; y++)
            {
                for (var x = 0; x < header.Width; x++)
                {
                    used[four ? (texels[y * row + (x >> 1)] >> ((x & 1) * 4)) & 0xF : texels[y * row + x]] = true;
                }
            }

            return (clut.ColorData, used, header.Width, header.Height);
        }

        return null;
    }

    /// <summary>A record's payload length as the decoder skips it, or null when it runs past the library.</summary>
    private static long? Payload(PsxTextureHeader header, bool last, long length)
    {
        long payload;
        var padding = 0;
        switch (header.PalSize)
        {
            case 65536:
                payload = header.Size;
                break;
            case 16 or 256:
                long row = header.PalSize == 16 ? ((header.Width + 0x3L) & ~0x3L) >> 1 : (header.Width + 0x1L) & ~0x1L;
                padding = header.Height % 2 != 0 && row % 4 != 0 ? 2 : 0;
                payload = row * header.Height + padding;
                break;
            default:
                return 0;
        }

        var available = header.TextureOffset >= 0 && header.TextureOffset <= length ? length - header.TextureOffset : 0;
        if (last && padding != 0 && available == payload - padding)
        {
            payload = available;
        }

        return header.TextureOffset < 0 || header.TextureOffset > length || payload > available ? null : payload;
    }
}

/// <summary>The colour-key census of an N-Gage level's opaque textured faces (<see cref="NgageClutKeys" />).</summary>
/// <param name="RepeatedKeyPalettes">Bound CLUTs with more than one key entry.</param>
/// <param name="BlackPalettes">Bound CLUTs with a black entry.</param>
/// <param name="LaterKeyFaces">Faces left out because their texture uses a key entry after the first.</param>
/// <param name="BlackAheadFaces">Faces left out because a black entry comes before the key their texture relies on.</param>
/// <param name="MarkedKeyFaces">Faces left out because their CLUT's first key entry carries bit 15.</param>
/// <param name="UnreadFaces">Faces left out because their texture's CLUT and texels could not be read again.</param>
internal readonly record struct NgageKeyCounts(int RepeatedKeyPalettes, int BlackPalettes, int LaterKeyFaces,
    int BlackAheadFaces, int MarkedKeyFaces, int UnreadFaces);

/// <summary>Counts the colour-key census while a level's records are built.</summary>
internal sealed class NgageKeyCensus
{
    private int _repeatedKeyPalettes;
    private int _blackPalettes;
    private int _laterKeyFaces;
    private int _blackAheadFaces;
    private int _markedKeyFaces;
    private int _unreadFaces;

    /// <summary>The census so far.</summary>
    internal NgageKeyCounts Counts => new(_repeatedKeyPalettes, _blackPalettes, _laterKeyFaces, _blackAheadFaces,
        _markedKeyFaces, _unreadFaces);

    /// <summary>Counts a bound texture's CLUT, once per texture.</summary>
    /// <param name="facts">The texture's verdict and entry counts.</param>
    internal void Texture(NgageClutKeyFacts facts)
    {
        _repeatedKeyPalettes += facts.KeyEntries > 1 ? 1 : 0;
        _blackPalettes += facts.BlackEntries > 0 ? 1 : 0;
    }

    /// <summary>Counts faces left out for a doubt.</summary>
    /// <param name="doubt">Why.</param>
    /// <param name="faces">How many.</param>
    internal void LeaveOut(NgageKeyDoubt doubt, int faces)
    {
        switch (doubt)
        {
            case NgageKeyDoubt.LaterKey:
                _laterKeyFaces += faces;
                break;
            case NgageKeyDoubt.BlackAhead:
                _blackAheadFaces += faces;
                break;
            case NgageKeyDoubt.MarkedKey:
                _markedKeyFaces += faces;
                break;
            case NgageKeyDoubt.Unread:
                _unreadFaces += faces;
                break;
        }
    }
}
