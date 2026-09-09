using System.Buffers.Binary;
using System.Security.Cryptography;
using JetBrains.Annotations;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Bounded THPS1 CGB sprite source catalog. Four dynamic artwork contexts and
///     three independently bound menu contexts; remaining frame/template records
///     are inspection metadata. Evidence: tools/research/gbc/THPS1-SPRITES.md.
/// </summary>
public sealed class GbcThps1SpriteCatalog
{
    public const string SupportedSha256 = GbcThps1ScreenCatalog.SupportedSha256;
    // The source ROM contains seven sprite contexts.
    public const int RenderableFrameCount = 386;

    public const string RasterPolicy =
        "Isolated source-owned 8x16-piece frame, source order, color zero transparent and explicit appearance palette; source structural selectors do not prove natural reachability. No world position, native byte clipping, scanline quota, background priority or whole-scene composition";

    public const string AnchorPolicy =
        "Unwrapped source piece offsets relative to the native object coordinate; PixelOrigin includes hardware X=8/Y=16 biases, ObjectAnchor is its inverse and may lie outside the canvas. Optional flips apply the original -8/-16 anchor shifts before negating piece offsets";

    public const string TimelinePolicy =
        "Bounded source script commands only; asynchronous artwork requests, applied frames, native DMA and displayed OAM remain distinct. No universal animation clock or actor controller is simulated";

    public const string RepackPolicy =
        "Native full-bright fade/repack: effectiveWord=rawWord|((rawWord>>8)&2); raw colors retained separately";

    public const string DirectPalettePolicy =
        "Native 4:4791..47A9 verbatim 64-byte palette copy; no fade/repack applied";

    private readonly Dictionary<(int Context, int Clothing), byte[]> _palettes = [];
    private readonly byte[] _rom;
    private readonly HashSet<Source> _sources = [];

