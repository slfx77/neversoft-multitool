using System.Buffers.Binary;
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Verified THPS3 sprite groups, source piece layouts, sparse/raw/shared-upload artwork and
///     explicit group/player palettes. Native evidence and structural boundaries:
///     tools/research/gbc/THPS3-SPRITES.md and THPS3-RUNTIME-SPRITES.md. No actor or timeline is simulated.
/// </summary>
public sealed class GbcThps3SpriteCatalog
{
    public const string SupportedSha256 = GbcThps3BitmapCatalog.SupportedSha256;
    public const int SupportedRomBytes = 1048576;
    public const int ContextCount = 6;
    public const int RenderableFrameCount = 3392;

    public const string RasterPolicy =
        "Isolated source-bound object; source OAM order, transparent color zero, sequential 8x16 piece artwork and native flip transforms. Signed X offsets are unwrapped into a canvas. No gameplay reachability, scanline quota, world position, live fades or multi-object display-span reversal/sorting inferred";

    public const string AnchorPolicy =
        "PixelOriginOffset is the unwrapped canvas origin relative to the native object's unbiased coordinate; MinimumOamOffset includes hardware X=8/Y=16. ObjectAnchor is the inverse canvas-origin offset and may lie outside the image. These are not game world positions";

    public const string PalettePolicy =
        "Each source palette stores only three opaque RGB555 component triples. Packed color-zero words are generated transparent placeholders, not authored or captured clear/fade colors. Optional numeric player selectors are source variants without character names or gameplay reachability claims";

    public const string TimelinePolicy =
        "Source frames and explicit transforms only; actor controllers, animation scheduling, pending uploads and native multi-object display ordering are outside this catalog";

    public const string CompressionPolicy =
        "Native 1D3F sparse flags: four flags per 8x16 piece, least-significant bit first; a clear bit emits zero, a set bit consumes one literal. A 64-piece frame executes 256 flag groups despite the native byte counter wrapping to zero";

    private readonly Dictionary<(int Group, int Frame), byte[]> _art = [];
    private readonly byte[] _balanceUpload;
    private readonly Dictionary<int, byte[]> _groupPaletteBytes = [];
    private readonly Dictionary<(int Level, int Character), byte[]> _playerPaletteBytes = [];

    private readonly byte[] _rom;
    private readonly HashSet<Source> _sources = [];

