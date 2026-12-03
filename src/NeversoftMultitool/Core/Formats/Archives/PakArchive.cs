using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Extracts files from Neversoft PAK archives used in THAW and related PS2-era titles.
///     Format: variable-size entry table terminated by QbKey("last") = 0xB524565F sentinel.
///     Entry sizes: 32 bytes (compact, no filename) or 192 bytes (full, with 160-byte filename field).
///     The 0x20 flag bit selects the full-entry layout. Lower flag bits are additive archive-family markers.
///     A single .pak file may contain multiple concatenated sub-PAKs, each with its own entry table.
///     File types identified by QbKey hash of extension (e.g. QbKey(".ska") = 0x745DCD45).
///     Reference: Nanook/Queen-Bee PakHeaderItem.cs + PakEditor.cs (GitHub).
///     Entry data offsets are RELATIVE TO THE ENTRY'S OWN HEADER POSITION, not absolute
///     (Queen-Bee: HeaderStart + FileOffset). When the resolved position exceeds the .pak
///     file size, the data lives in the companion .pab file at (resolved − pak length).
///     Verified 2026-07-09 with payload signature checks: THAW PS2 12,120 and THAW PC
///     12,756 hits — zero mismatches under this rule, versus wholesale failures when
///     offsets are read as absolute (e.g. qb.pak.ps2: 266/266 relative vs 2/266 absolute).
///     THAW GameCube ships the same format big-endian as .apk.ngc / .pak.ngc (detected by
///     sentinel byte order). GC entries use flag 0x80000000 to mark data resident in the
///     archive itself (header-relative offsets like LE); entries WITHOUT it live in the
///     companion .mpk.ngc at RAW stored offsets (the first companion entry stores 0).
///     Self-contained archives pair with a 32-byte 0xAB/0xCD-fill .mpk.ngc placeholder stub.
///     Xbox 360 (.pak.xen/.pab.xen, measured 2026-08-25 on THAW/Project 8/Proving Ground
///     X360) ships the same big-endian tables WHOLE-FILE COMPRESSED: THAW wraps both files
///     in a headerless Okumura LZSS stream (the PRE v3 codec without its 0xABCD0003
///     header) while Project 8 and Proving Ground wrap them in a headerless raw DEFLATE
///     stream. Entry offsets are decompressed-space and keep the LE semantics
///     (header-relative with the pab-overrun fallback — the GC 0x80000000 residency flag
///     is never used). Proving Ground additionally replaced the table terminator with
///     QbKey(".last") = 0x2CB3EF3B (the Guitar Hero-era sentinel). THAW X360 entries put
///     the lowercased-full-path QbKey at +0x0C like GC; Project 8 / Proving Ground
///     populate +0x10/+0x14 like LE.
/// </summary>
public static class PakArchive
{
    /// <summary>QbKey("last") — sentinel marking end of entry table.</summary>
    private const uint LastSentinel = 0xB524565F;

    /// <summary>
    ///     QbKey(".last") — the Proving Ground X360 / Guitar Hero-era table terminator.
    /// </summary>
    private const uint DotLastSentinel = 0x2CB3EF3B;

    /// <summary>Compact entry size (no filename): 8 × u32 = 32 bytes.</summary>
    private const int CompactEntrySize = 0x20;

    /// <summary>Full entry size (with filename): 32 + 160 = 192 bytes.</summary>
    private const int FullEntrySize = 0xC0;

    /// <summary>Flag bit indicating the entry has an embedded filename.</summary>
    private const uint HasFilenameFlag = 0x20;

    /// <summary>Known additive family flag bits that still use the standard entry layout.</summary>
    private const uint SupportedVariantFlags = 0x13;

    /// <summary>GC flag bit: entry data lives in the archive itself, not the companion.</summary>
    private const uint DataInPakFlag = 0x80000000;

    /// <summary>Known file type QbKey hashes → extension strings.</summary>
    private static readonly Dictionary<uint, string> KnownTypes = new()
    {
        [0x745DCD45] = ".ska", // QbKey(".ska")
        [0x5D796624] = ".sqb", // QbKey(".sqb")
        [0xA7F505C4] = ".qb", // QbKey(".qb")
        [0x9BCC234D] = ".mdl", // QbKey(".mdl")
        [0x64112E85] = ".skin", // QbKey(".skin")
        [0x8BFA5E8E] = ".tex", // QbKey(".tex")
        [0xDAD5E950] = ".img", // QbKey(".img")
        [0x72A6D78C] = ".col", // QbKey(".col")
        [0x365318B2] = ".scripts", // QbKey(".scripts")
        [0x559566CC] = ".dbg", // QbKey(".dbg")
        [0x7330095C] = ".ske", // QbKey(".ske")
        [0x1F3E0235] = ".anm", // QbKey(".anm")
        [0x9B22CA94] = ".cam", // QbKey(".cam")
        [0x98F2AA1D] = ".ped", // QbKey(".ped")
        [0x2C3B5ADC] = ".scn", // QbKey(".scn")
        [0x6C217288] = ".pak", // QbKey(".pak")
        [0x2B0A3095] = ".stex", // QbKey(".stex")
        [0x2F1A6A09] = ".shd", // QbKey(".shd")
        [0x7EA7357B] = ".mdl", // THAW shell/Create-A-Park geometry chunk
        // Resolved 2026-07-10 (QbKey-bruted, cross-checked against Queen-Bee
        // PakHeaderItem.cs known-extension list):
        [0xA7DEA591] = ".pfx", // THAW node-name prefix index
        [0xFF2D0E91] = ".gap", // gap definitions
        [0x199F902B] = ".nav", // navigation data
        [0x91E1028D] = ".rnb", // QbKey(".rnb")
        [0x33180544] = ".rnb_lvl", // QbKey(".rnb_lvl")
        [0x4A2E1FA0] = ".rnb_mdl", // QbKey(".rnb_mdl")
        [0x7E1ABC70] = ".fnt", // fonts
        [0x9DE9087F] = ".fam", // appearance config (text)
        [0x689028A5] = ".pimg", // QbKey(".pimg")
        [0x6290993B] = ".mcol", // movable collision
        [0x8A20E0F8] = ".hkc", // QbKey(".hkc")
        [0xB065C9A2] = ".imv", // QbKey(".imv")
        [0x66AEDA37] = ".mdv", // QbKey(".mdv")
        [0x4BC1E85E] = ".mqb", // QbKey(".mqb")
        [0x49875607] = ".nqb", // QbKey(".nqb")
        [0xB0A32C18] = ".oba", // QbKey(".oba")
        [0xDBD7EFC9] = ".perf", // QbKey(".perf")
        [0x02200857] = ".pimv", // QbKey(".pimv")
        [0xE20F226C] = ".png", // QbKey(".png")
        [0x6613EACD] = ".rag", // ragdoll
        [0x7BA4FAA9] = ".raw", // QbKey(".raw")
        [0x4995F5EF] = ".rgn", // QbKey(".rgn")
        [0x3F57C28A] = ".scv", // QbKey(".scv")
        [0x777DB6D3] = ".skiv", // QbKey(".skiv")
        [0x43904241] = ".table", // QbKey(".table")
        [0xEA151F1C] = ".tvx", // QbKey(".tvx")
        [0x1CD4C0A7] = ".vtex", // QbKey(".vtex")
        [0x692F8667] = ".vstex", // QbKey(".vstex")
        [0x4DFB7779] = ".vimg", // QbKey(".vimg")
        [0x26349877] = ".vskin", // QbKey(".vskin")
        [0x0CE2BD64] = ".vmdl", // QbKey(".vmdl")
        [0x3C828389] = ".vgeom", // QbKey(".vgeom")
        [0xE9342259] = ".vfnt", // QbKey(".vfnt")
        [0x9A16AE4F] = ".mhkc", // QbKey(".mhkc")
        [0x0A6808D4] = ".wav", // QbKey(".wav")
        [0xFDC939B7] = ".fnc", // QbKey(".fnc")
        [0x9014DD5C] = ".fnv", // QbKey(".fnv")
        [0x4AE71C19] = ".clt", // QbKey(".clt")
        [0x94F3F11B] = ".jam", // QbKey(".jam")
        [0xA9D5BC8F] = ".note", // QbKey(".note")
        [0xCD452536] = ".qs", // QbKey(".qs")
        [0xBBB0E344] = ".trkobj", // QbKey(".trkobj")
        [0x50E3F99F] = ".xml", // QbKey(".xml")
        // QbKey("unknown") — the pak builder's fallback for unclassified files.
        // In THAW PC these are plain RIFF/WAVE zone-ambience sounds; extraction
        // sniffs RIFF payloads and names them .wav.
        [0x52D95838] = ".unknown"
    };