    private GbcThps1SpriteCatalog(byte[] rom, CancellationToken token)
    {
        _rom = rom;
        (int Address, int Count)[] partitions =
        [
            (0x420B, 50), (0x451C, 66), (0x4B19, 33), (0x4FAF, 128),
            (0x5183, 54), (0x5183, 54), (0x5183, 54), (0x5183, 54)
        ];
        var templates = new SortedDictionary<ushort, PieceTemplate>();
        var groups = new Group[8];
        for (var group = 0; group < groups.Length; group++)
        {
            token.ThrowIfCancellationRequested();
            var pointer = At(0x81FB + group * 2, 2);
            var (address, count) = partitions[group];
            if (U16(pointer.RomOffset) != address)
            {
                throw new InvalidDataException("THPS1 frame group partition differs");
            }

            var table = At(0x4000 + address, count * 2);
            var references = new FrameReference[count];
            for (var selector = 0; selector < count; selector++)
            {
                var entry = At(table.RomOffset + selector * 2, 2);
                var target = U16(entry.RomOffset);
                if (!templates.TryGetValue(target, out var template))
                {
                    var start = Far(2, target, 1);
                    var pieces = rom[start.RomOffset];
                    if (pieces is < 1 or > 40)
                    {
                        throw new InvalidDataException("THPS1 source piece count exceeds the bounded CGB contract");
                    }

                    var data = Far(2, target, 1 + pieces * 5);
                    var values = new Piece[pieces];
                    for (var i = 0; i < pieces; i++)
                    {
                        var at = data.RomOffset + 1 + i * 5;
                        values[i] = new Piece(unchecked((sbyte)rom[at]), unchecked((sbyte)rom[at + 1]), rom[at + 2],
                            rom[at + 3], rom[at + 4]);
                    }

                    template = new PieceTemplate(target, data, Array.AsReadOnly(values));
                    templates.Add(target, template);
                }

                references[selector] = new FrameReference(selector, entry, template);
            }

            groups[group] = new Group(group, pointer, table, Array.AsReadOnly(references));
        }

        if (templates.Count != 156 || templates.Values.Sum(value => value.PieceCount) != 650)
        {
            throw new InvalidDataException("THPS1 source frame census differs");
        }

        Groups = Array.AsReadOnly(groups);
        Templates = Array.AsReadOnly(templates.Values.ToArray());
        var objectTemplates = new ObjectTemplate[50];
        for (var index = 0; index < objectTemplates.Length; index++)
        {
            var pointer = At(0x91EF + index * 2, 2);
            var address = U16(pointer.RomOffset);
            if (address != 0x5253 + index * 11)
            {
                throw new InvalidDataException("THPS1 object template extent differs");
            }

            var data = Far(2, address, 11);
            var at = data.RomOffset;
            objectTemplates[index] = new ObjectTemplate(index, pointer, data,
                Convert.ToHexStringLower(rom.AsSpan(at, 11)),
                rom[at], rom[at + 1], rom[at + 2], rom[at + 3], rom[at + 4], rom[at + 6],
                rom[at + 7], rom[at + 8], rom[at + 9], rom[at + 10]);
        }

        ObjectTemplates = Array.AsReadOnly(objectTemplates);
        var contexts = new List<Context>();
        var artTables = new List<ArtTable>();
        var palettes = new List<PaletteVariant>();
        for (var mode = 0; mode < 4; mode++)
        {
            var count = mode < 2 ? 54 : 128;
            var group = mode < 2 ? 4 : 3;
            var basePointer = At(0x2999 + mode * 2, 2);
            var offsetRoot = At(0x29A9 + mode * 2, 2);
            var offsets = At(U16(offsetRoot.RomOffset), count * 2);
            var destination = At(0x29A1, 2);
            var art = new ArtRecord[count];
            var frames = new Frame[count];
            for (var index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                var offset = At(offsets.RomOffset + index * 2, 2);
                var modeBank = mode == 2 ? 0x1D : 0x1F;
                var bank = (mode, index) switch
                {
                    ( < 2, _) => 16,
                    (_, >= 64) => modeBank + 1,
                    _ => modeBank
                };
                var data = Far((byte)bank, U16(basePointer.RomOffset) + U16(offset.RomOffset), mode < 2 ? 192 : 256);
                art[index] = new ArtRecord(index, data, null, basePointer, offset, destination, 0, 0x8000);
                frames[index] = BoundFrame(index, group, index, 0, art[index], 1);
            }

            var table = new ArtTable(mode, offsets, Array.AsReadOnly(art));
            artTables.Add(table);
            var evidence = new[]
            {
                new SourceEvidence("basePointer", basePointer), new SourceEvidence("offsetTablePointer", offsetRoot),
                new SourceEvidence("slot0DestinationPointer", destination),
                new SourceEvidence("nativeArtConsumer", At(0x28B2, 0x2999 - 0x28B2)),
                new SourceEvidence("nativePaletteSelection",
                    mode < 2 ? At(0x2173, 0x219F - 0x2173) : At(0x16FCA, 0x1700F - 0x16FCA))
            };
            contexts.Add(new Context(mode, $"artwork_mode_{mode}", null, mode, group, table, Array.AsReadOnly(frames),
                10,
                Array.AsReadOnly(evidence),
                "Canonical slot0 source art/frame binding; appearance0..9 is a raw palette selector, not a character-name mapping. Group aliases4..7 remain inspection metadata; selector reachability is not inferred"));
            for (var clothing = 0; clothing < 10; clothing++)
            {
                AddPalette(palettes, mode, clothing,
                    mode < 2 ? At(0x118B1 + clothing * 8, 8) : At(0x1781C + clothing * 8, 8), true);
            }
        }

        (int Map, int TransferCommand, int PaletteCommand, int Transfer, int[] Selectors, byte[] PaletteAdds, bool
            Repack)[] menus =
            [
                (5, 0x18D2D, 0x18D38, 70, [47, 48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 60, 65, 42],
                    [0, 0, 0, 0, 0, 0, 1, 1, 1, 2, 2, 2, 2, 2, 3, 3], true),
                (33, 0x18DD7, 0x18DE1, 25, [0, 1], [0, 0], false),
                (34, 0x193DC, 0x193E6, 72, [0, 1, 31, 30], [0, 0, 3, 2], false)
            ];
        foreach (var menu in menus)
        {
            var contextIndex = contexts.Count;
            var command = At(menu.TransferCommand, 2 + rom[menu.TransferCommand + 1]);
            var paletteCommand = At(menu.PaletteCommand, 6);
            if (rom[command.RomOffset] != 14 || !rom.AsSpan(command.RomOffset + 2, command.Bytes - 2)
                                                 .Contains((byte)menu.Transfer)
                                             || rom[paletteCommand.RomOffset] != 18)
            {
                throw new InvalidDataException("THPS1 menu sprite binding command differs");
            }

            var descriptor = At(0x1C01C + menu.Transfer * 6, 6);
            var at = descriptor.RomOffset;
            var data = Far((byte)(rom[at + 1] & 127), U16(at + 2), rom[at] * 16);
            var art = new ArtRecord(menu.Transfer, data, descriptor, null, null, null, rom[at + 1] >> 7, U16(at + 4));
            var table = new ArtTable(contextIndex, descriptor, Array.AsReadOnly<ArtRecord>([art]));
            artTables.Add(table);
            var frames = menu.Selectors
                .Select((selector, index) => BoundFrame(index, 1, selector, menu.PaletteAdds[index], art, 8)).ToArray();
            var paletteIndex = rom[menu.PaletteCommand + 5];
            var pointer = At(0x107B5 + paletteIndex * 2, 2);
            var raw = Far(4, U16(pointer.RomOffset), 64);
            AddPalette(palettes, contextIndex, 0, raw, menu.Repack);
            contexts.Add(new Context(contextIndex, $"menu_map_{menu.Map:D2}", null, null, 1, table,
                Array.AsReadOnly(frames), 1,
                Array.AsReadOnly<SourceEvidence>(
                [
                    new SourceEvidence("transferCommand", command),
                    new SourceEvidence("paletteCommand", paletteCommand), new SourceEvidence("palettePointer", pointer)
                ]),
                "Only source frame/palette-add pairs independently observed in this natural menu context; appearance selector0 means its one bound source palette"));
        }

        Contexts = contexts.AsReadOnly();
        ArtTables = artTables.AsReadOnly();
        Palettes = palettes.AsReadOnly();
        if (Contexts.Sum(context => context.FrameCount) != RenderableFrameCount)
        {
            throw new InvalidDataException("THPS1 bound frame census differs");
        }

        ScriptClips = Array.AsReadOnly(BuildClips());
        SourceTables = Array.AsReadOnly<SourceTable>(
        [
            new SourceTable("groupRoots", At(0x81FB, 16), 2, 8),
            new SourceTable("objectTemplatePointers", At(0x91EF, 100), 2, 50),
            new SourceTable("objectTemplates", At(0x9253, 550), 11, 50),
            new SourceTable("smallAppearancePalettes", At(0x118B1, 80), 8, 10),
            new SourceTable("largeAppearancePalettes", At(0x1781C, 80), 8, 10)
        ]);
        Evidence = Array.AsReadOnly<SourceEvidence>(
        [
            new SourceEvidence("cgbAssembler", At(0x8000, 0x16F)),
            new SourceEvidence("frameLoopAndDmaOrdering", At(0x26C, 0x307 - 0x26C)),
            new SourceEvidence("objectTemplateConsumer", At(0x3179, 0x31D0 - 0x3179)),
            new SourceEvidence("largeMode3Initialization", At(0x16FA1, 0x70)),
            new SourceEvidence("largeMode2Request", At(0x177A0, 0x58)),
            new SourceEvidence("paletteRepackAndDirectCopy", At(0x10710, 0x9A)),
            new SourceEvidence("generalScriptDispatcher", At(0x2C7C, 0x2D24 - 0x2C7C))
        ]);
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Context> Contexts { get; }
    public IReadOnlyList<Group> Groups { get; }
    public IReadOnlyList<PieceTemplate> Templates { get; }
    public IReadOnlyList<ObjectTemplate> ObjectTemplates { get; }
    public IReadOnlyList<ArtTable> ArtTables { get; }
    public IReadOnlyList<PaletteVariant> Palettes { get; }
    public IReadOnlyList<ScriptClip> ScriptClips { get; }
    public IReadOnlyList<SourceTable> SourceTables { get; }
    public IReadOnlyList<SourceEvidence> Evidence { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps1ScreenCatalog.IsSupported(rom);
    }

    public static GbcThps1SpriteCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 1048576)
        {
            throw new InvalidDataException("Unsupported THPS1 GBC cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS1 GBC cartridge identity");
        }