    private GbcThps3SpriteCatalog(byte[] rom, CancellationToken token)
    {
        _rom = rom;
        var upload = GbcThps3Compression.Decompress(rom.AsSpan(FarOffset(0x32, 0x7F56, 1), 0xAA), 160, token);
        if (upload.ConsumedBytes != 86 || upload.Data.Length != 160)
        {
            throw new InvalidDataException("THPS3 balance shared upload differs from its proven source extent");
        }

        _balanceUpload = upload.Data;
        BalanceUpload = new SharedUpload(Far(2, 0x772E, 0x13), Far(2, 0x76FA, 0x34), Far(2, 0x7754, 0x19),
            At(0x0E17, 0x8D), Far(0x32, 0x7F56, upload.ConsumedBytes), _balanceUpload.Length, Hash(_balanceUpload), 1,
            0x8760);
        var tables = new List<SourceTable>
        {
            Table("groupPaletteRoots", 0x3778, 3, 7), Table("groupFrameRoots", 0x378D, 3, 7),
            Table("sourceArtCompressionFlags", 0x37A2, 1, 5), Table("playerPaletteRoots", 0xCFCF, 2, 9),
            Table("initialPlayerGroupsForKnownCharacters", 0x8000, 1, 15)
        };
        int[] ends = [0x7C46, 0x6048, 0x4066, 0x417D, 0x42BD, 0x788E, 0x78C1];
        int[] counts = [1681, 1681, 6, 13, 8, 3, 1];
        var groups = new Group[7];
        var templates = new List<FrameTemplate>();
        for (var groupIndex = 0; groupIndex < groups.Length; groupIndex++)
        {
            token.ThrowIfCancellationRequested();
            var root = At(0x378D + groupIndex * 3, 3);
            var tableBank = rom[root.RomOffset];
            var tableAddress = U16(root.RomOffset + 1);
            var table = Far(tableBank, tableAddress, counts[groupIndex] * 3);
            if (tableAddress + table.Bytes != ends[groupIndex])
            {
                throw new InvalidDataException("THPS3 frame table differs from its independently referenced end owner");
            }

            tables.Add(new SourceTable($"groupFrames_{groupIndex}", table, 3, counts[groupIndex]));
            var paletteRoot = At(0x3778 + groupIndex * 3, 3);
            var paletteBank = rom[paletteRoot.RomOffset];
            var paletteAddress = U16(paletteRoot.RomOffset + 1);
            GroupPalette palette;
            if (groupIndex == 6)
            {
                if (paletteBank != 0 || paletteAddress != 0xD76B)
                {
                    throw new InvalidDataException("Unexpected THPS3 runtime palette pointer");
                }

                palette = new GroupPalette(groupIndex, paletteRoot, paletteBank, paletteAddress, null, null,
                    "runtime WRAM palette; no source colors inferred", null);
            }
            else
            {
                var countOffset = Far(paletteBank, paletteAddress, 1).RomOffset;
                var paletteCount = rom[countOffset];
                if (paletteCount is not (1 or 2))
                {
                    throw new InvalidDataException("Unexpected THPS3 group palette extent");
                }

                var source = Far(paletteBank, paletteAddress, 1 + paletteCount * 9);
                var packed = PackPalettes(rom.AsSpan(source.RomOffset + 1, paletteCount * 9));
                _groupPaletteBytes.Add(groupIndex, packed);
                palette = new GroupPalette(groupIndex, paletteRoot, paletteBank, paletteAddress, source, paletteCount,
                    "source opaque colors with transparent-zero placeholder", Hash(packed));
                if (groupIndex is >= 1 and <= 4 && (paletteBank != tableBank || paletteAddress != ends[groupIndex]))
                {
                    throw new InvalidDataException("THPS3 frame table does not end at its source palette");
                }
            }

            var compressionSelector = groupIndex < 5 ? At(0x37A2 + groupIndex, 1) : null;
            byte? compressionFlag = compressionSelector is null ? null : rom[compressionSelector.RomOffset];
            var frames = new FrameReference[counts[groupIndex]];
            for (var frameIndex = 0; frameIndex < frames.Length; frameIndex++)
            {
                token.ThrowIfCancellationRequested();
                var pointer = At(table.RomOffset + frameIndex * 3, 3);
                var bank = rom[pointer.RomOffset];
                var address = U16(pointer.RomOffset + 1);
                if (groupIndex == 6)
                {
                    if (bank != 0 || address != 0xD74B)
                    {
                        throw new InvalidDataException("Unexpected THPS3 runtime frame pointer");
                    }

                    frames[frameIndex] = new FrameReference(frameIndex, pointer, bank, address,
                        "runtime WRAM frame; inspection only", null, null);
                    continue;
                }

                var header = Far(bank, address, 8);
                var pieceCount = rom[header.RomOffset + 4];
                if (pieceCount is < 1 or > 64)
                {
                    throw new InvalidDataException("THPS3 sprite exceeds the inspected piece-buffer bound");
                }

                var source = Far(bank, address, 8 + pieceCount * 3);
                var artBank = rom[header.RomOffset + 5];
                var artAddress = U16(header.RomOffset + 6);
                var pieces = new Piece[pieceCount];
                for (var piece = 0; piece < pieces.Length; piece++)
                {
                    var at = source.RomOffset + 8 + piece * 3;
                    pieces[piece] = new Piece(rom[at], rom[at + 1], rom[at + 2]);
                }

                var template = new FrameTemplate(source, Array.AsReadOnly(rom.AsSpan(source.RomOffset, 4).ToArray()),
                    artBank, artAddress, Array.AsReadOnly(pieces));
                templates.Add(template);
                ArtRecord? art = null;
                if (groupIndex < 5)
                {
                    Source stored;
                    byte[] decoded;
                    var compressed = compressionFlag != 0;
                    if (compressed)
                    {
                        var offset = FarOffset(artBank, artAddress, 1);
                        var (data, consumed) = DecodeSparse(rom.AsSpan(offset, 0x8000 - artAddress), pieceCount, token);
                        decoded = data;
                        stored = Far(artBank, artAddress, consumed);
                    }
                    else
                    {
                        stored = Far(artBank, artAddress, pieceCount * 32);
                        decoded = rom.AsSpan(stored.RomOffset, stored.Bytes).ToArray();
                    }

                    art = new ArtRecord(stored, compressed, decoded.Length, Hash(decoded),
                        compressed ? pieceCount * 4 : 0);
                    _art.Add((groupIndex, frameIndex), decoded);
                    if (pieces.Any(piece => piece.PaletteIndex >= palette.PaletteCount!.Value))
                    {
                        throw new InvalidDataException("THPS3 piece selects a palette outside its source group");
                    }

                    if (groupIndex == 0 && frameIndex == 0 && (artBank != tableBank || artAddress != ends[0]))
                    {
                        throw new InvalidDataException("THPS3 group0 table does not end at its first source artwork");
                    }
                }
                else
                {
                    if (artBank != 0 || artAddress != 0)
                    {
                        throw new InvalidDataException("Unexpected THPS3 non-pointer artwork owner");
                    }

                    if (groupIndex == 5)
                    {
                        int[] starts = [0, 0, 128];
                        int[] sizes = [128, 96, 32];
                        byte[] tiles = [0x76, 0x76, 0x7E];
                        if (pieceCount * 32 != sizes[frameIndex])
                        {
                            throw new InvalidDataException("THPS3 balance frame exceeds its native upload slice");
                        }

                        var decoded = _balanceUpload.AsSpan(starts[frameIndex], sizes[frameIndex]).ToArray();
                        var binding = new SharedUploadSlice(BalanceUpload, starts[frameIndex], decoded.Length,
                            tiles[frameIndex], frameIndex == 1 ? (byte)0x20 : (byte)0);
                        art = new ArtRecord(BalanceUpload.StoredSource, true, decoded.Length, Hash(decoded), 0,
                            binding);
                        _art.Add((groupIndex, frameIndex), decoded);
                        if (pieces.Any(piece => piece.PaletteIndex >= palette.PaletteCount!.Value))
                        {
                            throw new InvalidDataException("THPS3 balance piece selects an unbound source palette");
                        }
                    }
                }

                if (groupIndex == 5 && frameIndex == 0 && (bank != tableBank || address != ends[5]))
                {
                    throw new InvalidDataException("THPS3 group5 table does not end at its first frame");
                }

                frames[frameIndex] = new FrameReference(frameIndex, pointer, bank, address,
                    art is null
                        ? "ROM frame without source artwork ownership; inspection only"
                        : "source-bound isolated frame",
                    template, art);
            }

            var endOwner = groupIndex switch
            {
                0 => "first source artwork",
                <= 4 => "group palette",
                5 => "first source frame",
                _ => "native code at 002:78C1"
            };
            groups[groupIndex] = new Group(groupIndex, root, table, (ushort)ends[groupIndex], endOwner,
                compressionSelector, compressionFlag, palette, Array.AsReadOnly(frames));
        }

        if (templates.Count != 3392 || templates.Sum(template => template.PieceCount) != 29781
                                    || groups.Sum(group => group.Frames.Count(frame =>
                                        frame.Art is { IsCompressed: true, SharedSlice: null })) != 3362
                                    || groups.Sum(group =>
                                        group.Frames.Count(frame => frame.Art?.IsCompressed == false)) != 27
                                    || groups[5].Frames.Count(frame => frame.Art?.SharedSlice is not null) != 3)
        {
            throw new InvalidDataException("THPS3 sprite source census differs");
        }

        Groups = Array.AsReadOnly(groups);
        Templates = templates.AsReadOnly();
        var contexts = new Context[ContextCount];
        for (var group = 0; group < contexts.Length; group++)
        {
            token.ThrowIfCancellationRequested();
            var frames = groups[group].Frames.Select(reference => new Frame(reference.Index,
                $"frame_{reference.Index:D4}",
                reference,
                Array.AsReadOnly(new byte[] { 0, 32, 64, 96 }.Select(flip => FrameLayout(reference.Template!, flip))
                    .ToArray()))).ToArray();
            contexts[group] = new Context(group, $"group_{group:D2}", group, groups[group].Palette,
                Array.AsReadOnly(frames));
        }

        if (contexts.Sum(context => context.FrameCount) != RenderableFrameCount)
        {
            throw new InvalidDataException("THPS3 renderable frame census differs");
        }

        Contexts = Array.AsReadOnly(contexts);

        var playerTables = new PlayerPaletteTable[9];
        var variants = new List<PlayerPaletteVariant>();
        for (var level = 0; level < 9; level++)
        {
            var pointer = At(0xCFCF + level * 2, 2);
            var address = U16(pointer.RomOffset);
            var source = Far(3, address, 15 * 18);
            if (address != 0x4FE1 + level * 270)
            {
                throw new InvalidDataException("THPS3 player palette table extent differs");
            }

            playerTables[level] = new PlayerPaletteTable(level, pointer, source);
            tables.Add(new SourceTable($"playerPalettes_{level}", source, 18, 15));
            for (var character = 0; character < 15; character++)
            {
                var row = At(source.RomOffset + character * 18, 18);
                var packed = PackPalettes(rom.AsSpan(row.RomOffset, 18));
                var groupSelector = At(0x8000 + character, 1);
                var initialGroup = rom[groupSelector.RomOffset];
                if (initialGroup > 1)
                {
                    throw new InvalidDataException(
                        "Unexpected THPS3 initial group for a known player palette selector");
                }

                variants.Add(new PlayerPaletteVariant(level, character, row, Hash(packed), initialGroup,
                    groupSelector));
                _playerPaletteBytes.Add((level, character), packed);
            }
        }

        PlayerPaletteTables = Array.AsReadOnly(playerTables);
        PlayerPaletteVariants = variants.AsReadOnly();
        SourceTables = tables.AsReadOnly();
        Evidence = Array.AsReadOnly<SourceEvidence>(
        [
            new SourceEvidence("nativeSparseDecoder", At(0x1D3F, 0x27)),
            new SourceEvidence("nativeAssemblerEntry", At(0x1898, 32)),
            new SourceEvidence("nativeFrameResolverEntry", At(0x1D66, 32)),
            new SourceEvidence("nativeArtConsumerEntry", At(0x1B5C, 32)),
            new SourceEvidence("nativePlayerPaletteLoaderEntry", At(0x2AA2, 32)),
            new SourceEvidence("nativeDisplaySpanCopyEntry", At(0x166B, 32)),
            new SourceEvidence("runtimeFrameTableEndCode", Far(2, 0x78C1, 16)),
            new SourceEvidence("nativeInitialPlayerGroupConsumer", Far(2, 0x40CD, 12)),
            new SourceEvidence("balanceSharedUploadLoader", BalanceUpload.Loader),
            new SourceEvidence("balanceActorInitializer", BalanceUpload.Initializer),
            new SourceEvidence("balanceActorConstructor", BalanceUpload.ActorConstructor),
            new SourceEvidence("balanceBackReferenceDecoder", BalanceUpload.Decoder)
        ]);
    }

