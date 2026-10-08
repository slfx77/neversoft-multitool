using System.Buffers.Binary;
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Authored THPS2 skater frames bound by native art consumer 2502..2610 and
///     piece assembler 008:4000..41C6. Other object templates and animation
///     bytecode remain source metadata. No game controller or timeline is run.
///     Source/native evidence: tools/research/gbc/THPS2-SPRITES.md.
/// </summary>
public sealed class GbcThps2SpriteCatalog
{
    public const string SupportedSha256 = GbcThps2ScreenCatalog.SupportedSha256;
    public const int ContextCount = 52;
    public const int BodyFrameCount = 5275;
    public const int ClothingCount = 3;

    public const string RasterPolicy =
        "Authored transparent 32x32 skater frame, source piece order and per-piece flips, lower OAM index priority, color zero transparent, raw source OBJ palette and explicit clothing 0..2. Original coordinate anchor retained; no world position, camera, live actor flags, background priority or timeline scheduling inferred";

    public const string AnchorPolicy =
        "PixelOriginOffset is the canvas origin relative to the untransformed native object coordinate, including hardware OAM offsets X=8/Y=16. ObjectAnchor is that coordinate's position in the canvas and may lie outside it; neither value is a game world position";

    public const string HistoryPolicy =
        "Native sprite mode clears only history 0000..01FF; every source pre-write read outside that clear is in boot-zero seed 07DC..07ED, untouched by this 512-byte output schedule. Other live WRAM writes are outside this authored asset catalog";

    public const string TimelinePolicy =
        "Raw source script graph and dispatch metadata only; actor controllers, physics, asynchronous art service, sound effects and timed playback are not simulated";

    private static readonly (string Name, int? Operands)[] CommandSchema =
    [
        ("stop", 0), ("wait", 1), ("call", 2), ("return", 0), ("jump", 2), ("loopBegin", 1),
        ("loopEnd", 0), ("deleteObject", 0), ("timedVelocityY", 3), ("timedVelocityX", 3),
        ("timedVelocityXY", 5), ("stopVelocity", 0), ("setFrame", 1), ("incrementFrame", 0),
        ("decrementFrame", 0), ("xorFlags", 1), ("toggleVisible", 0), ("selectFrameProgram", 1),
        ("selectMovementCallback", 1), ("addY16", 2), ("addX16", 2), ("submitTransfer", 1),
        ("setFrameBase", 1), ("requestSkaterArt", 1), ("setObject22", 1), ("setObject10", 1),
        ("requestSound", 1), ("clearVelocityYHigh", 0), ("show", 0), ("hide", 0),
        ("soundIfVisible", 1), ("nullDispatch", null), ("setPaletteAddend", 1),
        ("setSkaterArtMode", 1), ("flashObjectPalette", 0), ("restoreObjectPalette", 0),
        ("selectFrameProgramFromFrame", 1)
    ];

    private readonly Dictionary<int, byte[]> _decodedArt = [];
    private readonly Dictionary<int, byte[]> _paletteBytes = [];

    private readonly byte[] _rom;
    private readonly HashSet<Source> _sources = [];

