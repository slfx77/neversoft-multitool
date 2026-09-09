using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Source-bound initial-map queries and the verified bank-2 classifier, column
///     test, vertical search and span-anchor contracts. This does not simulate movement,
///     downstream curve math, dynamic map writes or object collision.
///     Evidence: tools/research/gbc/THPS3-COLLISION.md.
/// </summary>
public sealed partial class GbcThps3Collision
{
    // Scope: Initial authored collision-map query, sticky class filtering, direct native column-mask test and
    // larger-class anchor reconstruction; no movement, curve equation, dynamic map or object collision
    // simulation

    public const string QueryCoordinatePolicy =
        "000:347E accepts unsigned 16-bit BC/DE map coordinates and preserves them on return; high-bit coordinates look up zero, others clamp to C9CE/C9D0. The actor's 6619 caller subtracts 64 from world x/y and aligns y down to eight before this query.";

    public const string LookupCapPolicy =
        "C9CE=width*16-1; C9D0=height*16-1-D812. D812 must be supplied explicitly to the Core API and must keep the cap within the authored logical map; wrapped or unbacked lookup extents are rejected.";

    public const string FlagPolicy =
        "D7D0 is compared after &3. D7CC/D7CD/D7CE/D7D1 are sticky per-search state; Classify returns a new value, does not clear flags, and does not perform 6619's separate initial D7CD-to-D7CE latch copy.";

    // Column policy: Direct 002:66C3 callee: OR the two native tile planes and test x&7 from row zero.
    // Diagnostic masks are not universal solidity; the vertical consumer bypasses masks for classes 1/9 and
    // normalizes special classes first.

    public const string AnchorCoordinatePolicy =
        "002:584A takes local BC/DE from 6619's early >=10-hex return, before restoring 64. It aligns local coordinates to eight, reconstructs a span anchor, then adds 64 to both coordinates with 16-bit wrap; no curve or movement equation is implied.";

    private readonly GbcThps3LevelCatalog _catalog;
    private readonly byte[][] _dictionaries;
    private readonly byte[][] _maps;
    private readonly byte[] _masks;

    /// <summary>The sealed catalog can only be created from the exact hash-gated cartridge.</summary>
    public GbcThps3Collision(GbcThps3LevelCatalog catalog, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _maps = new byte[GbcThps3LevelCatalog.LevelCount][];
        _dictionaries = new byte[GbcThps3LevelCatalog.LevelCount][];
        for (var index = 0; index < _maps.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            _maps[index] = catalog.ReadCollisionMap(index);
            _dictionaries[index] = catalog.ReadCollisionDictionary(index);
        }

        _masks = catalog.ReadCollisionMasks();
    }

    public string RomSha256 => _catalog.RomSha256;

    /// <summary>000:347E. Clamp lookup only; returned BC/DE retain the original input bits.</summary>
    public QueryResult Query(int levelIndex, ushort mapX, ushort mapY, ushort heightReductionD812,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if ((uint)levelIndex >= _maps.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(levelIndex));
        }

        var level = _catalog.Levels[levelIndex];
        if (heightReductionD812 >= level.PixelHeight)
        {
            throw new ArgumentOutOfRangeException(nameof(heightReductionD812),
                "D812 would wrap the native lookup cap outside the authored map");
        }

        var maximumX = (ushort)(level.PixelWidth - 1);
        var maximumY = (ushort)(level.PixelHeight - 1 - heightReductionD812);
        var x = (ushort)((mapX & 0x8000) != 0 ? 0 : Math.Min(mapX, maximumX));
        var y = (ushort)((mapY & 0x8000) != 0 ? 0 : Math.Min(mapY, maximumY));
        var cell = (y >> 4) * level.WidthMetatiles + (x >> 4);
        var index = _maps[levelIndex][cell];
        var quadrant = ((x >> 3) & 1) | (((y >> 3) & 1) << 1);
        var wordOffset = index * 8 + quadrant * 2;
        var raw = _dictionaries[levelIndex].AsSpan(wordOffset, 2);
        var word = BinaryPrimitives.ReadUInt16LittleEndian(raw);
        var dictionary = level.CollisionDictionary.Source;
        var address = checked((ushort)(dictionary.Address + wordOffset));
        if (address >= 0x7fff)
        {
            throw new InvalidDataException("Collision word crosses its source bank");
        }

