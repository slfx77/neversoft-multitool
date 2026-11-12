using Slfx77.Multitool.Core.Media;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Four group-0 gameplay indicator frames owned by initializer 4 and script 13.</summary>
public sealed class GbcThps1GenericSpriteCatalog
{
    public const string SupportedSha256 = GbcThps1SpriteCatalog.SupportedSha256;
    public const int InitializerIndex = 4;
    public const int FrameProgramIndex = 13;
    public const int TransferIndex = 5;
    public const int DestinationAddress = 0x84C0;
    public const string VisibilityPolicy =
        "Initializer 4 starts with draw enable clear; script 13 toggles visibility and selects group 0 frames 7..10 before clearing the object. Allocation, waits, sounds, game position and controller timing remain external.";
    public const string PalettePolicy =
        "Only palette 7 is source-owned: 04:5919 is copied to C1D0 and uses the full-brightness repack. ReadPalette returns a 64-byte rendering projection with other slots zero; those unreferenced zeros are not a complete game palette or a live fade/effect state.";
    public const string PreviewPolicy =
        "Complete signed piece bounds normalize to OAM (8-left, 16-top), retaining source origin separately. Color 0 is transparent. Six retained observations cover frame 8 only; frames 7, 9 and 10 have source-derived pixels without native framebuffer claims.";
    private readonly Dictionary<Source, byte[]> _sources = [];
    private readonly Dictionary<int, Frame> _frames = [];
    private readonly Dictionary<int, byte[]> _oam = [];
    private readonly byte[] _palette = new byte[64];