    /// <summary>Reads one table word from the same bounded raw or decoded view.</summary>
    private static uint ReadU32(PakArchiveData data, long offset, bool bigEndian)
    {
        var bytes = data.ReadSpan(offset, sizeof(uint));
        return bigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(bytes)
            : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    private static bool IsSentinel(uint value)
    {
        return value is LastSentinel or DotLastSentinel;
    }

    /// <summary>
    ///     The big-endian platform suffix implied by a source path/entry name:
    ///     ".xen" (X360) or ".ps3", else null for the GameCube default.
    /// </summary>
    private static string? GetBeSourceSuffix(string? pathOrName)
    {
        if (pathOrName == null)
        {
            return null;
        }

        if (pathOrName.EndsWith(".xen", StringComparison.OrdinalIgnoreCase))
        {
            return ".xen";
        }

        if (pathOrName.EndsWith(".ps3", StringComparison.OrdinalIgnoreCase))
        {
            return ".ps3";
        }

        return null;
    }

    /// <summary>
    ///     Undoes the X360 whole-file compression wrapper. Raw tables win first so
    ///     every existing platform is byte-identical in behavior; then a headerless
    ///     raw-deflate inflate (Project 8 / Proving Ground) and a headerless Okumura
    ///     LZSS decode (THAW X360) are each accepted only when the decoded bytes
    ///     validate as a PAK table — decode-then-validate keeps this fail-closed for
    ///     the raw-data pak families that share the extension.
    /// </summary>
    internal static (byte[] Data, PakWrapperCodec Codec) DecodeWrapper(byte[] raw, string? originalName = null)
    {
        if (IsPakTable(raw, originalName))
        {
            return (raw, PakWrapperCodec.None);
        }

        if (TryInflate(raw, out var inflated) && IsPakTable(inflated, originalName))
        {
            return (inflated, PakWrapperCodec.Deflate);
        }

        var lzss = LzssDecoder.DecodeToEnd(raw);
        if (IsPakTable(lzss, originalName))
        {
            return (lzss, PakWrapperCodec.Lzss);
        }

        return (raw, PakWrapperCodec.None);
    }

    /// <summary>Decodes a wrapper from its retained cursor after the caller's unchanged raw-table probe fails.</summary>
    /// <param name="source">Readable, seekable original input, borrowed unchanged and left open.</param>
    /// <param name="originalName">The original path or member name supplying platform-specific entry flags.</param>
    /// <returns>Decoded coordinates and codec, or the original buffered bytes when neither wrapper produces a table.</returns>
    /// <exception cref="ArgumentNullException">The input stream is null.</exception>
    /// <exception cref="ArgumentException">The input cannot read and seek.</exception>
    /// <exception cref="IOException">Reading the original input fails.</exception>
    /// <remarks>
    ///     Successful Deflate decoding does not retain a complete encoded-input copy. The existing LZSS fallback
    ///     still requires complete encoded and decoded buffers. Both codecs retain decoded coordinate arrays.
    /// </remarks>
    internal static (byte[] Data, PakWrapperCodec Codec) DecodeWrapper(Stream source, string? originalName = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("PAK input must be readable and seekable.", nameof(source));
        }
        source.Position = 0;
        if (TryInflate(source, out var inflated) && IsPakTable(inflated, originalName))
        {
            return (inflated, PakWrapperCodec.Deflate);
        }
        return DecodeLzssOrRaw(source, originalName);
    }