        var source = new GbcThps3LevelCatalog.Source(dictionary.DescriptorOffset, dictionary.Bank,
            address, dictionary.RomOffset + wordOffset, 2, Hash(raw));
        var part = cell >> 12;
        return new QueryResult(levelIndex, level.Name, mapX, mapY, x, y, maximumX, maximumY, heightReductionD812,
            cell, index, quadrant, 6 + part, 0xd000 + (cell & 4095), cell & 4095,
            level.Streams[6 + part], dictionary, source, raw[0], raw[1], word);
    }

    /// <summary>002:6695. Full raw plane byte is compared with D7D0&amp;3; caller coordinates are untouched.</summary>
    public static Classification Classify(ushort rawWord, byte activePlaneD7D0, SearchFlags flags)
    {
        var shape = (byte)rawWord;
        var plane = (byte)(rawWord >> 8);
        ValidateShape(shape);
        if (plane > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(rawWord), "Raw plane is outside the authored 0..3 extent");
        }

        if (plane != (activePlaneD7D0 & 3))
        {
            return new Classification(0, 0x80, rawWord, false, 0x66bb, flags);
        }

        if (shape >= 0x3c)
        {
            return new Classification(0, 0x80, rawWord, true, 0x66c2, flags with { D7CD = (byte)(shape - 0x3b) });
        }

        if (shape >= 0x36)
        {
            return new Classification(1, shape == 0x36 ? (byte)0xc0 : (byte)0x40, rawWord, true, 0x66b9,
                flags with { D7D1 = shape });
        }

        if (shape == 8)
        {
            return new Classification(1, 0xc0, rawWord, true, 0x66b3, flags with { D7CC = 1 });
        }
        // CP8 supplies N/H/C for the ordinary RET NZ; LD does not change flags.
        var cpuFlags = (byte)(0x40 | ((shape & 15) < 8 ? 0x20 : 0) | (shape < 8 ? 0x10 : 0));
        return new Classification(shape, cpuFlags, rawWord, true, 0x66ab, flags);
    }

    /// <summary>002:66C3. At most eight rows are tested; a miss advances y by eight.</summary>
    public ColumnResult TestColumn(byte shape, ushort mapX, ushort mapY, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ValidateShape(shape);
        var bit = (byte)(128 >> (mapX & 7));
        var offset = shape * 16;
        var maskBase = _catalog.CollisionMasks;
        var source = new GbcThps3LevelCatalog.Source(null, maskBase.Bank, (ushort)(maskBase.Address + offset),
            maskBase.RomOffset + offset, 16, Hash(_masks.AsSpan(offset, 16)));
        for (var row = 0; row < 8; row++)
        {
            if (((_masks[offset + row * 2] | _masks[offset + row * 2 + 1]) & bit) == 0)
            {
                continue;
            }

            return new ColumnResult(shape, mapX, mapY, true, row, bit, (byte)(8 - row), bit,
                unchecked((ushort)(mapY + row)), (ushort)(source.Address + (row + 1) * 2), 0x20, source);
        }

        return new ColumnResult(shape, mapX, mapY, false, 8, 0, 0, bit, unchecked((ushort)(mapY + 8)),
            (ushort)(source.Address + 16), 0xc0, source);
    }

    /// <summary>002:584A. Only the six authored larger-class families 10..35 hex are accepted.</summary>
    public static AnchorResult ReconstructAnchor(byte @class, ushort localX, ushort localY)
    {
        if (@class is < 0x10 or > 0x35)
        {
            throw new ArgumentOutOfRangeException(nameof(@class));
        }

        var (first, span, orientation) = @class switch
        {
            <= 0x18 => (0x10, 72, 0),
            <= 0x21 => (0x19, 72, 1),
            <= 0x27 => (0x22, 48, 0),
            <= 0x2d => (0x28, 48, 1),
            <= 0x31 => (0x2e, 32, 0),
            _ => (0x32, 32, 1)
        };
        var segment = @class - first;
        var delta = segment * 8;
        var x = unchecked((ushort)(orientation == 0 ? (localX & 0xfff8) - delta : ((localX & 0xfff8) | 7) + delta));
        var y = unchecked((ushort)((localY & 0xfff8) - (span - 8 - delta)));
        var worldX = unchecked((ushort)(x + 64));
        var worldY = unchecked((ushort)(y + 64));
        // ADD HL preserves the Z from the preceding high-byte SBC, then sets H/C.
        var cpuFlags = (byte)((y >> 8 == 0 ? 0x80 : 0) | ((y & 4095) + 64 > 4095 ? 0x20 : 0)
                                                       | (y + 64 > 65535 ? 0x10 : 0));
        Span<byte> bytes = stackalloc byte[7];
        bytes[0] = @class;
        bytes[1] = (byte)span;
        bytes[2] = (byte)orientation;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[3..], worldX);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[5..], worldY);
        return new AnchorResult(@class, (byte)span, (byte)orientation, (byte)segment, localX, localY, x, y,
            (byte)(y >> 8), cpuFlags, worldX, worldY, 0xd7bf, Convert.ToHexStringLower(bytes));
    }

    private static void ValidateShape(byte shape)
    {
        if (shape >= 62)
        {
            throw new ArgumentOutOfRangeException(nameof(shape),
                "Shape is outside the 62 authored native masks/classes");
        }
    }

    private static string Hash(ReadOnlySpan<byte> value)
    {
        return Convert.ToHexStringLower(SHA256.HashData(value));
    }

    /// <summary>Immutable sticky fields; the default value is four zero bytes.</summary>
    public readonly record struct SearchFlags(byte D7CC, byte D7CD, byte D7CE, byte D7D1);

    public sealed record QueryResult(
        int LevelIndex,
        string LevelName,
        ushort BC,
        ushort DE,
        ushort LookupX,
        ushort LookupY,
        ushort MaximumLookupX,
        ushort MaximumLookupY,
        ushort HeightReductionD812,
        int CellIndex,
        byte MetatileIndex,
        int Quadrant,
        int WramBank,
        int WramAddress,
        int MapDecodedOffset,
        GbcThps3LevelCatalog.StreamSource MapSource,
        GbcThps3LevelCatalog.Source DictionaryPrefixSource,
        GbcThps3LevelCatalog.Source DictionaryWordSource,
        byte Shape,
        byte Plane,
        ushort HL)
    {
        public string SourceMapPolicy =>
            "Original logical map decoded from the verified level descriptor; runtime map mutation is not represented";
    }

    public readonly record struct Classification(
        byte A,
        byte F,
        ushort HL,
        bool MatchesPlane,
        ushort NativeReturnAddress,
        SearchFlags Flags);

    public sealed record ColumnResult(
        byte Shape,
        ushort InputX,
        ushort InputY,
        bool Hit,
        int Row,
        byte A,
        byte B,
        byte C,
        ushort DE,
        ushort HL,
        byte F,
        GbcThps3LevelCatalog.Source MaskSource);

    public readonly record struct AnchorResult(
        byte Class,
        byte Span,
        byte Orientation,
        byte SegmentIndex,
        ushort InputX,
        ushort InputY,
        ushort LocalAnchorX,
        ushort LocalAnchorY,
        byte A,
        byte F,
        ushort BC,
        ushort DE,
        ushort HL,
        string NativeAnchorBytesHex);
}