    private GbcThps2SpriteCatalog(byte[] rom, CancellationToken token)
    {
        _rom = rom;
        var sourceTables = new List<SourceTable>
        {
            Table("artRoots", 0x1C000, 2, 52), Table("pieceRoots", 0x201C7, 2, 18),
            Table("skinPalettes", 0x1116C, 16, 13), Table("sharedObjectPalettes", 0x1123C, 8, 6),
            Table("clothingWords", 0x1126C, 8, 13), Table("scriptRoots", 0xCC3E, 2, 248),
            Table("commandDispatch", 0x2A5C, 2, 37)
        };
        var artTables = BuildArtTables(token);
        ArtTables = Array.AsReadOnly(artTables);
        sourceTables.AddRange(artTables.Select(table => new SourceTable($"artTable_{table.Address:x4}",
            table.Source, 4, table.Records.Count)));
        var templates = new SortedDictionary<ushort, PieceTemplate>();
        var templateTables = BuildTemplateTables(templates);
        TemplateTables = Array.AsReadOnly(templateTables);
        Templates = Array.AsReadOnly(templates.Values.ToArray());
        sourceTables.AddRange(templateTables.Select(table => new SourceTable($"pieceTable_{table.Kind:D2}",
            table.Source, 2, table.References.Count)));
        SourceTables = sourceTables.AsReadOnly();

        var byAddress = artTables.ToDictionary(table => table.Address);
        var contexts = new Context[ContextCount];
        for (var index = 0; index < contexts.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var character = index / 4;
            var mode = index % 4;
            var kind = mode < 3 ? mode + 2 : character + 5;
            var pointer = At(0x1C000 + index * 2, 2);
            var artTable = byAddress[U16(pointer.RomOffset)];
            var references = templateTables[kind].References;
            if (artTable.Records.Count > references.Count)
            {
                throw new InvalidDataException("THPS2 skater art exceeds its piece-pointer table");
            }

            var frames = new Frame[artTable.Records.Count];
            for (var frame = 0; frame < frames.Length; frame++)
            {
                var reference = references[frame];
                var template = reference.Template ??
                               throw new InvalidDataException("Runtime frame cannot own source skater art");
                if (template.Pieces.Count != 16 || template.Pieces.Any(piece =>
                        piece.Tile > 30 || (piece.Tile & 1) != 0 || ((piece.XorFlags | piece.OrFlags) & 0x88) != 0))
                {
                    throw new InvalidDataException("Unexpected THPS2 skater piece layout");
                }

                var minX = (int)template.Pieces.Min(piece => piece.X);
                var minY = (int)template.Pieces.Min(piece => piece.Y);
                if (template.Pieces.Max(piece => piece.X + 8) - minX != 32
                    || template.Pieces.Max(piece => piece.Y + 16) - minY != 32)
                {
                    throw new InvalidDataException("THPS2 source skater canvas is not 32x32");
                }

                frames[frame] = new Frame(frame, $"frame_{frame:D3}", reference.Pointer, template,
                    artTable.Records[frame], minX, minY);
            }

            contexts[index] = new Context(index, $"character_{character:D2}_mode_{mode}", character, mode, kind,
                pointer, artTable, Array.AsReadOnly(frames));
        }

        if (contexts.Sum(context => context.FrameCount) != BodyFrameCount)
        {
            throw new InvalidDataException("Unexpected THPS2 source body-frame census");
        }

        Contexts = Array.AsReadOnly(contexts);

        var palettes = new List<PaletteVariant>();
        var unboundWords = new List<UnboundPaletteWord>();
        for (var character = 0; character < 13; character++)
        {
            var skin = At(0x1116C + character * 16, 16);
            var shared = At(0x1123C, 48);
            for (var clothing = 0; clothing < ClothingCount; clothing++)
            {
                var word = At(0x1126C + character * 8 + clothing * 2, 2);
                var bytes = new byte[64];
                rom.AsSpan(skin.RomOffset, 16).CopyTo(bytes);
                rom.AsSpan(shared.RomOffset, 48).CopyTo(bytes.AsSpan(16));
                rom.AsSpan(word.RomOffset, 2).CopyTo(bytes.AsSpan(14));
                _paletteBytes.Add(character * ClothingCount + clothing, bytes);
                palettes.Add(new PaletteVariant(character, clothing, skin, shared, word, Hash(bytes)));
            }

            var fourth = At(0x1126C + character * 8 + 6, 2);
            unboundWords.Add(new UnboundPaletteWord(character, fourth, U16(fourth.RomOffset)));
        }

        Palettes = palettes.AsReadOnly();
        UnboundPaletteWords = unboundWords.AsReadOnly();
        var (roots, commands, handlers) = BuildScripts(token);
        ScriptRoots = Array.AsReadOnly(roots);
        ScriptCommands = Array.AsReadOnly(commands);
        CommandHandlers = Array.AsReadOnly(handlers);
        Evidence = Array.AsReadOnly<SourceEvidence>(
        [
            new SourceEvidence("spriteAssembler", At(0x20000, 0x1C7)),
            new SourceEvidence("artConsumerAndTemplateBinding", At(0x2502, 0x2611 - 0x2502)),
            new SourceEvidence("paletteComposition", At(0x1CEA, 0x1D35 - 0x1CEA)),
            new SourceEvidence("clothingSelectorDomain", At(0x19DDC, 0x19E24 - 0x19DDC)),
            new SourceEvidence("spriteHistoryInitialization", At(0x32C8, 0x3325 - 0x32C8)),
            new SourceEvidence("spriteTokenDecoder", At(0x3325, 0x3408 - 0x3325)),
            new SourceEvidence("animationDispatch", At(0x27B6, 0x27E9 - 0x27B6))
        ]);
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Context> Contexts { get; }
    public IReadOnlyList<ArtTable> ArtTables { get; }
    public IReadOnlyList<TemplateTable> TemplateTables { get; }
    public IReadOnlyList<PieceTemplate> Templates { get; }
    public IReadOnlyList<PaletteVariant> Palettes { get; }
    public IReadOnlyList<UnboundPaletteWord> UnboundPaletteWords { get; }
    public IReadOnlyList<SourceTable> SourceTables { get; }
    public IReadOnlyList<SourceEvidence> Evidence { get; }
    public IReadOnlyList<ScriptRoot> ScriptRoots { get; }
    public IReadOnlyList<ScriptCommand> ScriptCommands { get; }
    public IReadOnlyList<CommandHandler> CommandHandlers { get; }

    public static bool IsSupported(ReadOnlySpan<byte> rom)
    {
        return GbcThps2ScreenCatalog.IsSupported(rom);
    }

    public static GbcThps2SpriteCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 2097152)
        {
            throw new InvalidDataException("Unsupported THPS2 GBC cartridge extent");
        }