    public string RomSha256 => SupportedSha256;
    public SharedUpload BalanceUpload { get; }
    public IReadOnlyList<Context> Contexts { get; }
    public IReadOnlyList<Group> Groups { get; }
    public IReadOnlyList<FrameTemplate> Templates { get; }
    public IReadOnlyList<PlayerPaletteTable> PlayerPaletteTables { get; }
    public IReadOnlyList<PlayerPaletteVariant> PlayerPaletteVariants { get; }
    public IReadOnlyList<SourceTable> SourceTables { get; }
    public IReadOnlyList<SourceEvidence> Evidence { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps3BitmapCatalog.IsSupported(rom);
    }

    public static GbcThps3SpriteCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != SupportedRomBytes)
        {
            throw new InvalidDataException("Unsupported THPS3 GBC cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS3 GBC cartridge identity");
        }

        GbcCartridgeHeader.Read(snapshot);
        return new GbcThps3SpriteCatalog(snapshot, token);
    }

    public Image<Rgba32> RenderFrame(int contextIndex, int frameIndex, CancellationToken token = default)
    {
        return RenderFrameTransformed(contextIndex, frameIndex, token: token);
    }

    public Image<Rgba32> RenderFrameTransformed(int contextIndex, int frameIndex, byte flip = 0,
        int? characterIndex = null, int? menuLevelIndex = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var frame = GetFrame(contextIndex, frameIndex);
        ValidateFlip(flip);
        var layout = frame.Layouts[flip / 32];
        var palette = PaletteBytes(contextIndex, characterIndex, menuLevelIndex);
        var template = frame.Reference.Template!;
        var art = _art[(contextIndex, frameIndex)];
        var image = new Image<Rgba32>(layout.PixelWidth, layout.PixelHeight);
        try
        {
            Span<byte> indices = stackalloc byte[128];
            Span<Rgba32> colors = stackalloc Rgba32[8];
            for (var color = 0; color < palette.Length / 2; color++)
            {
                colors[color] =
                    GbcGraphics.DecodeColor(BinaryPrimitives.ReadUInt16LittleEndian(palette.AsSpan(color * 2, 2)));
            }
            // Preserve original order for one isolated object. Native 166B
            // reverses spans only for larger multi-object display batches.
            for (var pieceIndex = 0; pieceIndex < template.Pieces.Count; pieceIndex++)
            {
                token.ThrowIfCancellationRequested();
                var piece = template.Pieces[pieceIndex];
                var left = ((flip & 32) != 0 ? 24 - piece.SignedX : piece.SignedX) - layout.PixelOriginOffsetX;
                var top = ((flip & 64) != 0 ? piece.Y ^ 16 : piece.Y) - layout.PixelOriginOffsetY;
                GbcGraphics.DecodeTile(art.AsSpan(pieceIndex * 32, 16), indices[..64]);
                GbcGraphics.DecodeTile(art.AsSpan(pieceIndex * 32 + 16, 16), indices[64..]);
                for (var y = 0; y < 16; y++)
                {
                    for (var x = 0; x < 8; x++)
                    {
                        var sy = (flip & 64) != 0 ? 15 - y : y;
                        var sx = (flip & 32) != 0 ? 7 - x : x;
                        var color = indices[sy * 8 + sx];
                        if (color == 0 || image[left + x, top + y].A != 0)
                        {
                            continue;
                        }

                        image[left + x, top + y] = colors[piece.PaletteIndex * 4 + color];
                    }
                }
            }

            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    public Layout GetLayout(int contextIndex, int frameIndex, byte flip = 0)
    {
        ValidateFlip(flip);
        return GetFrame(contextIndex, frameIndex).Layouts[flip / 32];
    }

    public byte[] ReadFramePointer(int groupIndex, int frameIndex)
    {
        return ReadSource(GetReference(groupIndex, frameIndex).Pointer);
    }

    public byte[] ReadFrameSource(int groupIndex, int frameIndex)
    {
        return ReadSource(GetReference(groupIndex, frameIndex).Template?.Source
                          ?? throw new InvalidOperationException("THPS3 frame is constructed in runtime WRAM"));
    }

    public byte[] ReadStoredArt(int contextIndex, int frameIndex)
    {
        return ReadSource(GetFrame(contextIndex, frameIndex).Reference.Art!.StoredSource);
    }

    public byte[] ReadBalanceUpload()
    {
        return (byte[])_balanceUpload.Clone();
    }

    public byte[] ReadDecodedArt(int contextIndex, int frameIndex)
    {
        GetFrame(contextIndex, frameIndex);
        return (byte[])_art[(contextIndex, frameIndex)].Clone();
    }

    public byte[] ReadGroupPaletteSource(int groupIndex)
    {
        if ((uint)groupIndex >= Groups.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(groupIndex));
        }

        return ReadSource(Groups[groupIndex].Palette.StoredSource
                          ?? throw new InvalidOperationException("THPS3 group palette is constructed in runtime WRAM"));
    }

    public byte[] ReadPlayerPaletteSource(int menuLevelIndex, int characterIndex)
    {
        ValidatePlayer(menuLevelIndex, characterIndex);
        return ReadSource(PlayerPaletteVariants[menuLevelIndex * 15 + characterIndex].Source);
    }

    /// <summary>Packed opaque source colors with transparent-zero placeholders; raw triples remain separately available.</summary>
    public byte[] ReadPalette(int contextIndex, int? characterIndex = null, int? menuLevelIndex = null)
    {
        return (byte[])PaletteBytes(contextIndex, characterIndex, menuLevelIndex).Clone();
    }

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!_sources.Contains(source))
        {
            throw new ArgumentException("Source does not belong to this THPS3 sprite catalog", nameof(source));
        }

        return _rom.AsSpan(source.RomOffset, source.Bytes).ToArray();
    }

    private Frame GetFrame(int contextIndex, int frameIndex)
    {
        if ((uint)contextIndex >= Contexts.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(contextIndex));
        }

        var frames = Contexts[contextIndex].Frames;
        if ((uint)frameIndex >= frames.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(frameIndex));
        }

        return frames[frameIndex];
    }

    private FrameReference GetReference(int groupIndex, int frameIndex)
    {
        if ((uint)groupIndex >= Groups.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(groupIndex));
        }

        var frames = Groups[groupIndex].Frames;
        if ((uint)frameIndex >= frames.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(frameIndex));
        }

        return frames[frameIndex];
    }

    private byte[] PaletteBytes(int contextIndex, int? characterIndex, int? menuLevelIndex)
    {
        if ((uint)contextIndex >= Contexts.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(contextIndex));
        }

        if (characterIndex.HasValue != menuLevelIndex.HasValue)
        {
            throw new ArgumentException("THPS3 player palette requires both character and menu-level selectors");
        }

        if (!characterIndex.HasValue)
        {
            return _groupPaletteBytes[contextIndex];
        }

        if (contextIndex > 1)
        {
            throw new ArgumentException("THPS3 player palettes are source variants only for groups 0 and 1");
        }

        ValidatePlayer(menuLevelIndex!.Value, characterIndex.Value);
        return _playerPaletteBytes[(menuLevelIndex.Value, characterIndex.Value)];
    }

    private static void ValidatePlayer(int menuLevelIndex, int characterIndex)
    {
        if ((uint)menuLevelIndex >= 9)
        {
            throw new ArgumentOutOfRangeException(nameof(menuLevelIndex));
        }

        if ((uint)characterIndex >= 15)
        {
            throw new ArgumentOutOfRangeException(nameof(characterIndex));
        }
    }

    private static void ValidateFlip(byte flip)
    {
        if ((flip & ~0x60) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(flip), "THPS3 flip bits must be 00, 20, 40 or 60");
        }
    }

    private static Layout FrameLayout(FrameTemplate template, byte flip)
    {
        var left = int.MaxValue;
        var top = int.MaxValue;
        var right = int.MinValue;
        var bottom = int.MinValue;
        foreach (var piece in template.Pieces)
        {
            var x = (flip & 32) != 0 ? 24 - piece.SignedX : piece.SignedX;
            var y = (flip & 64) != 0 ? piece.Y ^ 16 : piece.Y;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x + 8);
            bottom = Math.Max(bottom, y + 16);
        }

        if (right - left is < 1 or > 64 || bottom - top is < 1 or > 32)
        {
            throw new InvalidDataException("THPS3 isolated frame exceeds its source canvas bound");
        }

        return new Layout(flip, right - left, bottom - top, left, top);
    }

    private static byte[] PackPalettes(ReadOnlySpan<byte> triples)
    {
        if (triples.Length is not (9 or 18))
        {
            throw new InvalidDataException("THPS3 opaque palette triple extent differs");
        }

        var packed = new byte[triples.Length / 9 * 8];
        for (var palette = 0; palette < triples.Length / 9; palette++)
        {
            for (var color = 0; color < 3; color++)
            {
                var at = palette * 9 + color * 3;
                int r = triples[at], g = triples[at + 1], b = triples[at + 2];
                if ((r | g | b) > 31)
                {
                    throw new InvalidDataException("THPS3 source palette component exceeds RGB555");
                }

                BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(palette * 8 + (color + 1) * 2, 2),
                (ushort)(r | (g << 5) | (b << 10)));
            }
        }

        return packed;
    }

    private static (byte[] Data, int ConsumedBytes) DecodeSparse(ReadOnlySpan<byte> source, int pieceCount,
        CancellationToken token)
    {
        if (pieceCount is < 1 or > 64)
        {
            throw new InvalidDataException("THPS3 sparse piece count exceeds the native buffer bound");
        }

        var output = new byte[pieceCount * 32];
        int at = 0, written = 0;
        for (var group = 0; group < pieceCount * 4; group++)
        {
            token.ThrowIfCancellationRequested();
            if (at >= source.Length)
            {
                throw new InvalidDataException("Truncated THPS3 sparse flag");
            }

            var flags = source[at++];
            for (var bit = 0; bit < 8; bit++)
            {
                if ((flags & (1 << bit)) != 0)
                {
                    if (at >= source.Length)
                    {
                        throw new InvalidDataException("Truncated THPS3 sparse literal");
                    }

                    output[written] = source[at++];
                }

                written++;
            }
        }

        return (output, at);
    }

    private SourceTable Table(string role, int offset, int stride, int count)
    {
        return new SourceTable(role, At(offset, stride * count), stride, count);
    }

    private static int FarOffset(int bank, int address, int bytes)
    {
        if (bank is < 0 or >= 64 || address is < 0x4000 or >= 0x8000 || bytes <= 0 || (long)address + bytes > 0x8000)
        {
            throw new InvalidDataException("THPS3 sprite source crosses its selected ROM bank");
        }

        return bank * 16384 + address - 0x4000;
    }

    private Source Far(int bank, int address, int bytes)
    {
        var offset = FarOffset(bank, address, bytes);
        // All current ROM owners use nonzero switchable banks. Retain the
        // selected address explicitly if bank0 ever needs its upper window.
        var source = new Source((byte)bank, (ushort)address, offset, bytes, Hash(_rom.AsSpan(offset, bytes)));
        _sources.Add(source);
        return source;
    }

    private Source At(int offset, int bytes)
    {
        if (offset < 0 || bytes <= 0 || (long)offset + bytes > _rom.Length ||
            offset / 16384 != (offset + bytes - 1) / 16384)
        {
            throw new InvalidDataException("Invalid THPS3 sprite source extent");
        }

        var bank = offset / 16384;
        var source = new Source((byte)bank, (ushort)(offset % 16384 + (bank == 0 ? 0 : 0x4000)), offset, bytes,
            Hash(_rom.AsSpan(offset, bytes)));
        _sources.Add(source);
        return source;
    }

    private ushort U16(int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(_rom.AsSpan(offset, 2));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public sealed record Source(byte Bank, ushort Address, int RomOffset, int Bytes, string Sha256)
    {
        public int RomEndExclusive => RomOffset + Bytes;
    }

    public sealed record SourceTable(string Role, Source Source, int RecordBytes, int RecordCount);

    public sealed record SourceEvidence(string Role, Source Source);

    public sealed record Piece(byte X, byte Y, byte PaletteSelector)
    {
        public int SignedX => unchecked((sbyte)X);
        public int PaletteIndex => PaletteSelector & 1;
    }

    public sealed record FrameTemplate(
        Source Source,
        IReadOnlyList<byte> BoundsBytes,
        byte ArtBank,
        ushort ArtAddress,
        IReadOnlyList<Piece> Pieces)
    {
        public int PieceCount => Pieces.Count;

        public string BoundsPolicy =>
            "Four original source bounds bytes, retained separately from the isolated raster extent";
    }

    public sealed record SharedUpload(
        Source Loader,
        Source Initializer,
        Source ActorConstructor,
        Source Decoder,
        Source StoredSource,
        int DecodedBytes,
        string DecodedSha256,
        byte VramBank,
        ushort VramAddress)
    {
        public string Codec => "thps3-0e2a";

        public string Policy =>
            "One initializer-owned terminated back-reference stream; preserve the entire decoded upload separately from frame slices. No per-frame artwork pointer is inferred";
    }

    public sealed record SharedUploadSlice(
        SharedUpload Upload,
        int DecodedOffset,
        int DecodedBytes,
        byte NativeInitialTileBase,
        byte NativeInitialObjectFlip)
    {
        public int DecodedEndExclusive => DecodedOffset + DecodedBytes;

        public string CallerPolicy =>
            "Tile base and object flip are original initializer values. The isolated default frame remains unflipped and has no world position or live actor state";
    }

    public sealed record ArtRecord(
        Source StoredSource,
        bool IsCompressed,
        int DecodedBytes,
        string DecodedSha256,
        int FlagGroups,
        SharedUploadSlice? SharedSlice = null)
    {
        public string Codec
        {
            get
            {
                if (SharedSlice is not null)
                {
                    return "thps3-0e2a";
                }

                return IsCompressed ? "thps3-1d3f" : "raw";
            }
        }

        public string StoredKind
        {
            get
            {
                if (SharedSlice is not null)
                {
                    return "sharedInitializerUploadStream";
                }

                return IsCompressed ? "sparseFlagsAndLiterals" : "rawSequentialPieceTiles";
            }
        }

        public int BytesPerPiece => 32;

        public string DecoderPolicy
        {
            get
            {
                if (SharedSlice is not null)
                {
                    return "Native 0E2A back-reference codec; decode the complete shared upload, then take the explicitly bounded frame slice. Original frame-template artwork pointers remain zero";
                }

                return IsCompressed ? CompressionPolicy : "Raw 32-byte artwork for each sequential 8x16 piece";
            }
        }
    }

    public sealed record FrameReference(
        int Index,
        Source Pointer,
        byte Bank,
        ushort Address,
        string Status,
        FrameTemplate? Template,
        ArtRecord? Art)
    {
        public bool IsRuntime => Template is null;
        public bool HasSourceArt => Art is not null;
    }

    public sealed record GroupPalette(
        int GroupIndex,
        Source RootPointer,
        byte Bank,
        ushort Address,
        Source? StoredSource,
        int? PaletteCount,
        string Status,
        string? PackedSha256)
    {
        public string ColorPolicy => PalettePolicy;
    }

    public sealed record Group(
        int Index,
        Source RootPointer,
        Source Table,
        ushort StructuralEndAddress,
        string EndOwner,
        Source? CompressionSelector,
        byte? CompressionFlag,
        GroupPalette Palette,
        IReadOnlyList<FrameReference> Frames)
    {
        public int FramePointerCount => Frames.Count;
        public bool IsRenderable => Index < ContextCount;

        public string Status
        {
            get
            {
                if (!IsRenderable)
                {
                    return "runtime WRAM frame and palette; inspection only";
                }

                return Index == 5
                    ? "source-bound balance frames from the original initializer's shared upload"
                    : "source-bound isolated frames; gameplay reachability unproven";
            }
        }
    }

    public sealed record Layout(
        byte Flip,
        int PixelWidth,
        int PixelHeight,
        int PixelOriginOffsetX,
        int PixelOriginOffsetY)
    {
        public int MinimumOamOffsetX => PixelOriginOffsetX + 8;
        public int MinimumOamOffsetY => PixelOriginOffsetY + 16;
        public int ObjectAnchorX => -PixelOriginOffsetX;
        public int ObjectAnchorY => -PixelOriginOffsetY;
        public string CoordinatePolicy => AnchorPolicy;
    }

    public sealed record Frame(int Index, string Name, FrameReference Reference, IReadOnlyList<Layout> Layouts)
    {
        public int SourceFrameIndex => Index;
        public int PixelWidth => Layouts[0].PixelWidth;
        public int PixelHeight => Layouts[0].PixelHeight;
        public int MinimumOamOffsetX => Layouts[0].MinimumOamOffsetX;
        public int MinimumOamOffsetY => Layouts[0].MinimumOamOffsetY;
        public int PixelOriginOffsetX => Layouts[0].PixelOriginOffsetX;
        public int PixelOriginOffsetY => Layouts[0].PixelOriginOffsetY;
        public int ObjectAnchorX => Layouts[0].ObjectAnchorX;
        public int ObjectAnchorY => Layouts[0].ObjectAnchorY;
        public string CoordinatePolicy => AnchorPolicy;
    }

    public sealed record Context(
        int Index,
        string Name,
        int GroupIndex,
        GroupPalette Palette,
        IReadOnlyList<Frame> Frames)
    {
        public int FrameCount => Frames.Count;
        public bool SupportsPlayerPalette => GroupIndex is 0 or 1;
    }

    public sealed record PlayerPaletteTable(int MenuLevelIndex, Source Pointer, Source Source)
    {
        public int RecordBytes => 18;
        public int RecordCount => 15;
    }

    public sealed record PlayerPaletteVariant(
        int MenuLevelIndex,
        int CharacterIndex,
        Source Source,
        string PackedSha256,
        int InitialPlayerGroupIndex,
        Source InitialPlayerGroupSelectorSource)
    {
        public int PaletteCount => 2;
        public int PackedBytes => 16;
        public string ColorPolicy => PalettePolicy;

        public string SelectorPolicy =>
            "Explicit numeric source selectors; no character name, menu availability or gameplay caller inferred";

        public string InitialGroupPolicy =>
            "Native initializer 002:40CD indexes 002:4000 with D775 for the fifteen known palette selectors. This is a bounded prefix, not a proven global D775 bound; later controllers can change the object's group";
    }
}