    /// <summary>Runs the existing whole-file LZSS fallback after a caller has already rejected Deflate.</summary>
    /// <param name="source">The borrowed readable, seekable original input, rewound before buffering.</param>
    /// <param name="originalName">The original path or member name supplying platform-specific entry flags.</param>
    /// <returns>The LZSS coordinates only when they validate as a PAK table; otherwise the original bytes.</returns>
    /// <exception cref="IOException">Reading the complete original input fails.</exception>
    /// <remarks>This helper deliberately performs no second Deflate attempt and retains the existing LZSS array policy.</remarks>
    internal static (byte[] Data, PakWrapperCodec Codec) DecodeLzssOrRaw(Stream source, string? originalName = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("PAK input must be readable and seekable.", nameof(source));
        }
        source.Position = 0;
        var raw = SourceFileRead.ReadToEndBytes(source, Array.MaxLength, CancellationToken.None);
        var lzss = LzssDecoder.DecodeToEnd(raw);
        return IsPakTable(lzss, originalName) ? (lzss, PakWrapperCodec.Lzss) : (raw, PakWrapperCodec.None);
    }

    /// <summary>Loads wrapped PAK and companion coordinates into independently owned browsing buffers.</summary>
    /// <param name="pakPath">The original primary filename, also used to locate its existing companion.</param>
    /// <param name="data">Decoded primary coordinates on success, or an empty array for ordinary raw or rejected inputs.</param>
    /// <param name="pabData">Decoded companion coordinates when the historical companion-selection policy finds a real payload.</param>
    /// <returns>Whether a supported wrapper produces a valid PAK table; ordinary raw tables remain disk-backed.</returns>
    /// <exception cref="IOException">Opening or reading either original file fails.</exception>
    /// <exception cref="InvalidDataException">A selected companion cannot decode using the primary's wrapper.</exception>
    /// <remarks>
    ///     Deflate consumes original files through bounded reads without retaining encoded copies. LZSS retains
    ///     its existing whole-file fallback. All original encoded bytes, including tolerated unused tails, are
    ///     read before returning; local file handles close while decoded output arrays remain caller-owned.
    /// </remarks>
    public static bool TryLoadCompressedForBrowsing(string pakPath, out byte[] data, out byte[]? pabData)
    {
        byte[] decoded;
        PakWrapperCodec codec;
        using (var source = File.OpenRead(pakPath))
        {
            using var raw = new PakArchiveData(source);
            if (IsPakTable(raw, pakPath))
            {
                using var remainder = new BorrowedReadOnlyRangeStream(source, 0, source.Length);
                remainder.CopyTo(Stream.Null, 64 * 1024);
                data = [];
                pabData = null;
                return false;
            }
            (decoded, codec) = DecodeWrapper(source, pakPath);
        }
        if (codec == PakWrapperCodec.None)
        {
            data = [];
            pabData = null;
            return false;
        }

        data = decoded;
        pabData = null;
        if (FindCompanionData(pakPath) is { } companionPath)
        {
            if (codec == PakWrapperCodec.Deflate)
            {
                using var companion = File.OpenRead(companionPath);
                if (!TryInflate(companion, out pabData))
                {
                    throw new InvalidDataException(
                        "PAK companion .pab did not inflate with the archive's deflate wrapper.");
                }
            }
            else
            {
                pabData = DecodeCompanion(File.ReadAllBytes(companionPath), codec);
            }
        }
        return true;
    }

    /// <summary>Re-applies the pak's wrapper codec to its companion .pab bytes.</summary>
    internal static byte[] DecodeCompanion(byte[] rawPab, PakWrapperCodec codec)
    {
        switch (codec)
        {
            case PakWrapperCodec.Deflate:
                if (TryInflate(rawPab, out var inflated))
                {
                    return inflated;
                }

                throw new InvalidDataException(
                    "PAK companion .pab did not inflate with the archive's deflate wrapper.");
            case PakWrapperCodec.Lzss:
                return LzssDecoder.DecodeToEnd(rawPab);
            default:
                return rawPab;
        }
    }

    /// <summary>Inflates a borrowed wrapper through Shared's bounded reads without retaining its complete encoded bytes.</summary>
    /// <param name="source">Readable, seekable original input positioned at the wrapper start; the decoder advances its borrowed cursor.</param>
    /// <param name="inflated">An owned nonempty decoded array on success, or an empty array after a rejected wrapper.</param>
    /// <returns>Whether Deflate produces a nonempty payload within the managed array limit.</returns>
    /// <exception cref="ArgumentNullException">The input stream is null.</exception>
    /// <exception cref="ArgumentException">The input cannot read and seek.</exception>
    /// <exception cref="IOException">Reading the original stream fails.</exception>
    /// <remarks>
    ///     Invalid or unsupported Deflate retains the existing false verdict. Every remaining encoded byte is read
    ///     through a bounded borrowed range before returning either verdict; unused compressed tails remain permitted,
    ///     but original-source I/O errors propagate. Tail reads restore the decoder's final physical source position.
    /// </remarks>
    internal static bool TryInflate(Stream source, out byte[] inflated)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("PAK input must be readable and seekable.", nameof(source));
        }
        try
        {
            using var deflate = new DeflateStream(source, CompressionMode.Decompress, leaveOpen: true);
            inflated = SourceFileRead.ReadToEndBytes(deflate, Array.MaxLength, CancellationToken.None);
        }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException)
        {
            inflated = [];
        }
        var position = source.Position;
        using var remainder = new BorrowedReadOnlyRangeStream(source, position, source.Length - position);
        remainder.CopyTo(Stream.Null, 64 * 1024);
        return inflated.Length > 0;
    }

    private static bool TryInflate(byte[] raw, out byte[] inflated)
    {
        try
        {
            using var input = new MemoryStream(raw, false);
            using var deflate = new DeflateStream(
                input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            deflate.CopyTo(output);
            inflated = output.ToArray();
            return inflated.Length > 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            inflated = [];
            return false;
        }
    }

    /// <summary>
    ///     Returns true if the file is a PAK archive (contains at least one QbKey("last") sentinel
    ///     preceded by a valid entry). Detects both little-endian (PS2) and big-endian (GC) layouts.
    /// </summary>
    public static bool IsPakArchive(string filePath)
    {
        try
        {
            using var source = File.OpenRead(filePath);
            using var prepared = Prepare(source, filePath);
            return IsPakArchive(prepared);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    ///     In-memory variant of <see cref="IsPakArchive(string)" />. Accepts raw
    ///     tables and X360 compression-wrapped archives (whose table only exists
    ///     after undoing the whole-file wrapper).
    /// </summary>
    public static bool IsPakArchive(byte[] data) => IsPakArchive(data, null);

    internal static bool IsPakArchive(byte[] data, string? originalName)
    {
        if (IsPakTable(data, originalName))
        {
            return true;
        }

        var (_, codec) = DecodeWrapper(data, originalName);
        return codec != PakWrapperCodec.None;
    }

    /// <summary>Returns the cached primary probe without reopening or decoding the input again.</summary>
    /// <param name="prepared">An initialized primary preparation.</param>
    /// <returns>Whether a raw or decoded table passed the existing archive probe.</returns>
    internal static bool IsPakArchive(PakArchivePreparation prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        return prepared.IsArchive;
    }

    /// <summary>Raw (unwrapped) table check shared by detection and wrapper decode.</summary>
    private static bool IsPakTable(byte[] data, string? originalName)
    {
        using var view = new PakArchiveData(data);
        return IsPakTable(view, originalName);
    }

    /// <summary>Tests raw tables without materializing the borrowed stream.</summary>
    internal static bool IsPakTable(PakArchiveData data, string? originalName = null)
    {
        return NintendoStandalonePakTable.TryFindEnd(data, originalName, out _) ||
               IsPakTable(data, new PakContext(false, null)) ||
               IsPakTable(data, new PakContext(true, GetBeSourceSuffix(originalName)));
    }

    /// <summary>Preserves the probe's four-byte sentinel check and compact-before-full predecessor admission.</summary>
    private static bool IsPakTable(PakArchiveData data, PakContext context)
    {
        if (data.Length < CompactEntrySize)
        {
            return false;
        }

        for (long i = CompactEntrySize; i <= data.Length - 4; i += 4)
        {
            if (!IsSentinel(ReadU32(data, i, context.BigEndian)))
            {
                continue;
            }

            if (LooksLikeEntryAt(data, i - CompactEntrySize, false, i, context))
            {
                return true;
            }

            if (LooksLikeEntryAt(data, i - FullEntrySize, true, i, context))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Reads all file entries from a PAK archive (across all sub-PAKs).
    /// </summary>
    public static List<ArchiveEntry> GetFileList(string pakPath)
    {
        using var source = File.OpenRead(pakPath);
        using var prepared = Prepare(source, pakPath);
        return GetFileList(prepared, FindCompanionData(pakPath) is not null);
    }

    /// <summary>
    ///     In-memory variant. Callers that have PAK bytes without a filesystem path
    ///     pass <paramref name="hasPab" /> = false (no companion PAB detection).
    ///     <paramref name="sourceName" /> carries the original file/entry name so
    ///     .xen archives keep their platform semantics and suffix.
    /// </summary>
    public static List<ArchiveEntry> GetFileList(byte[] data, bool hasPab = false, string? sourceName = null)
    {
        var (decoded, _) = DecodeWrapper(data, sourceName);
        using var view = new PakArchiveData(decoded);
        return GetFileListCore(view, hasPab, sourceName);
    }

    /// <summary>Lists the prepared primary without opening or validating any companion payload.</summary>
    /// <param name="prepared">An initialized view exclusively held by the caller until return.</param>
    /// <param name="hasPab">The captured legacy companion-presence marker, independent of entry residency.</param>
    /// <returns>The original ordered metadata, omitting zero-byte table slots.</returns>
    internal static List<ArchiveEntry> GetFileList(PakArchivePreparation prepared, bool hasPab = false)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        return GetFileListCore(prepared.Data, hasPab, prepared.OriginalPath);
    }

    /// <summary>Lists the explicitly qualified Wii primary whose BE offsets are relative to each entry header.</summary>
    /// <param name="source">Borrowed raw primary stream, retained by the caller through subsequent member reads.</param>
    /// <param name="token">Cancels between physical header records without scanning unrelated payload bytes.</param>
    /// <returns>The original entries in primary-file coordinates, without companion inference.</returns>
    /// <remarks>Downhill Jam's original qb.pak.ngc uses this layout despite omitting the GC in-PAK flag.
    /// This is an explicit source contract, not a fallback for ordinary GC or other Wii archives.</remarks>
    internal static List<ArchiveEntry> GetHeaderRelativeWiiPrimaryFileList(Stream source, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        using var data = new PakArchiveData(source);
        var context = new PakContext(true, null, true);
        var entries = new List<ArchiveEntry>();
        var firstPayload = data.Length;
        long current = 0;
        while (current <= data.Length - CompactEntrySize && current < firstPayload)
        {
            token.ThrowIfCancellationRequested();
            if (IsSentinel(ReadU32(data, current, true)))
            {
                if (firstPayload < current + CompactEntrySize)
                {
                    throw new InvalidDataException("The Wii primary table overlaps its first payload.");
                }
                DisambiguateCollidingNames(entries);
                return entries;
            }
            var hasFilename = HasEmbeddedFilename(ReadU32(data, current + 0x1C, true));
            var entrySize = hasFilename ? FullEntrySize : CompactEntrySize;
            if (current > data.Length - entrySize ||
                !LooksLikeEntryAt(data, current, hasFilename, current + entrySize, context) ||
                TryReadTypedEntry(data, current, current + entrySize, false, context) is not { } parsed)
            {
                throw new InvalidDataException("The Wii primary has an invalid physical table record.");
            }
            var entry = parsed.Typed.Entry;
            if (entry.Offset > data.Length - entry.Size)
            {
                throw new InvalidDataException("The Wii primary has a payload outside its original file.");
            }
            firstPayload = Math.Min(firstPayload, entry.Offset);
            if (entry.Size != 0)
            {
                entries.Add(entry);
            }
            current += parsed.EntrySize;
        }
        throw new InvalidDataException("The Wii primary table has no terminator before its payload.");
    }

    /// <summary>Lists every concatenated table with the existing companion marker and collision naming.</summary>
    private static List<ArchiveEntry> GetFileListCore(PakArchiveData data, bool hasPab, string? sourceName)
    {
        if (!hasPab && NintendoStandalonePakTable.TryFindEnd(data, sourceName, out var tableEnd))
        {
            var standalone = ParseEntries(data, 0, tableEnd, new PakContext(true, null, true));
            DisambiguateCollidingNames(standalone);
            return standalone;
        }
        var entries = new List<ArchiveEntry>();

        var (sentinelPositions, bigEndian) = FindSentinelPositions(data);
        if (sentinelPositions.Count == 0)
        {
            return entries;
        }

        var context = new PakContext(bigEndian, GetBeSourceSuffix(sourceName));
        foreach (var sentinelPos in sentinelPositions)
        {
            var tableEntries = WalkBackward(data, sentinelPos, context);
            foreach (var entry in tableEntries)
            {
                entry.IsCompressed = hasPab;
                entries.Add(entry);
            }
        }

        DisambiguateCollidingNames(entries);
        return entries;
    }

    /// <summary>
    ///     Mission worldzone paks stamp ONE shared name CRC (0x6F980DC3 → "mission")
    ///     on every unnamed entry, so generated names collide and extraction silently
    ///     overwrites siblings (m_zhogaps13_gameplay loses 13 of 22 unnamed entries).
    ///     Colliding (directory, name) groups get their pak offset spliced in before
    ///     the first extension dot — EVERY member, so the result is independent of
    ///     enumeration order and identical across GetFileList/GetTypedEntries. Unique
    ///     names (all zone paks — their unnamed entries are offset-named already)
    ///     are untouched.
    /// </summary>
    private static void DisambiguateCollidingNames(List<ArchiveEntry> entries)
    {
        foreach (var group in entries
                     .GroupBy(static e => $"{e.Directory}/{e.Name}", StringComparer.OrdinalIgnoreCase))
        {
            var members = group.ToList();
            if (members.Count < 2)
            {
                continue;
            }

            var ordinal = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in members)
            {
                var dot = entry.Name.IndexOf('.');
                var stem = dot >= 0 ? entry.Name[..dot] : entry.Name;
                var extension = dot >= 0 ? entry.Name[dot..] : "";
                var candidate = $"{stem}_{entry.Offset:X8}{extension}";
                while (!seen.Add(candidate))
                {
                    candidate = $"{stem}_{entry.Offset:X8}_{ordinal++}{extension}";
                }

                entry.Name = candidate;
            }
        }
    }

    /// <summary>
    ///     Reads all entries with their raw file-type QbKey hash, preserving PAK-entry-table order.
    ///     Callers that need neighbor relationships between entries (e.g. pairing a .91E1028D
    ///     worldzone placement file with the preceding .mdl) should use this method.
    /// </summary>
    public static List<(uint TypeHash, ArchiveEntry Entry)> GetTypedEntries(string pakPath)
    {
        using var source = File.OpenRead(pakPath);
        using var prepared = Prepare(source, pakPath);
        return GetTypedEntries(prepared, FindCompanionData(pakPath) is not null);
    }

    /// <summary>In-memory variant of <see cref="GetTypedEntries(string)" />.</summary>
    public static List<(uint TypeHash, ArchiveEntry Entry)> GetTypedEntries(
        byte[] data, bool hasPab = false, string? sourceName = null)
    {
        var (decoded, _) = DecodeWrapper(data, sourceName);
        using var view = new PakArchiveData(decoded);
        return GetTypedEntriesCore(view, hasPab, sourceName);
    }

    /// <summary>Lists typed metadata in original table order from the same prepared coordinates.</summary>
    /// <param name="prepared">An initialized view exclusively held by the caller until return.</param>
    /// <param name="hasPab">The captured legacy companion-presence marker.</param>
    /// <returns>The ordered type hashes and collision-disambiguated entry descriptors.</returns>
    internal static List<(uint TypeHash, ArchiveEntry Entry)> GetTypedEntries(
        PakArchivePreparation prepared, bool hasPab = false)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        return GetTypedEntriesCore(prepared.Data, hasPab, prepared.OriginalPath);
    }

    /// <summary>Lists typed records in the same table order and applies the same collision names.</summary>
    private static List<(uint TypeHash, ArchiveEntry Entry)> GetTypedEntriesCore(
        PakArchiveData data, bool hasPab, string? sourceName)
    {
        var typedEntries = new List<(uint TypeHash, ArchiveEntry Entry)>();
        if (!hasPab && NintendoStandalonePakTable.TryFindEnd(data, sourceName, out var tableEnd))
        {
            ParseTypedEntries(data, 0, tableEnd, false, new PakContext(true, null, true), typedEntries);
        }
        else
        {
            var (sentinelPositions, bigEndian) = FindSentinelPositions(data);
            var context = new PakContext(bigEndian, GetBeSourceSuffix(sourceName));
            foreach (var sentinelPos in sentinelPositions)
            {
                var tableStart = FindTableStart(data, sentinelPos, context);
                ParseTypedEntries(data, tableStart, sentinelPos, hasPab, context, typedEntries);
            }
        }

        // Same collision rule as GetFileList so both enumerations agree on names.
        DisambiguateCollidingNames(typedEntries.Select(static t => t.Entry).ToList());
        return typedEntries;
    }

    /// <summary>Walks table slots in order, omitting zero-byte placeholders without ending the table.</summary>
    private static void ParseTypedEntries(
        PakArchiveData data, long tableStart, long sentinelPos, bool hasPab, PakContext context,
        List<(uint TypeHash, ArchiveEntry Entry)> output)
    {
        var current = tableStart;
        while (current < sentinelPos && current <= data.Length - CompactEntrySize)
        {
            var parsed = TryReadTypedEntry(data, current, sentinelPos, hasPab, context);
            if (parsed is null)
            {
                break;
            }

            // A handful of shipped tables contain a legitimate zero-byte
            // placeholder between ordinary entries (Project 8 PS3 cas_fem is
            // one). It occupies a table slot but has no extractable payload.
            // Keep walking without exposing an unusable ArchiveEntry.
            if (parsed.Value.Typed.Entry.Size != 0)
            {
                output.Add(parsed.Value.Typed);
            }

            current += parsed.Value.EntrySize;
        }
    }

    /// <summary>Reads a single compact or full record using the source platform offset and checksum rules.</summary>
    private static ((uint TypeHash, ArchiveEntry Entry) Typed, int EntrySize)? TryReadTypedEntry(
        PakArchiveData data, long current, long sentinelPos, bool hasPab, PakContext context)
    {
        var bigEndian = context.BigEndian;
        var fileType = ReadU32(data, current, bigEndian);
        if (IsSentinel(fileType))
        {
            return null;
        }

        var flags = ReadU32(data, current + 0x1C, bigEndian);
        if (!IsValidPakFlags(flags, context))
        {
            return null;
        }

        var offset = ReadU32(data, current + 0x04, bigEndian);
        var length = ReadU32(data, current + 0x08, bigEndian);
        var inCompanion = IsCompanionResident(flags, context);
        var resolved = inCompanion ? offset : current + offset;
        if (!inCompanion && resolved <= sentinelPos)
        {
            return null;
        }

        var hasFilename = HasEmbeddedFilename(flags);
        var entrySize = hasFilename ? FullEntrySize : CompactEntrySize;
        var nameOnlyCrc = ReadNameCrc(data, current, context);

        var (name, directory) = hasFilename && current <= data.Length - FullEntrySize
            ? ParseFilename(data, current + CompactEntrySize)
            : GenerateName(fileType, nameOnlyCrc, (uint)resolved, context);

        var entry = new ArchiveEntry
        {
            Name = name,
            Directory = directory,
            Size = length,
            Offset = resolved,
            Crc = nameOnlyCrc,
            PakTypeHash = fileType,
            PakAssetChecksum = ReadU32(data, current + 0x0C, bigEndian),
            PakFullNameChecksum = ReadU32(data, current + 0x10, bigEndian),
            PakNameChecksum = ReadU32(data, current + 0x14, bigEndian),
            PakParentChecksum = ReadU32(data, current + 0x18, bigEndian),
            PakFlags = flags,
            IsCompressed = hasPab,
            InCompanion = inCompanion
        };

        return ((fileType, entry), entrySize);
    }

    /// <summary>Creates an initialized primary-only view without taking ownership of the borrowed source.</summary>
    /// <param name="source">The caller-owned readable, seekable primary, exclusively accessed until return.</param>
    /// <param name="originalPath">The original path used only for platform and output naming semantics.</param>
    /// <returns>An initialized holder that the caller must dispose before releasing its original inputs.</returns>
    /// <remarks>Retained owners should capture a new holder before calling Initialize instead.</remarks>
    internal static PakArchivePreparation Prepare(Stream source, string originalPath)
    {
        var prepared = new PakArchivePreparation(source, originalPath);
        try
        {
            prepared.Initialize();
            return prepared;
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [prepared], "PakArchive.Preparation");
            throw;
        }
    }

    /// <summary>Lists and extracts through one primary handle, opening the companion only for a nonempty listing.</summary>
    /// <param name="pakPath">The physical primary archive and original output naming path.</param>
    /// <param name="outputDir">The caller-selected destination root.</param>
    /// <param name="onFileExtracted">Receives the original completed-entry counts after publication.</param>
    /// <param name="token">Cancels admission, preflight and entry boundaries, preserving complete admitted entries.</param>
    public static void ExtractFiles(string pakPath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var source = File.OpenRead(pakPath);
        using var prepared = Prepare(source, pakPath);
        var companionPath = FindCompanionData(pakPath);
        var entries = GetFileList(prepared, companionPath is not null);
        if (entries.Count == 0)
        {
            return;
        }
        using var companion = companionPath is null ? null : File.OpenRead(companionPath);
        ExtractEntries(prepared, companion, entries, outputDir, onFileExtracted, token);
    }

    /// <summary>Extracts the same prepared inputs through bounded staged ranges without reopening naming paths.</summary>
    /// <param name="prepared">The exclusively held primary preparation; it remains alive through every callback.</param>
    /// <param name="companion">The exact separately owned companion, or null; whole-file decoding is cached lazily.</param>
    /// <param name="outputDir">The destination root checked for every entry before publication begins.</param>
    /// <param name="onFileExtracted">Receives historical completed-entry counts, excluding zero-byte table slots.</param>
    /// <param name="token">Cancels between entries; cancellation in the final callback still completes successfully.</param>
    /// <remarks>Raw reads, Deflate snapshots and all entry copies are bounded. LZSS retains its complete-file array fallback.</remarks>
    internal static void ExtractFiles(PakArchivePreparation prepared, Stream? companion, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        token.ThrowIfCancellationRequested();
        var entries = GetFileList(prepared, companion is not null);
        if (entries.Count == 0)
        {
            return;
        }
        ExtractEntries(prepared, companion, entries, outputDir, onFileExtracted, token);
    }

    /// <summary>Preflights the complete list, then stages each admitted payload with original order and names.</summary>
    /// <param name="prepared">The initialized, exclusively held primary coordinates.</param>
    /// <param name="companion">The separately retained optional companion cursor.</param>
    /// <param name="entries">The nonempty original ordered listing.</param>
    /// <param name="outputDir">The caller-selected destination root.</param>
    /// <param name="onFileExtracted">The callback after each successfully published entry.</param>
    /// <param name="token">Cancellation for preflight and entry admission only.</param>
    private static void ExtractEntries(PakArchivePreparation prepared, Stream? companion,
        List<ArchiveEntry> entries, string outputDir, Action<int, int>? onFileExtracted, CancellationToken token)
    {
        var archiveName = Path.GetFileNameWithoutExtension(prepared.OriginalPath);
        var pakData = prepared.Data;
        var pabData = prepared.GetCompanion(companion, token);
        var outputRoot = Path.GetFullPath(outputDir);
        var extractionRoot = ArchiveExtractionPath.GetContainedPath(
            outputRoot, archiveName, "PAK extraction directory");
        var exportPaths = new string[entries.Count];
        var entrySources = new PakArchiveData[entries.Count];
        var entryPositions = new long[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[i];
            if (entry.Size <= 0)
            {
                throw new InvalidDataException($"PAK entry '{entry.FullName}' has invalid size {entry.Size}.");
            }
            if (!TryResolveEntryData(entry, pakData, pabData, out var sourceData, out var position))
            {
                throw new InvalidDataException(
                    $"PAK entry '{entry.FullName}' data range starting at {entry.Offset} with length {entry.Size} " +
                    "is unavailable or outside the PAK/companion data.");
            }
            exportPaths[i] = ArchiveExtractionPath.GetContainedPath(
                extractionRoot, entry.FullName, "PAK entry");
            entrySources[i] = sourceData;
            entryPositions[i] = position;
        }

        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[i];
            var sourceData = entrySources[i];
            var position = entryPositions[i];
            var exportPath = GetExportPath(entry, sourceData, position, exportPaths[i]);
            using var payload = new BorrowedReadOnlyRangeStream(sourceData.GetPayloadStream(), position, entry.Size);
            // Finish an admitted entry even if cancellation arrives during its copy or final callback.
            StagedStreamExport.WriteAsync(payload, exportPath, entry.Size, overwrite: true,
                cancellationToken: CancellationToken.None).GetAwaiter().GetResult();
            onFileExtracted?.Invoke(i + 1, entries.Count);
        }
    }

    /// <summary>Retains the exact unknown-type RIFF/WAVE naming rule using only the first twelve payload bytes.</summary>
    /// <param name="entry">The original entry descriptor.</param>
    /// <param name="source">The resolved raw or decoded payload coordinates.</param>
    /// <param name="position">The resolved payload start within that source.</param>
    /// <param name="exportPath">The already contained, collision-disambiguated output path.</param>
    /// <returns>The existing path, or its WAV extension for an eligible RIFF/WAVE payload.</returns>
    private static string GetExportPath(ArchiveEntry entry, PakArchiveData source, long position, string exportPath)
    {
        if (entry.FullName.EndsWith(".unknown", StringComparison.OrdinalIgnoreCase) && entry.Size >= 12)
        {
            var header = source.ReadSpan(position, 12);
            if (header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WAVE"u8))
            {
                return Path.ChangeExtension(exportPath, ".wav");
            }
        }
        return exportPath;
    }

    /// <summary>Resolves explicit GC residency or the original whole-range-invalid PAB subtraction fallback.</summary>
    internal static bool TryResolveEntryData(
        ArchiveEntry entry, PakArchiveData pakData, PakArchiveData? pabData, out PakArchiveData sourceData,
        out long position)
    {
        sourceData = pakData;
        position = entry.Offset;
        if (entry.InCompanion)
        {
            if (pabData == null)
            {
                return false;
            }
            sourceData = pabData;
        }
        else if (!IsRangeWithin(position, entry.Size, pakData.Length) && pabData != null)
        {
            sourceData = pabData;
            position -= pakData.Length;
        }
        return IsRangeWithin(position, entry.Size, sourceData.Length);
    }

    private static bool IsRangeWithin(long position, long size, long length)
    {
        return position >= 0 && size >= 0 && position <= length && size <= length - position;
    }

    /// <summary>
    ///     Gets the companion data file path for a PAK file.
    ///     .pak.ps2 → .pab.ps2, .pak.xen → .pab.xen, .PAK.PS3 → .PAB.PS3; GC .apk.ngc → .mpk.ngc.
    /// </summary>
    public static string GetPabPath(string pakPath) => GetPabPath(pakPath, preservePakCase: true);

    private static string GetPabPath(string pakPath, bool preservePakCase)
    {
        // Handle double extensions like .pak.ps2
        var dir = Path.GetDirectoryName(pakPath) ?? "";
        var name = Path.GetFileName(pakPath);

        var apkIndex = name.IndexOf(".apk", StringComparison.OrdinalIgnoreCase);
        if (apkIndex >= 0)
        {
            return Path.Combine(dir, name[..apkIndex] + ".mpk" + name[(apkIndex + 4)..]);
        }

        // Find ".pak" in the filename (case-insensitive)
        var pakIndex = name.IndexOf(".pak", StringComparison.OrdinalIgnoreCase);
        if (pakIndex < 0)
        {
            return Path.ChangeExtension(pakPath, ".pab");
        }

        var extension = preservePakCase && name.AsSpan(pakIndex, 4).SequenceEqual(".PAK") ? ".PAB" : ".pab";
        var newName = name[..pakIndex] + extension + name[(pakIndex + 4)..];
        return Path.Combine(dir, newName);
    }

    /// <summary>Returns lexical candidates before any physical companion discovery.</summary>
    internal static IEnumerable<string> GetCompanionCandidates(string pakPath)
    {
        var pairedPath = GetPabPath(pakPath);
        yield return pairedPath;
        var legacyPath = GetPabPath(pakPath, preservePakCase: false);
        if (!string.Equals(pairedPath, legacyPath, StringComparison.Ordinal))
        {
            yield return legacyPath;
        }
    }

    /// <summary>Locates the first physical candidate with data beyond a 32-byte companion placeholder.</summary>
    internal static string? FindCompanionData(string pakPath) => GetCompanionCandidates(pakPath).FirstOrDefault(HasCompanionData);

    internal static bool HasCompanionData(string path) => File.Exists(path) && new FileInfo(path).Length > CompactEntrySize;

    /// <summary>Protects the primary and both companion spellings independently of physical discovery.</summary>
    internal static string[] GetProtectedSourcePaths(string pakPath) => [pakPath, .. GetCompanionCandidates(pakPath)];

    /// <summary>
    ///     Finds all positions of the QbKey("last") sentinel in the file data.
    ///     Tries little-endian (PS2/PC) first, then big-endian (GC .apk.ngc/.pak.ngc).
    /// </summary>
    private static (List<long> Positions, bool BigEndian) FindSentinelPositions(PakArchiveData data)
    {
        foreach (var bigEndian in (ReadOnlySpan<bool>)[false, true])
        {
            var positions = new List<long>();
            for (long i = 0; i <= data.Length - CompactEntrySize; i += 4)
            {
                if (IsSentinel(ReadU32(data, i, bigEndian)) && i + CompactEntrySize <= data.Length)
                {
                    positions.Add(i);
                }
            }

            if (positions.Count > 0)
            {
                return (positions, bigEndian);
            }
        }

        return ([], false);
    }

    /// <summary>
    ///     Walks backward from a "last" sentinel to find the entry table start,
    ///     then parses forward to collect all entries.
    ///     Validation stays conservative so raw-data families are not misclassified as archives.
    /// </summary>
    private static List<ArchiveEntry> WalkBackward(PakArchiveData data, long sentinelPos, PakContext context)
    {
        var tableStart = FindTableStart(data, sentinelPos, context);
        return ParseEntries(data, tableStart, sentinelPos, context);
    }

    /// <summary>Backtracks using the original full-record-before-compact precedence.</summary>
    private static long FindTableStart(PakArchiveData data, long sentinelPos, PakContext context)
    {
        var pos = sentinelPos;

        while (pos > 0)
        {
            if (TryStepBack(data, pos, FullEntrySize, true, context, out var newPos) ||
                TryStepBack(data, pos, CompactEntrySize, false, context, out newPos))
            {
                pos = newPos;
                continue;
            }

            break;
        }

        return pos;
    }

    /// <summary>Tests one predecessor without reading beyond the captured coordinate space.</summary>
    private static bool TryStepBack(
        PakArchiveData data, long pos, int entrySize, bool hasFilename, PakContext context, out long newPos)
    {
        newPos = pos;
        if (pos < entrySize)
        {
            return false;
        }

        var candidatePos = pos - entrySize;
        if (!LooksLikeEntryAt(data, candidatePos, hasFilename, pos, context))
        {
            return false;
        }

        newPos = candidatePos;
        return true;
    }

    /// <summary>Parses the existing table grammar and omits zero-byte slots while retaining later records.</summary>
    private static List<ArchiveEntry> ParseEntries(PakArchiveData data, long start, long sentinelPos, PakContext context)
    {
        var entries = new List<ArchiveEntry>();
        var current = start;
        var bigEndian = context.BigEndian;

        while (current < sentinelPos && current <= data.Length - CompactEntrySize)
        {
            var fileType = ReadU32(data, current, bigEndian);
            if (IsSentinel(fileType))
            {
                break;
            }

            var flags = ReadU32(data, current + 0x1C, bigEndian);
            if (!IsValidPakFlags(flags, context))
            {
                break;
            }

            var offset = ReadU32(data, current + 0x04, bigEndian);
            var length = ReadU32(data, current + 0x08, bigEndian);
            var nameOnlyCrc = ReadNameCrc(data, current, context);

            var hasFilename = HasEmbeddedFilename(flags);
            var entrySize = hasFilename ? FullEntrySize : CompactEntrySize;
            var inCompanion = IsCompanionResident(flags, context);
            var resolved = inCompanion ? offset : current + offset;
            if (!inCompanion && resolved <= sentinelPos)
            {
                break;
            }

            // Zero-byte table records are placeholders, not terminators. They
            // still consume their compact/full table slot and later entries are
            // valid. Skip the record itself because it has no file to extract.
            if (length == 0)
            {
                current += entrySize;
                continue;
            }

            var (name, directory) = hasFilename && current <= data.Length - FullEntrySize
                ? ParseFilename(data, current + CompactEntrySize)
                : GenerateName(fileType, nameOnlyCrc, (uint)resolved, context);

            entries.Add(new ArchiveEntry
            {
                Name = name,
                Directory = directory,
                Size = length,
                Offset = resolved,
                Crc = nameOnlyCrc,
                PakTypeHash = fileType,
                PakAssetChecksum = ReadU32(data, current + 0x0C, bigEndian),
                PakFullNameChecksum = ReadU32(data, current + 0x10, bigEndian),
                PakNameChecksum = ReadU32(data, current + 0x14, bigEndian),
                PakParentChecksum = ReadU32(data, current + 0x18, bigEndian),
                PakFlags = flags,
                InCompanion = inCompanion
            });

            current += entrySize;
        }

        return entries;
    }

    /// <summary>Checks the predecessor's flags, name and offset using the source platform.</summary>
    private static bool LooksLikeEntryAt(PakArchiveData data, long pos, bool hasFilename, long nextPos, PakContext context)
    {
        var bigEndian = context.BigEndian;
        if (pos < 0 || pos > data.Length - CompactEntrySize)
        {
            return false;
        }

        var candidateType = ReadU32(data, pos, bigEndian);
        var candidateFlags = ReadU32(data, pos + 0x1C, bigEndian);
        if (candidateType == 0 ||
            IsSentinel(candidateType) ||
            !IsValidPakFlags(candidateFlags, context) ||
            HasEmbeddedFilename(candidateFlags) != hasFilename)
        {
            return false;
        }

        var offset = ReadU32(data, pos + 0x04, bigEndian);

        // Header-relative payloads follow the table. GameCube companion entries
        // use raw .mpk.ngc offsets where zero is valid.
        if (!IsCompanionResident(candidateFlags, context) && pos + offset <= nextPos)
        {
            return false;
        }

        if (hasFilename && !LooksLikeFilename(data, pos + CompactEntrySize))
        {
            return false;
        }

        return true;
    }

    private static bool IsValidPakFlags(uint flags, PakContext context)
    {
        // The Xbox 360 Skate Park PAK puts five compact, header-relative subzone
        // records between the main scene and the prop records. PS3 also uses this
        // bit on full records with embedded names.
        if (flags == 4 && context is { BigEndian: true, BeSourceSuffix: ".xen" })
        {
            return true;
        }
        var familyFlags = SupportedVariantFlags | (context.BeSourceSuffix == ".ps3" || context.HeaderRelativeWiiPrimary ? 4u : 0u);
        return (flags & ~(familyFlags | HasFilenameFlag | DataInPakFlag)) == 0;
    }

    private static bool HasEmbeddedFilename(uint flags)
    {
        return (flags & HasFilenameFlag) != 0;
    }

    /// <summary>
    ///     GC entries without the 0x80000000 flag store their data in the companion
    ///     .mpk.ngc file. Little-endian archives never set the bit and keep the
    ///     legacy overrun-based companion fallback — and so do the big-endian X360
    ///     .pak.xen archives, whose offsets are always header-relative (measured on
    ///     THAW/Project 8/Proving Ground X360: entries resolve past the pak end into
    ///     the decompressed .pab, never as raw companion positions).
    /// </summary>
    private static bool IsCompanionResident(uint flags, PakContext context)
    {
        return context is { BigEndian: true, Xenon: false, HeaderRelativeWiiPrimary: false } && (flags & DataInPakFlag) == 0;
    }

    /// <summary>Validates one bounded 160-byte embedded ASCII filename field.</summary>
    private static bool LooksLikeFilename(PakArchiveData data, long filenameOffset)
    {
        if (filenameOffset < 0 || filenameOffset > data.Length - 160)
        {
            return false;
        }

        var fnBytes = data.ReadSpan(filenameOffset, 160);
        var nullIdx = fnBytes.IndexOf((byte)0);
        if (nullIdx <= 0)
        {
            return false;
        }

        var hasDirectorySeparator = false;
        var hasDot = false;
        for (var i = 0; i < nullIdx; i++)
        {
            var b = fnBytes[i];
            if (b is < 0x20 or > 0x7E)
            {
                return false;
            }

            if (b is (byte)'\\' or (byte)'/')
            {
                hasDirectorySeparator = true;
            }
            else if (b == (byte)'.')
            {
                hasDot = true;
            }
        }

        return hasDirectorySeparator && hasDot;
    }

    /// <summary>Decodes an embedded filename with the original slash normalization and path split.</summary>
    private static (string Name, string Directory) ParseFilename(PakArchiveData data, long filenameOffset)
    {
        var fnBytes = data.ReadSpan(filenameOffset, 160);
        var nullIdx = fnBytes.IndexOf((byte)0);
        var fnLength = nullIdx >= 0 ? nullIdx : 160;
        var fullPath = Encoding.ASCII.GetString(fnBytes[..fnLength]);

        fullPath = fullPath.Replace('\\', '/').TrimStart('/');
        var lastSlash = fullPath.LastIndexOf('/');
        return lastSlash >= 0
            ? (fullPath[(lastSlash + 1)..], fullPath[..lastSlash])
            : (fullPath, "");
    }

    /// <summary>
    ///     Best name key for an entry. PS2 entries carry the short-name CRC at +0x14
    ///     (full-path QbKey at +0x10 as fallback); GC entries put the name QbKey at
    ///     +0x0C. X360 splits by era: THAW X360 keeps the GC position (+0x0C =
    ///     QbKey of the lowercased full path, proven against its embedded-name full
    ///     entries), while Project 8 / Proving Ground leave +0x0C zero and populate
    ///     +0x14/+0x10 like LE — hence the zero-skipping chain for Xenon.
    /// </summary>
    private static uint ReadNameCrc(PakArchiveData data, long entryPos, PakContext context)
    {
        var bigEndian = context.BigEndian;
        if (bigEndian && !context.Xenon)
        {
            return ReadU32(data, entryPos + 0x0C, bigEndian);
        }

        if (bigEndian)
        {
            var gcStyle = ReadU32(data, entryPos + 0x0C, bigEndian);
            if (gcStyle != 0)
            {
                return gcStyle;
            }
        }

        var nameOnlyCrc = ReadU32(data, entryPos + 0x14, bigEndian);
        return nameOnlyCrc != 0 ? nameOnlyCrc : ReadU32(data, entryPos + 0x10, bigEndian);
    }

    private static (string Name, string Directory) GenerateName(
        uint fileType, uint nameCrc, uint offset, PakContext context)
    {
        var extension = KnownTypes.GetValueOrDefault(fileType, $".{fileType:X8}");
        // BE archives name their payloads with the platform suffix (e.g. .qb.ngc,
        // .qb.xen), which also keeps extracted files routing to the big-endian
        // parsers.
        if (context.BigEndian)
        {
            extension += context.BePlatformSuffix;
        }

        var resolved = QbKey.QbKey.TryResolve(nameCrc);
        if (resolved != null)
        {
            return (resolved + extension, "");
        }

        var identifier = nameCrc != 0 ? $"{nameCrc:X8}" : $"{offset:X8}";
        return (identifier + extension, "");
    }

    /// <summary>
    ///     Parsing context beyond byte order. Xenon (.pak.xen) and PS3 (.pak.ps3)
    ///     archives are big-endian but keep the LE companion semantics
    ///     (header-relative offsets with the pab-overrun fallback — measured on all
    ///     three X360 builds and on P8 PS3's self-contained raw tables) rather than
    ///     the GC raw-offset residency flag, and their generated entry names carry
    ///     the matching platform suffix. <see cref="BeSourceSuffix" /> is null for
    ///     the GC default.
    /// </summary>
    private readonly record struct PakContext(bool BigEndian, string? BeSourceSuffix, bool HeaderRelativeWiiPrimary = false)
    {
        public bool Xenon => BeSourceSuffix != null;

        public string BePlatformSuffix => BeSourceSuffix ?? ".ngc";
    }

    /// <summary>Whole-file wrapper codec on X360 archives.</summary>
    internal enum PakWrapperCodec
    {
        None,
        Deflate,
        Lzss
    }
}