        var snapshot = rom.ToArray();
        if (!IsSupported(snapshot))
        {
            throw new InvalidDataException("Unverified THPS2 GBC cartridge identity");
        }

        GbcCartridgeHeader.Read(snapshot);
        return new GbcThps2SpriteCatalog(snapshot, token);
    }

    public Image<Rgba32> RenderFrame(int contextIndex, int frameIndex, int clothingIndex = 0,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var frame = GetFrame(contextIndex, frameIndex);
        var art = _decodedArt[frame.Art.Descriptor.RomOffset];
        var palette = GetPaletteBytes(Contexts[contextIndex].CharacterIndex, clothingIndex);
        return RenderBody(frame, art, palette, token);
    }

    /// <summary>
    ///     Renders the selected authored body template using explicit VRAM and hardware OBJ palette bytes.
    ///     All verified body templates use bank zero, tiles 0..31. Geometry selection does not imply that
    ///     its matching artwork has been submitted. Live object flags, OAM assembly and timing are separate.
    /// </summary>
    public Image<Rgba32> RenderFrameFromVram(int contextIndex, int frameIndex, ReadOnlySpan<byte> vram,
        ReadOnlySpan<byte> objectPalettes, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (vram.Length != GbcThps2SpriteArtService.VramBytes)
        {
            throw new ArgumentException("Rendering requires both complete 8 KiB VRAM banks", nameof(vram));
        }

        if (objectPalettes.Length != 64)
        {
            throw new ArgumentException("Rendering requires all 64 hardware OBJ palette bytes", nameof(objectPalettes));
        }

        return RenderBody(GetFrame(contextIndex, frameIndex), vram[..512], objectPalettes, token);
    }

    private static Image<Rgba32> RenderBody(Frame frame, ReadOnlySpan<byte> art, ReadOnlySpan<byte> palette,
        CancellationToken token)
    {
        var image = new Image<Rgba32>(32, 32);
        try
        {
            Span<byte> indices = stackalloc byte[128];
            Span<Rgba32> colors = stackalloc Rgba32[32];
            for (var color = 0; color < colors.Length; color++)
            {
                colors[color] =
                    GbcGraphics.DecodeColor(BinaryPrimitives.ReadUInt16LittleEndian(palette.Slice(color * 2, 2)));
            }

            for (var index = frame.Template.Pieces.Count - 1; index >= 0; index--)
            {
                token.ThrowIfCancellationRequested();
                var piece = frame.Template.Pieces[index];
                var flags = piece.XorFlags | piece.OrFlags;
                GbcGraphics.DecodeTile(art.Slice(piece.Tile * 16, 16), indices[..64]);
                GbcGraphics.DecodeTile(art.Slice((piece.Tile + 1) * 16, 16), indices[64..]);
                for (var y = 0; y < 16; y++)
                {
                    for (var x = 0; x < 8; x++)
                    {
                        var sy = (flags & 64) != 0 ? 15 - y : y;
                        var sx = (flags & 32) != 0 ? 7 - x : x;
                        var color = indices[sy * 8 + sx];
                        if (color == 0)
                        {
                            continue;
                        }

                        image[piece.X - frame.MinimumOamOffsetX + x, piece.Y - frame.MinimumOamOffsetY + y]
                        = colors[(flags & 7) * 4 + color];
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

    public byte[] ReadArtDescriptor(int contextIndex, int frameIndex)
    {
        return ReadSource(GetFrame(contextIndex, frameIndex).Art.Descriptor);
    }

    /// <summary>Raw 512-byte tiles or the compressed frame's exact token stream; the four-byte compressed header is separate.</summary>
    public byte[] ReadStoredArt(int contextIndex, int frameIndex)
    {
        return ReadSource(GetFrame(contextIndex, frameIndex).Art.StoredSource);
    }

    public byte[] ReadCompressedHeader(int contextIndex, int frameIndex)
    {
        return ReadSource(
            GetFrame(contextIndex, frameIndex).Art.CompressedHeader ??
            throw new InvalidOperationException("Raw THPS2 art has no compressed header"));
    }

    public byte[] ReadDecodedArt(int contextIndex, int frameIndex)
    {
        return (byte[])_decodedArt[GetFrame(contextIndex, frameIndex).Art.Descriptor.RomOffset].Clone();
    }

    public byte[] ReadPieceFrame(int contextIndex, int frameIndex)
    {
        return ReadSource(GetFrame(contextIndex, frameIndex).Template.Source);
    }

    public byte[] ReadPalette(int characterIndex, int clothingIndex = 0)
    {
        return (byte[])GetPaletteBytes(characterIndex, clothingIndex).Clone();
    }

    /// <summary>Returns a copy of a source region already registered by this catalog; arbitrary ROM spans are rejected.</summary>
    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!_sources.Contains(source))
        {
            throw new ArgumentException("Source does not belong to this THPS2 sprite catalog", nameof(source));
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

    private byte[] GetPaletteBytes(int characterIndex, int clothingIndex)
    {
        if ((uint)characterIndex >= 13)
        {
            throw new ArgumentOutOfRangeException(nameof(characterIndex));
        }

        if ((uint)clothingIndex >= ClothingCount)
        {
            throw new ArgumentOutOfRangeException(nameof(clothingIndex));
        }

        return _paletteBytes[characterIndex * ClothingCount + clothingIndex];
    }

    private ArtTable[] BuildArtTables(CancellationToken token)
    {
        var starts = Enumerable.Range(0, 52).Select(index => U16(0x1C000 + index * 2)).Distinct().Order().ToArray();
        if (starts.Length != 34 || starts[0] != 0x4068)
        {
            throw new InvalidDataException("Unexpected THPS2 art table roots");
        }

        var tables = new ArtTable[starts.Length];
        for (var tableIndex = 0; tableIndex < starts.Length; tableIndex++)
        {
            var start = starts[tableIndex];
            var end = tableIndex + 1 == starts.Length ? 0x71EC : starts[tableIndex + 1];
            if (end <= start || (end - start) % 4 != 0)
            {
                throw new InvalidDataException("Invalid THPS2 art table extent");
            }

            var source = At(0x18000 + start, end - start);
            var records = new ArtRecord[source.Bytes / 4];
            for (var index = 0; index < records.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var descriptor = At(source.RomOffset + index * 4, 4);
                var at = descriptor.RomOffset;
                var tileCount = _rom[at];
                var bank = _rom[at + 1];
                var address = U16(at + 2);
                Source stored;
                Source? header = null;
                ushort relative = 0, declared = 0;
                var seedReads = 0;
                byte[] decoded;
                if (tileCount == 32)
                {
                    stored = Far(bank, address, 512);
                    decoded = _rom.AsSpan(stored.RomOffset, 512).ToArray();
                }
                else if (tileCount == 0)
                {
                    header = Far(bank, address, 4);
                    relative = U16(header.RomOffset);
                    declared = U16(header.RomOffset + 2);
                    if (relative < 4)
                    {
                        throw new InvalidDataException("THPS2 sprite tokens overlap their frame header");
                    }

                    stored = Far(bank, address + relative, declared);
                    (decoded, seedReads) = DecodeSpriteTokens(_rom.AsSpan(stored.RomOffset, stored.Bytes), token);
                }
                else
                {
                    throw new InvalidDataException("Unexpected THPS2 sprite tile count");
                }

                _decodedArt.Add(at, decoded);
                records[index] = new ArtRecord(index, descriptor, Convert.ToHexStringLower(_rom.AsSpan(at, 4)),
                    tileCount,
                    bank, address, stored, header, relative, declared, Hash(decoded), seedReads);
            }

            tables[tableIndex] = new ArtTable(tableIndex, start, source, Array.AsReadOnly(records));
        }

        if (tables.Sum(table => table.Records.Count(record => record.IsCompressed)) != 1693
            || tables.Sum(table => table.Records.Count(record => !record.IsCompressed)) != 1476)
        {
            throw new InvalidDataException("Unexpected THPS2 raw/compressed art census");
        }

        return tables;
    }

    private TemplateTable[] BuildTemplateTables(SortedDictionary<ushort, PieceTemplate> templates)
    {
        var roots = Enumerable.Range(0, 18).Select(index => U16(0x201C7 + index * 2)).ToArray();
        var tables = new TemplateTable[18];
        for (var kind = 0; kind < tables.Length; kind++)
        {
            var start = roots[kind];
            var end = kind switch
            {
                0 => 0x46BF,
                1 => 0x49FB,
                17 => 0x68D5,
                _ => roots[kind + 1]
            };
            if (end <= start || (end - start) % 2 != 0)
            {
                throw new InvalidDataException("Invalid THPS2 piece table extent");
            }

            var source = Far(8, start, end - start);
            var references = new TemplateReference[source.Bytes / 2];
            for (var index = 0; index < references.Length; index++)
            {
                var pointer = At(source.RomOffset + index * 2, 2);
                var address = U16(pointer.RomOffset);
                if (address >= 0x8000)
                {
                    if (kind != 0 || index != 12 || address != 0xC402)
                    {
                        throw new InvalidDataException("Unexpected runtime THPS2 piece pointer");
                    }

                    references[index] =
                        new TemplateReference(index, pointer, address, "runtimeFrame; metadata only", null);
                    continue;
                }

                if (!templates.TryGetValue(address, out var template))
                {
                    var countSource = Far(8, address, 1);
                    var count = _rom[countSource.RomOffset];
                    if (count > 40)
                    {
                        throw new InvalidDataException("THPS2 piece frame exceeds hardware OAM capacity");
                    }

                    var templateSource = Far(8, address, 1 + count * 5);
                    var pieces = new Piece[count];
                    for (var piece = 0; piece < count; piece++)
                    {
                        var at = templateSource.RomOffset + 1 + piece * 5;
                        pieces[piece] = new Piece(unchecked((sbyte)_rom[at]), unchecked((sbyte)_rom[at + 1]),
                            _rom[at + 2], _rom[at + 3], _rom[at + 4]);
                    }

                    template = new PieceTemplate(address, templateSource, Array.AsReadOnly(pieces));
                    templates.Add(address, template);
                }

                string status;
                if (kind < 2)
                {
                    status = "ROM template; generic art ownership unresolved";
                }
                else if (kind == 8 && index == 56)
                {
                    status = "ROM template; no corresponding source art record";
                }
                else
                {
                    status = "source-bound skater template";
                }
                references[index] = new TemplateReference(index, pointer, address, status, template);
            }

            tables[kind] = new TemplateTable(kind, At(0x201C7 + kind * 2, 2), source, Array.AsReadOnly(references));
        }

        if (templates.Count != 132 || tables.Sum(table => table.References.Count) != 1187)
        {
            throw new InvalidDataException("Unexpected THPS2 piece template census");
        }

        return tables;
    }

    private (ScriptRoot[], ScriptCommand[], CommandHandler[]) BuildScripts(CancellationToken token)
    {
        var roots = Enumerable.Range(0, 248).Select(index =>
            new ScriptRoot(index, At(0xCC3E + index * 2, 2), U16(0xCC3E + index * 2))).ToArray();
        var pending = new Stack<ushort>(roots.Where(root => !root.IsNull).Select(root => root.Address));
        var commands = new SortedDictionary<ushort, ScriptCommand>();
        while (pending.TryPop(out var address))
        {
            token.ThrowIfCancellationRequested();
            if (commands.ContainsKey(address))
            {
                continue;
            }

            if (address is < 0x4E2E or >= 0x5E94)
            {
                throw new InvalidDataException("THPS2 script escaped its proven bytecode region");
            }

            var at = 0x8000 + address;
            var opcode = _rom[at];
            if ((opcode & 1) != 0 || opcode >= CommandSchema.Length * 2)
            {
                throw new InvalidDataException("Unknown THPS2 animation opcode");
            }

            var (name, operands) = CommandSchema[opcode / 2];
            if (operands is null || address + operands.Value + 1 > 0x5E94)
            {
                throw new InvalidDataException("Null or truncated THPS2 animation command");
            }

            var targets = new List<ushort>();
            if (opcode is 4 or 8)
            {
                targets.Add(U16(at + 1));
            }

            if (opcode is not (0 or 6 or 8 or 14))
            {
                targets.Add((ushort)(address + operands.Value + 1));
            }

            commands.Add(address,
                new ScriptCommand(address, opcode, name, At(at, operands.Value + 1), targets.AsReadOnly()));
            foreach (var target in targets)
            {
                pending.Push(target);
            }
        }

        if (roots.Count(root => root.IsNull) != 9 || commands.Count != 2191)
        {
            throw new InvalidDataException("Unexpected THPS2 script census");
        }

        var observed = commands.Values.Select(command => command.Opcode).ToHashSet();
        var handlers = CommandSchema.Select((command, index) => new CommandHandler((byte)(index * 2),
            command.Name, command.Operands, U16(0x2A5C + index * 2), At(0x2A5C + index * 2, 2),
            observed.Contains((byte)(index * 2)))).ToArray();
        return (roots, commands.Values.ToArray(), handlers);
    }

    private static (byte[] Data, int SeedReads) DecodeSpriteTokens(ReadOnlySpan<byte> source, CancellationToken token)
    {
        var history = new byte[2048];
        var initialized = new bool[2048];
        Array.Fill(initialized, true, 0, 512);
        var output = new byte[512];
        int cursor = 0x7EE, at = 0, written = 0, bits = 0, flags = 0, seedReads = 0;
        while (written < output.Length)
        {
            token.ThrowIfCancellationRequested();
            if (bits == 0)
            {
                flags = TokenByte(source, ref at);
                bits = 8;
            }

            if ((flags & 1) != 0)
            {
                var value = TokenByte(source, ref at);
                output[written++] = value;
                history[cursor] = value;
                initialized[cursor] = true;
                cursor = (cursor + 1) & 0x7FF;
            }
            else
            {
                var low = TokenByte(source, ref at);
                var high = TokenByte(source, ref at);
                var from = (((high & 0xF0) << 4) | low) & 0x7FF;
                var length = (high & 15) + 3;
                if (written + length > output.Length)
                {
                    throw new InvalidDataException("THPS2 sprite token overshoots its 512-byte frame");
                }

                for (var index = 0; index < length; index++)
                {
                    var read = (from + index) & 0x7FF;
                    if (!initialized[read])
                    {
                        if (read is < 0x7DC or >= 0x7EE)
                        {
                            throw new InvalidDataException("THPS2 sprite requires unproven live history bytes");
                        }

                        seedReads++;
                    }

                    var value = history[read];
                    output[written++] = value;
                    history[cursor] = value;
                    initialized[cursor] = true;
                    cursor = (cursor + 1) & 0x7FF;
                }
            }

            flags >>= 1;
            bits--;
        }

        if (at != source.Length)
        {
            throw new InvalidDataException("THPS2 sprite stored extent differs from native token consumption");
        }

        return (output, seedReads);
    }

    private static byte TokenByte(ReadOnlySpan<byte> source, ref int at)
    {
        if ((uint)at >= source.Length)
        {
            throw new InvalidDataException("Truncated THPS2 sprite token stream");
        }

        return source[at++];
    }

    private SourceTable Table(string role, int offset, int recordBytes, int count)
    {
        return new SourceTable(role, At(offset, recordBytes * count), recordBytes, count);
    }

    private Source Far(int bank, int address, int bytes)
    {
        if (bank is < 1 or > 127 || address is < 0x4000 or >= 0x8000 || bytes <= 0 || (long)address + bytes > 0x8000)
        {
            throw new InvalidDataException("THPS2 sprite source crosses its selected ROM bank");
        }

        return At(bank * 16384 + address - 0x4000, bytes);
    }

    private Source At(int offset, int bytes)
    {
        if (offset < 0 || bytes <= 0 || (long)offset + bytes > _rom.Length ||
            offset / 16384 != (offset + bytes - 1) / 16384)
        {
            throw new InvalidDataException("THPS2 sprite source has an invalid extent");
        }

        var bank = offset / 16384;
        var address = offset % 16384 + (bank == 0 ? 0 : 0x4000);
        var source = new Source((byte)bank, (ushort)address, offset, bytes, Hash(_rom.AsSpan(offset, bytes)));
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

    public sealed record TemplateReference(
        int Index,
        Source Pointer,
        ushort Address,
        string Status,
        PieceTemplate? Template);

    public sealed record TemplateTable(
        int Kind,
        Source RootPointer,
        Source Source,
        IReadOnlyList<TemplateReference> References);

    public sealed record ArtRecord(
        int Index,
        Source Descriptor,
        string DescriptorHex,
        byte TileCount,
        byte Bank,
        ushort Address,
        Source StoredSource,
        Source? CompressedHeader,
        ushort RelativeTokenOffset,
        ushort DeclaredStoredBytes,
        string DecodedSha256,
        int BootZeroSeedReadCount)
    {
        public bool IsCompressed => CompressedHeader is not null;
        public string StoredKind => IsCompressed ? "compressedTokens" : "rawTiles";
        public int DecodedBytes => 512;
        public int UploadedBytes => 512;
        public int VramBank => 0;
        public ushort VramAddress => 0x8000;
        public string CompressionPolicy => IsCompressed ? HistoryPolicy : "Raw source tiles";
    }

    public sealed record ArtTable(
        int Index,
        ushort Address,
        Source Source,
        IReadOnlyList<ArtRecord> Records);

    public sealed record Frame(
        int Index,
        string Name,
        Source PiecePointer,
        PieceTemplate Template,
        ArtRecord Art,
        int MinimumOamOffsetX,
        int MinimumOamOffsetY)
    {
        public int PixelWidth => 32;
        public int PixelHeight => 32;
        public int PieceFrameAddress => Template.Address;
        public int PixelOriginOffsetX => MinimumOamOffsetX - 8;
        public int PixelOriginOffsetY => MinimumOamOffsetY - 16;
        public int ObjectAnchorX => -PixelOriginOffsetX;
        public int ObjectAnchorY => -PixelOriginOffsetY;
    }

    public sealed record Context(
        int Index,
        string Name,
        int CharacterIndex,
        int ArtMode,
        int SpriteKind,
        Source ArtRootPointer,
        ArtTable ArtTable,
        IReadOnlyList<Frame> Frames)
    {
        public int FrameCount => Frames.Count;
    }

    public sealed record PaletteVariant(
        int CharacterIndex,
        int ClothingIndex,
        Source Skin,
        Source Shared,
        Source ClothingWord,
        string Sha256)
    {
        public int Bytes => 64;
        public int ReplacementOffset => 14;
        public string AvailabilityPolicy => "Source clothing values 0..2; native unlock flags may hide values 1 and 2";
    }

    public sealed record UnboundPaletteWord(int CharacterIndex, Source Source, ushort Value)
    {
        public string Status => "Fourth stored word; not a source-selectable clothing variant";
    }

    public sealed record ScriptRoot(int Index, Source Pointer, ushort Address)
    {
        public bool IsNull => Address == 0;
        public string Status => IsNull ? "nullScript" : "sourceScript; no gameplay scheduling inferred";
    }

    public sealed record ScriptCommand(
        ushort Address,
        byte Opcode,
        string Name,
        Source Source,
        IReadOnlyList<ushort> StaticTargets);

    public sealed record CommandHandler(
        byte Opcode,
        string Name,
        int? OperandBytes,
        ushort HandlerAddress,
        Source Pointer,
        bool ObservedInSourceScripts);
}