        GbcCartridgeHeader.Read(snapshot);
        return new GbcThps1SpriteCatalog(snapshot, token);
    }

    public FrameLayout GetFrameLayout(int contextIndex, int frameIndex, bool flipX = false, bool flipY = false)
    {
        return Layout(GetFrame(contextIndex, frameIndex).Template, flipX, flipY);
    }

    public Image<Rgba32> RenderFrame(int contextIndex, int frameIndex, int clothingIndex = 0,
        CancellationToken token = default)
    {
        return RenderFrameTransformed(contextIndex, frameIndex, clothingIndex, false, false, token);
    }

    public Image<Rgba32> RenderFrameTransformed(int contextIndex, int frameIndex, int clothingIndex,
        bool flipX, bool flipY, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var frame = GetFrame(contextIndex, frameIndex);
        var palette = GetPalette(contextIndex, clothingIndex);
        var layout = Layout(frame.Template, flipX, flipY);
        var image = new Image<Rgba32>(layout.PixelWidth, layout.PixelHeight);
        try
        {
            Span<byte> indices = stackalloc byte[128];
            for (var i = frame.Template.PieceCount - 1; i >= 0; i--)
            {
                token.ThrowIfCancellationRequested();
                var piece = frame.Template.Pieces[i];
                var flags = unchecked((byte)(((piece.XorFlags ^ (flipX ? 32 : 0) ^ (flipY ? 64 : 0)) | piece.OrFlags) +
                                             frame.PaletteAdd));
                var at = ((flags & 8) != 0 ? 8192 : 0) + (piece.Tile & 254) * 16;
                var offset = at - frame.Art.VramBank * 8192 - (frame.Art.VramAddress - 0x8000);
                var raw = _rom.AsSpan(frame.Art.StoredSource.RomOffset + offset, 32);
                GbcGraphics.DecodeTile(raw[..16], indices[..64]);
                GbcGraphics.DecodeTile(raw[16..], indices[64..]);
                var x0 = (flipX ? -8 - piece.X : piece.X) - layout.MinimumOamOffsetX;
                var y0 = (flipY ? -16 - piece.Y : piece.Y) - layout.MinimumOamOffsetY;
                for (var y = 0; y < 16; y++)
                {
                    for (var x = 0; x < 8; x++)
                    {
                        var color = indices[((flags & 64) != 0 ? 15 - y : y) * 8 + ((flags & 32) != 0 ? 7 - x : x)];
                        if (color == 0)
                        {
                            continue;
                        }

                        image[x0 + x, y0 + y] = GbcGraphics.DecodeColor(
                        BinaryPrimitives.ReadUInt16LittleEndian(palette.AsSpan((flags & 7) * 8 + color * 2, 2)));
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

    public byte[] ReadStoredArt(int contextIndex, int frameIndex)
    {
        return ReadSource(GetFrame(contextIndex, frameIndex).Art.StoredSource);
    }

    public byte[] ReadDecodedArt(int contextIndex, int frameIndex)
    {
        return ReadStoredArt(contextIndex, frameIndex);
    }

    public byte[] ReadPieceFrame(int contextIndex, int frameIndex)
    {
        return ReadSource(GetFrame(contextIndex, frameIndex).Template.Source);
    }

    public byte[] ReadRawPalette(int contextIndex, int clothingIndex = 0)
    {
        _ = GetPalette(contextIndex, clothingIndex);
        return ReadSource(Palettes
            .Single(palette => palette.ContextIndex == contextIndex && palette.ClothingIndex == clothingIndex)
            .RawSource);
    }

    public byte[] ReadEffectivePalette(int contextIndex, int clothingIndex = 0)
    {
        return (byte[])GetPalette(contextIndex, clothingIndex).Clone();
    }

    public byte[] ReadPalette(int contextIndex, int clothingIndex = 0)
    {
        return ReadEffectivePalette(contextIndex, clothingIndex);
    }

    public byte[] ReadObjectTemplate(int index)
    {
        return ReadSource((uint)index < ObjectTemplates.Count
            ? ObjectTemplates[index].Source
            : throw new ArgumentOutOfRangeException(nameof(index)));
    }

    public byte[] ReadScript(int index)
    {
        return ReadSource(ScriptClips.SingleOrDefault(clip => clip.Index == index)?.Source ??
                          throw new ArgumentOutOfRangeException(nameof(index)));
    }

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!_sources.Contains(source))
        {
            throw new ArgumentException("Source does not belong to this THPS1 sprite catalog", nameof(source));
        }

        return _rom.AsSpan(source.RomOffset, source.Bytes).ToArray();
    }

    private Frame BoundFrame(int index, int group, int selector, byte paletteAdd, ArtRecord art, int paletteCount)
    {
        var reference = Groups[group].Frames[selector];
        foreach (var piece in reference.Template.Pieces)
        {
            var flags = unchecked((byte)((piece.XorFlags | piece.OrFlags) + paletteAdd));
            var offset = ((flags & 8) != 0 ? 8192 : 0) + (piece.Tile & 254) * 16 - art.VramBank * 8192 -
                         (art.VramAddress - 0x8000);
            if (offset < 0 || offset > art.StoredSource.Bytes - 32 || (flags & 7) >= paletteCount)
            {
                throw new InvalidDataException("THPS1 bound frame piece lacks complete source art/palette ownership");
            }
        }

        var layout = Layout(reference.Template, false, false);
        return new Frame(index, $"group{group}_frame{selector:D3}_palette{paletteAdd}", group, selector,
            reference.Pointer,
            reference.Template, art, paletteAdd, layout.MinimumOamOffsetX, layout.MinimumOamOffsetY, layout.PixelWidth,
            layout.PixelHeight);
    }

    private static FrameLayout Layout(PieceTemplate template, bool flipX, bool flipY)
    {
        var xs = template.Pieces.Select(piece => flipX ? -8 - piece.X : piece.X).ToArray();
        var ys = template.Pieces.Select(piece => flipY ? -16 - piece.Y : piece.Y).ToArray();
        return new FrameLayout(xs.Min(), ys.Min(), xs.Max() - xs.Min() + 8, ys.Max() - ys.Min() + 16);
    }

    private void AddPalette(List<PaletteVariant> palettes, int context, int clothing, Source source, bool repack)
    {
        var bytes = ReadSource(source);
        if (repack)
        {
            for (var i = 0; i < bytes.Length; i += 2)
            {
                var word = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i, 2));
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i, 2), (ushort)(word | ((word >> 8) & 2)));
            }
        }

        _palettes.Add((context, clothing), bytes);
        palettes.Add(new PaletteVariant(context, clothing, source, Hash(bytes),
            repack ? RepackPolicy : DirectPalettePolicy));
    }

    private ScriptClip[] BuildClips()
    {
        (int Index, int Address, int Bytes)[] bounds =
            [(22, 0x56AA, 13), (23, 0x56B7, 13), (25, 0x56D1, 21), (27, 0x56FB, 21), (28, 0x5710, 21)];
        return bounds.Select(bound =>
        {
            var pointer = At(0x9479 + bound.Index * 2, 2);
            if (U16(pointer.RomOffset) != bound.Address)
            {
                throw new InvalidDataException("THPS1 bounded script pointer differs");
            }

            var source = Far(2, bound.Address, bound.Bytes);
            var commands = new List<ScriptCommand>();
            var waits = 0;
            for (var at = source.RomOffset; at < source.RomEndExclusive;)
            {
                var opcode = _rom[at];
                var size = opcode == 0 ? 1 : 2;
                if (opcode is not (0 or 2 or 46) || at + size > source.RomEndExclusive ||
                    (opcode == 0 && at + size != source.RomEndExclusive))
                {
                    throw new InvalidDataException("THPS1 bounded script command differs");
                }

                byte? value = size == 2 ? _rom[at + 1] : null;
                if (opcode == 2)
                {
                    waits += value == 0 ? 256 : value!.Value;
                }

                commands.Add(new ScriptCommand(opcode, value, At(at, size),
                    opcode switch
                    {
                        0 => "stop",
                        2 => "waitObjectUpdates",
                        _ => "requestArtFrame"
                    }));
                at += size;
            }

            return new ScriptClip(bound.Index, pointer, source, commands.AsReadOnly(), waits);
        }).ToArray();
    }

    private Frame GetFrame(int contextIndex, int frameIndex)
    {
        if ((uint)contextIndex >= Contexts.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(contextIndex));
        }

        var frames = Contexts[contextIndex].Frames;
        return (uint)frameIndex < frames.Count
            ? frames[frameIndex]
            : throw new ArgumentOutOfRangeException(nameof(frameIndex));
    }

    private byte[] GetPalette(int contextIndex, int clothingIndex)
    {
        if ((uint)contextIndex >= Contexts.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(contextIndex));
        }

        if ((uint)clothingIndex >= Contexts[contextIndex].ClothingCount)
        {
            throw new ArgumentOutOfRangeException(nameof(clothingIndex));
        }

        return _palettes[(contextIndex, clothingIndex)];
    }

    private Source At(int offset, int bytes)
    {
        return Far((byte)(offset / 16384), offset < 16384 ? offset : 0x4000 + offset % 16384, bytes);
    }

    private Source Far(byte bank, int address, int bytes)
    {
        var start = bank == 0 ? 0 : 0x4000;
        var end = bank == 0 ? 0x4000 : 0x8000;
        if (bank >= 64 || bytes <= 0 || address < start || address > end - bytes)
        {
            throw new InvalidDataException("THPS1 sprite source crosses its ROM bank");
        }

        var offset = bank * 16384 + address - start;
        var source = new Source(bank, (ushort)address, offset, bytes, Hash(_rom.AsSpan(offset, bytes)));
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

    public sealed record Piece(sbyte Y, sbyte X, byte Tile, byte XorFlags, byte OrFlags);

    public sealed record PieceTemplate(ushort Address, Source Source, IReadOnlyList<Piece> Pieces)
    {
        public int PieceCount => Pieces.Count;
    }

    public sealed record FrameReference(int Index, Source Pointer, PieceTemplate Template);

    public sealed record Group(int Index, Source RootPointer, Source Source, IReadOnlyList<FrameReference> Frames)
    {
        [UsedImplicitly] // Serialized by GbcSpritesThps1JsonContext.
        public string ExtentPolicy =>
            "Structural pointer partition, not a count of reachable animations; groups4..7 share a table";
    }

    public sealed record ObjectTemplate(
        int Index,
        Source Pointer,
        Source Source,
        string Hex,
        byte Flags,
        byte CameraAndFlags,
        byte PaletteAdd,
        byte FrameBase,
        byte FrameOffset,
        byte TileBase,
        byte ScriptState,
        byte ScriptSelector,
        byte TimerSelector,
        byte TimerState)
    {
        public int Group => Flags & 15;

        [UsedImplicitly] // Serialized by GbcSpritesThps1JsonContext.
        public string InitializationPolicy =>
            "Native 11-byte constructor fields only; unspecified object bytes are not assumed cleared";
    }

    public sealed record ArtRecord(
        int Index,
        Source StoredSource,
        Source? Descriptor,
        Source? BasePointer,
        Source? OffsetPointer,
        Source? DestinationPointer,
        int VramBank,
        ushort VramAddress)
    {
        public int DecodedBytes => StoredSource.Bytes;
        [UsedImplicitly] // Serialized by GbcSpritesThps1JsonContext.
        public int UploadedBytes => StoredSource.Bytes;
        [UsedImplicitly] // Serialized by GbcSpritesThps1JsonContext.
        public string StoredKind => "rawTiles";
        [UsedImplicitly] // Serialized by GbcSpritesThps1JsonContext.
        public string DecodedSha256 => StoredSource.Sha256;
    }

    public sealed record ArtTable(int Index, Source Source, IReadOnlyList<ArtRecord> Records);

    public sealed record Frame(
        int Index,
        string Name,
        int Group,
        int SourceFrameIndex,
        Source PiecePointer,
        PieceTemplate Template,
        ArtRecord Art,
        byte PaletteAdd,
        int MinimumOamOffsetX,
        int MinimumOamOffsetY,
        int PixelWidth,
        int PixelHeight)
    {
        [UsedImplicitly] // Serialized by GbcSpritesThps1JsonContext.
        public int PieceFrameAddress => Template.Address;
        public int PixelOriginOffsetX => MinimumOamOffsetX - 8;
        public int PixelOriginOffsetY => MinimumOamOffsetY - 16;
        public int ObjectAnchorX => -PixelOriginOffsetX;
        public int ObjectAnchorY => -PixelOriginOffsetY;
        [UsedImplicitly] // Serialized by GbcSpritesThps1JsonContext.
        public string CoordinatePolicy => AnchorPolicy;
        public string Identifier => $"group{Group}_frame{SourceFrameIndex:D3}_palette{PaletteAdd}";
    }

    public sealed record FrameLayout(int MinimumOamOffsetX, int MinimumOamOffsetY, int PixelWidth, int PixelHeight)
    {
        public int PixelOriginOffsetX => MinimumOamOffsetX - 8;
        public int PixelOriginOffsetY => MinimumOamOffsetY - 16;
        public int ObjectAnchorX => -PixelOriginOffsetX;
        public int ObjectAnchorY => -PixelOriginOffsetY;
    }

    public sealed record Context(
        int Index,
        string Name,
        int? CharacterIndex,
        int? ArtMode,
        int SpriteKind,
        ArtTable ArtTable,
        IReadOnlyList<Frame> Frames,
        int ClothingCount,
        IReadOnlyList<SourceEvidence> BindingEvidence,
        string BindingPolicy)
    {
        public int FrameCount => Frames.Count;
    }

    public sealed record PaletteVariant(
        int ContextIndex,
        int ClothingIndex,
        Source RawSource,
        string EffectiveSha256,
        string Policy)
    {
        public int Bytes => RawSource.Bytes;
    }

    public sealed record ScriptCommand(byte Opcode, byte? Value, Source Source, string Name);

    public sealed record ScriptClip(
        int Index,
        Source Pointer,
        Source Source,
        IReadOnlyList<ScriptCommand> Commands,
        int WaitUpdateCalls)
    {
        public string ClockPolicy => TimelinePolicy;
    }
}