    private GbcThps1GenericSpriteCatalog(byte[] rom, CancellationToken token)
    {
        var evidence = new List<Evidence>();
        foreach (var (role, offset, size) in new (string, int, int)[]
                 {
                     ("controllerStateSelector", 0x14018, 0x17), ("controllerTemplate4Creator", 0x1406D, 0x16),
                     ("controllerFrame3CompletionGate", 0x14083, 0xE), ("controllerEnable", 0x1E8A, 0x19),
                     ("allocator", 0x314A, 0x2F), ("initializer", 0x3179, 0x57),
                     ("initializerPointer", 0x91F7, 2), ("initializer4", 0x927F, 11),
                     ("levelScriptSelector", 0x211B, 0x15), ("levelScriptPointers", 0x2234, 10),
                     ("commonSpriteTransfers", 0x21BE, 0x19), ("perLevelTransfers", 0x21D7, 0x21),
                     ("perLevelTransferIds", 0x21F8, 20), ("finalUiTransfer", 0x22CA, 0x13),
                     ("gameplayPaletteSetup", 0x2135, 0x79), ("paletteSelectionPairs", 0x2211, 10),
                     ("palette2Pointer", 0x107B9, 2), ("fixedPaletteCopy", 0x2173, 14),
                     ("fixedPalette4Through7", 0x11901, 32), ("palette7", 0x11919, 8),
                     ("paletteRepack", 0x1071A, 0x77), ("script13Pointer", 0x9493, 2),
                     ("script13", 0x9676, 0x1A), ("frameGroup0Pointer", 0x81FB, 2),
                     ("frameGroup0SelectedPointers", 0x8219, 8), ("cgbObjectHelper", 0x80DB, 0x94),
                     ("spriteTransfer5", 0x1C03A, 6), ("spriteTransfer5Artwork", 0x44520, 320),
                     ("mapperSelectAndScratch", 8, 7), ("mapperSelectOnly", 24, 4)
                 })
        {
            token.ThrowIfCancellationRequested();
            evidence.Add(new Evidence(role, Add(rom, offset, size)));
        }
        InitializerPointer = evidence.Single(row => row.Role == "initializerPointer").Source;
        InitializerSource = evidence.Single(row => row.Role == "initializer4").Source;
        FrameProgramPointer = evidence.Single(row => row.Role == "script13Pointer").Source;
        FrameProgramSource = evidence.Single(row => row.Role == "script13").Source;
        TileTransfer = evidence.Single(row => row.Role == "spriteTransfer5").Source;
        TileSource = evidence.Single(row => row.Role == "spriteTransfer5Artwork").Source;
        PaletteSource = evidence.Single(row => row.Role == "palette7").Source;
        if (U16(rom, 0x91F7) != 0x527F || U16(rom, 0x9493) != 0x5676 || U16(rom, 0x81FB) != 0x420B ||
            !_sources[InitializerSource].AsSpan().SequenceEqual(new byte[] { 0x80, 0, 7, 7, 0, 0, 0x4C, 1, 13, 0, 0 }) ||
            !_sources[TileTransfer].AsSpan().SequenceEqual(new byte[] { 20, 17, 0x20, 0x45, 0xC0, 0x84 }))
            throw new InvalidDataException("THPS1 generic source selection changed");
        var rawPalette = _sources[PaletteSource];
        for (var index = 0; index < 4; index++)
        {
            var word = U16(rawPalette, index * 2);
            BinaryPrimitives.WriteUInt16LittleEndian(_palette.AsSpan(56 + index * 2), (ushort)(word | ((word >> 8) & 2)));
        }

        var setups = new List<SetupContext>();
        for (var level = 0; level < 5; level++)
        {
            token.ThrowIfCancellationRequested();
            var address = U16(rom, 0x2234 + level * 2);
            if (address != 0x223E + level * 28 || rom[0x2212 + level * 2] != 2)
                throw new InvalidDataException("THPS1 generic level binding changed");
            var script = Add(rom, address, 28);
            evidence.Add(new Evidence($"level{level}SetupScript", script));
            var transfers = new List<int> { 4, 5, 15, 16 };
            for (var offset = 0; offset < 4; offset++)
            {
                var value = rom[0x21F8 + level * 4 + offset];
                if (value != 0) transfers.Add(value);
            }
            transfers.Add(6);
            setups.Add(new SetupContext(level, script, transfers.AsReadOnly(), 5, 2));
        }
        SetupContexts = setups.AsReadOnly();
        var commands = new List<ProgramCommand>();
        for (var offset = 0; offset < FrameProgramSource.Bytes;)
        {
            var opcode = rom[FrameProgramSource.RomOffset + offset];
            var size = opcode is 2 or 0x18 or 0x34 ? 2 : 1;
            var name = opcode switch
            {
                2 => "waitObjectUpdates", 0x18 => "setFrameOffset", 0x34 => "requestSound",
                0x20 => "toggleVisible", 0x0E => "clearObject",
                _ => throw new InvalidDataException("THPS1 generic script leaves its bounded command family")
            };
            if (offset > FrameProgramSource.Bytes - size) throw new InvalidDataException("Truncated THPS1 generic script");
            commands.Add(new ProgramCommand(FrameProgramSource.Address + offset, opcode,
                size == 2 ? rom[FrameProgramSource.RomOffset + offset + 1] : null, name));
            offset += size;
        }
        FrameProgramCommands = commands.AsReadOnly();

        var frames = new List<Frame>();
        for (var index = 7; index <= 10; index++)
        {
            token.ThrowIfCancellationRequested();
            var pointer = Add(rom, 0x820B + index * 2, 2);
            var frameAt = 0x4000 + U16(_sources[pointer], 0);
            var count = rom[frameAt];
            if (count != (index == 10 ? 4 : 2)) throw new InvalidDataException("THPS1 generic piece count changed");
            var pieceSource = Add(rom, frameAt, 1 + count * 5);
            var left = int.MaxValue;
            var top = int.MaxValue;
            var right = int.MinValue;
            var bottom = int.MinValue;
            var pieces = new List<Piece>();
            for (var pieceIndex = 0; pieceIndex < count; pieceIndex++)
            {
                var offset = frameAt + 1 + pieceIndex * 5;
                var y = unchecked((sbyte)rom[offset]);
                var x = unchecked((sbyte)rom[offset + 1]);
                var tile = (byte)(rom[offset + 2] + 0x4C);
                var attributes = (rom[offset + 3] | rom[offset + 4]) + 7;
                var tileOffset = (tile & 254) * 16 - 0x4C0;
                if (attributes != 7 || tileOffset < 0 || tileOffset > TileSource.Bytes - 32)
                    throw new InvalidDataException("THPS1 generic piece lacks complete artwork/palette ownership");
                var tileSource = Add(rom, TileSource.RomOffset + tileOffset, 32);
                pieces.Add(new Piece(pieceIndex, x, y, rom[offset + 2], tile, attributes, tileSource));
                left = Math.Min(left, x);top = Math.Min(top, y);
                right = Math.Max(right, x + 8);bottom = Math.Max(bottom, y + 16);
            }
            var bounds = new Bounds(left, top, right - left, bottom - top);
            if (bounds.Width != (index == 10 ? 32 : 16) || bounds.Height != 16)
                throw new InvalidDataException("THPS1 generic source bounds changed");
            var oam = new byte[160];
            for (var i = 0; i < 40; i++) oam[i * 4] = 0xF0;
            foreach (var piece in pieces)
            {
                var offset = piece.Index * 4;
                oam[offset] = checked((byte)(16 - top + piece.SourceY));
                oam[offset + 1] = checked((byte)(8 - left + piece.SourceX));
                oam[offset + 2] = (byte)piece.Tile;
                oam[offset + 3] = (byte)piece.Attributes;
            }
            var frame = new Frame(0, index, 4, 7, index - 7, 0x4C, 7, pointer, pieceSource,
                pieces.AsReadOnly(), bounds, index == 8 ? 6 : 0);
            frames.Add(frame);_frames.Add(index, frame);_oam.Add(index, oam);
        }
        Frames = frames.AsReadOnly();
        SourceEvidence = evidence.AsReadOnly();
        Sources = Array.AsReadOnly(_sources.Keys.OrderBy(value => value.RomOffset).ThenBy(value => value.Bytes).ToArray());
        if (Sources.Count != 53) throw new InvalidDataException("THPS1 generic source census changed");
        token.ThrowIfCancellationRequested();
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Frame> Frames { get; }
    public IReadOnlyList<Source> Sources { get; }
    public IReadOnlyList<Evidence> SourceEvidence { get; }
    public IReadOnlyList<SetupContext> SetupContexts { get; }
    public IReadOnlyList<ProgramCommand> FrameProgramCommands { get; }
    public Source InitializerPointer { get; }
    public Source InitializerSource { get; }
    public Source FrameProgramPointer { get; }
    public Source FrameProgramSource { get; }
    public Source TileTransfer { get; }
    public Source TileSource { get; }
    public Source PaletteSource { get; }

    public static GbcThps1GenericSpriteCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 1048576) throw new InvalidDataException("Unsupported THPS1 generic cartridge extent");
        var snapshot = rom.ToArray();
        if (Hash(snapshot) != SupportedSha256) throw new InvalidDataException("Unverified THPS1 generic cartridge identity");
        return new GbcThps1GenericSpriteCatalog(snapshot, token);
    }

    public Frame GetFrame(int frameIndex) => _frames.TryGetValue(frameIndex, out var frame)
        ? frame : throw new ArgumentOutOfRangeException(nameof(frameIndex), "No group-0 source binding for this frame");
    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var raw) ? (byte[])raw.Clone()
            : throw new ArgumentException("Source is not owned by this generic sprite catalog", nameof(source));
    }
    public byte[] ReadPalette() => (byte[])_palette.Clone();
    public byte[] ReadRawPalette() => ReadSource(PaletteSource);
    public byte[] ReadTileUpload() => ReadSource(TileSource);
    public byte[] ReadNormalizedOam(int frameIndex)
    {
        GetFrame(frameIndex);
        return (byte[])_oam[frameIndex].Clone();
    }
    public DecodedImage RenderFrame(int frameIndex, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var frame = GetFrame(frameIndex);
        var vram = new byte[16384];
        _sources[TileSource].CopyTo(vram, 0x4C0);
        var plane = GbcSpritePlane.Render(_oam[frameIndex], vram, _palette, token);
        var outputPixels = new byte[checked((frame.SourceBounds.Width) * (frame.SourceBounds.Height) * 4)];
        var output = new DecodedImage(frame.SourceBounds.Width, frame.SourceBounds.Height, outputPixels);
        for (var y = 0; y < output.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            plane.Pixels.Span.Slice(y * plane.Width * 4, plane.Width * 4).Slice(0, output.Width * 4)
                .CopyTo(outputPixels.AsSpan(y * output.Width * 4));
        }
        return output;
    }
    private Source Add(byte[] rom, int offset, int count)
    {
        if (offset < 0 || count <= 0 || offset > rom.Length - count || offset / 16384 != (offset + count - 1) / 16384)
            throw new InvalidDataException("THPS1 generic source leaves its ROM bank");
        var bank = offset / 16384;
        var source = new Source(bank, bank == 0 ? offset : 0x4000 + offset % 16384, offset, count, Hash(rom.AsSpan(offset, count)));
        _sources.TryAdd(source, rom.AsSpan(offset, count).ToArray());
        return source;
    }
    private static ushort U16(ReadOnlySpan<byte> raw, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(raw[offset..]);
    private static string Hash(ReadOnlySpan<byte> raw) => Convert.ToHexStringLower(SHA256.HashData(raw));

    public sealed record Source(int Bank, int Address, int RomOffset, int Bytes, string Sha256);
    public sealed record Evidence(string Role, Source Source);
    public sealed record SetupContext(int Level, Source Script, IReadOnlyList<int> OrderedTransfers, int FinalTileOwner, int ObjPaletteSelector);
    public sealed record ProgramCommand(int Address, int Opcode, int? Operand, string Name);
    public sealed record Bounds(int Left, int Top, int Width, int Height)
    {
        public int SourceAnchorX => -Left;
        public int SourceAnchorY => -Top;
    }
    public sealed record Piece(int Index, int SourceX, int SourceY, int StoredTile, int Tile, int Attributes, Source TileSource);
    public sealed record Frame(int Group, int FrameIndex, int InitializerIndex, int FrameBase, int FrameOffset,
        int TileAddend, int PaletteAddend, Source Pointer, Source PieceSource, IReadOnlyList<Piece> Pieces,
        Bounds SourceBounds, int RetainedNativeObservationCount)
    {
        public int PieceCount => Pieces.Count;
        public int PreviewOamX => 8 - SourceBounds.Left;
        public int PreviewOamY => 16 - SourceBounds.Top;
        public int PreviewWidth => SourceBounds.Width;
        public int PreviewHeight => SourceBounds.Height;
    }
}
