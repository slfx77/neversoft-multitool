using Slfx77.Multitool.Core.Media;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Initializer 2's source-bound group-0 frame 6 and its explicit creator context.</summary>
public sealed class GbcThps1Template2SpriteCatalog
{
    public const string SupportedSha256 = GbcThps1SpriteCatalog.SupportedSha256;
    public const int InitializerIndex = 2;
    public const int FrameProgramIndex = 5;
    public const int TransferIndex = 4;
    public const int DestinationAddress = 0x8480;
    public const int CompleteDestinationAddress = 0x8300;
    public const string TileUploadPolicy =
        "ReadTileUpload returns the 64 consumed bytes for VRAM bank 0 at 8480. CompleteTileUpload retains the original transfer-4 source: 448 bytes uploaded to 8300. Preview VRAM outside the consumed range is explicitly zero-filled.";
    public const string VisibilityPolicy =
        "Initializer 2 enables drawing. Script 5 waits eight object updates and clears the object. The two source creator fragments preserve the frame, tile and palette fields; caller owner bounds, allocation, placement and scheduler timing remain external.";
    public const string PalettePolicy =
        "Only fixed palette 6 is source-owned: 04:5911 supplies its eight bytes. ReadPalette returns a 64-byte rendering projection with other slots zero. Full-brightness repacking is preserved; live palette effects remain external.";
    public const string PreviewPolicy =
        "Complete signed source bounds normalize to OAM (8-left, 16-top); source origin remains distinct. Color 0 is transparent. Preview upload contains 64 consumed bytes at VRAM0:8480; the original transfer contains 448 bytes at VRAM0:8300. Pixels are original-code/source-derived, with no native framebuffer or complete controller claim.";

    private readonly Dictionary<Source, byte[]> _sources = [];
    private readonly byte[] _palette = new byte[64];
    private readonly byte[] _oam = new byte[160];

    private GbcThps1Template2SpriteCatalog(byte[] rom, CancellationToken token)
    {
        var evidence = new List<Evidence>();
        foreach (var (role, offset, size) in new (string, int, int)[]
                 {
                     ("initializer2Pointer", 0x91F3, 2), ("initializer2", 0x9269, 11),
                     ("frame6Pointer", 0x8217, 2), ("frame6Pieces", 0x82B1, 11),
                     ("script5Pointer", 0x9483, 2), ("script5", 0x9554, 3),
                     ("caller1", 0x1512D, 26), ("caller2", 0x15F10, 26),
                     ("ownerRelativeObjectSlotSelector", 0x1603A, 17), ("objectSlotPointers", 0x2B3D, 16),
                     ("transfer4", 0x1C034, 6), ("transfer4CompleteUpload", 0x44000, 448),
                     ("frame6Artwork", 0x44180, 64), ("fixedPalette6", 0x11911, 8),
                     ("commonSpriteTransfers", 0x21BE, 25), ("perLevelTransfers", 0x21D7, 33),
                     ("perLevelTransferIds", 0x21F8, 20), ("finalUiTransfer", 0x22CA, 19),
                     ("levelScriptSelector", 0x211B, 21), ("levelScriptPointers", 0x2234, 10),
                     ("gameplayPaletteSetup", 0x2135, 121), ("paletteSelectionPairs", 0x2211, 10),
                     ("palette2Pointer", 0x107B9, 2), ("fixedPaletteCopy", 0x2173, 14),
                     ("fixedPalette4Through7", 0x11901, 32), ("paletteRepack", 0x1071A, 119),
                     ("initializer", 0x3179, 87), ("cgbObjectHelper", 0x80DB, 148),
                     ("mapperSelectAndScratch", 0x8, 7), ("mapperSelectOnly", 0x18, 4)
                 })
        {
            token.ThrowIfCancellationRequested();
            evidence.Add(new Evidence(role, Add(rom, offset, size)));
        }

        Source Owner(string role) => evidence.Single(row => row.Role == role).Source;
        InitializerPointer = Owner("initializer2Pointer");
        InitializerSource = Owner("initializer2");
        FrameProgramPointer = Owner("script5Pointer");
        FrameProgramSource = Owner("script5");
        TileTransfer = Owner("transfer4");
        CompleteTileUpload = Owner("transfer4CompleteUpload");
        TileSource = Owner("frame6Artwork");
        PaletteSource = Owner("fixedPalette6");
        if (U16(rom, InitializerPointer.RomOffset) != InitializerSource.Address ||
            U16(rom, FrameProgramPointer.RomOffset) != FrameProgramSource.Address ||
            U16(rom, 0x8217) != 0x42B1 ||
            !_sources[InitializerSource].AsSpan().SequenceEqual(new byte[] { 0xC0, 0, 6, 6, 0, 1, 0x30, 1, 5, 0, 0 }) ||
            !_sources[FrameProgramSource].AsSpan().SequenceEqual(new byte[] { 2, 8, 14 }) ||
            !_sources[TileTransfer].AsSpan().SequenceEqual(new byte[] { 28, 17, 0, 0x40, 0, 0x83 }))
            throw new InvalidDataException("THPS1 initializer-2 source selection changed");

        FrameProgramCommands = Array.AsReadOnly(new[]
        {
            new ProgramCommand(0x5554, 2, 8, "waitObjectUpdates"),
            new ProgramCommand(0x5556, 14, null, "clearObject")
        });
        var objectPointers = Owner("objectSlotPointers");
        var selectedObjects = Enumerable.Range(0, 4).Select(owner => (int)U16(rom, objectPointers.RomOffset + owner * 4)).ToArray();
        CreatorSites = Array.AsReadOnly(new[]
        {
            new CreatorSite(5, 0x5137, Owner("caller1"), 8, Array.AsReadOnly(selectedObjects)),
            new CreatorSite(5, 0x5F1A, Owner("caller2"), 248, Array.AsReadOnly(selectedObjects))
        });
        var setups = new List<SetupContext>();
        for (var level = 0; level < 5; level++)
        {
            token.ThrowIfCancellationRequested();
            var address = U16(rom, 0x2234 + level * 2);
            if (address != 0x223E + level * 28 || rom[0x2212 + level * 2] != 2)
                throw new InvalidDataException("THPS1 initializer-2 level binding changed");
            var script = Add(rom, address, 28);
            evidence.Add(new Evidence($"level{level}SetupScript", script));
            var transfers = new List<int> { 4, 5, 15, 16 };
            for (var offset = 0; offset < 4; offset++)
            {
                var value = rom[0x21F8 + level * 4 + offset];
                if (value != 0) transfers.Add(value);
            }
            transfers.Add(6);
            setups.Add(new SetupContext(level, script, transfers.AsReadOnly(), 4, 2));
        }
        SetupContexts = setups.AsReadOnly();

        for (var index = 0; index < 4; index++)
        {
            var word = U16(_sources[PaletteSource], index * 2);
            BinaryPrimitives.WriteUInt16LittleEndian(_palette.AsSpan(48 + index * 2), (ushort)(word | ((word >> 8) & 2)));
        }
        var pieces = new List<Piece>();
        var rawFrame = _sources[Owner("frame6Pieces")];
        if (rawFrame[0] != 2) throw new InvalidDataException("THPS1 initializer-2 piece count changed");
        for (var index = 0; index < 2; index++)
        {
            var offset = 1 + index * 5;
            var x = unchecked((sbyte)rawFrame[offset + 1]);
            var y = unchecked((sbyte)rawFrame[offset]);
            var tile = (rawFrame[offset + 2] + 0x30) & 255;
            var attributes = (rawFrame[offset + 3] | rawFrame[offset + 4]) + 6;
            var tileOffset = (tile & 254) * 16 - (DestinationAddress - 0x8000);
            if (attributes != 6 || tileOffset != index * 32)
                throw new InvalidDataException("THPS1 initializer-2 piece lacks complete tile/palette ownership");
            pieces.Add(new Piece(index, x, y, rawFrame[offset + 2], tile, attributes, tileOffset));
        }
        var left = pieces.Min(piece => piece.SourceX);
        var top = pieces.Min(piece => piece.SourceY);
        var bounds = new Bounds(left, top, pieces.Max(piece => piece.SourceX + 8) - left,
            pieces.Max(piece => piece.SourceY + 16) - top);
        if (bounds != new Bounds(-8, -8, 16, 16)) throw new InvalidDataException("THPS1 initializer-2 source bounds changed");
        for (var index = 0; index < 40; index++) _oam[index * 4] = 0xF0;
        foreach (var piece in pieces)
        {
            var offset = piece.Index * 4;
            _oam[offset] = checked((byte)(16 - top + piece.SourceY));
            _oam[offset + 1] = checked((byte)(8 - left + piece.SourceX));
            _oam[offset + 2] = (byte)piece.Tile;
            _oam[offset + 3] = (byte)piece.Attributes;
        }
        Frames = Array.AsReadOnly(new[]
        {
            new Frame(0, 6, 2, 6, 0, 0x30, 6, Owner("frame6Pointer"), Owner("frame6Pieces"), pieces.AsReadOnly(), bounds)
        });
        SourceEvidence = evidence.AsReadOnly();
        Sources = Array.AsReadOnly(_sources.Keys.OrderBy(value => value.RomOffset).ThenBy(value => value.Bytes).ToArray());
        if (Sources.Count != 35) throw new InvalidDataException("THPS1 initializer-2 source census changed");
        token.ThrowIfCancellationRequested();
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Frame> Frames { get; }
    public IReadOnlyList<Source> Sources { get; }
    public IReadOnlyList<Evidence> SourceEvidence { get; }
    public IReadOnlyList<SetupContext> SetupContexts { get; }
    public IReadOnlyList<CreatorSite> CreatorSites { get; }
    public IReadOnlyList<ProgramCommand> FrameProgramCommands { get; }
    public Source InitializerPointer { get; }
    public Source InitializerSource { get; }
    public Source FrameProgramPointer { get; }
    public Source FrameProgramSource { get; }
    public Source TileTransfer { get; }
    public Source CompleteTileUpload { get; }
    public Source TileSource { get; }
    public Source PaletteSource { get; }

    public static GbcThps1Template2SpriteCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 1048576) throw new InvalidDataException("Unsupported THPS1 initializer-2 cartridge extent");
        var snapshot = rom.ToArray();
        if (Hash(snapshot) != SupportedSha256) throw new InvalidDataException("Unverified THPS1 initializer-2 cartridge identity");
        return new GbcThps1Template2SpriteCatalog(snapshot, token);
    }

    public Frame GetFrame(int frameIndex) => frameIndex == 6 ? Frames[0]
        : throw new ArgumentOutOfRangeException(nameof(frameIndex), "Only initializer-2 group-0 frame 6 is source-bound");
    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var raw) ? (byte[])raw.Clone()
            : throw new ArgumentException("Source is not owned by this initializer-2 sprite catalog", nameof(source));
    }
    public byte[] ReadPalette() => (byte[])_palette.Clone();
    public byte[] ReadRawPalette() => ReadSource(PaletteSource);
    public byte[] ReadTileUpload() => ReadSource(TileSource);
    public byte[] ReadNormalizedOam(int frameIndex)
    {
        GetFrame(frameIndex);
        return (byte[])_oam.Clone();
    }
    public DecodedImage RenderFrame(int frameIndex, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var frame = GetFrame(frameIndex);
        var vram = new byte[16384];
        _sources[TileSource].CopyTo(vram, DestinationAddress - 0x8000);
        var plane = GbcSpritePlane.Render(_oam, vram, _palette, token);
        var outputPixels = new byte[checked((frame.PreviewWidth) * (frame.PreviewHeight) * 4)];
        var output = new DecodedImage(frame.PreviewWidth, frame.PreviewHeight, outputPixels);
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
            throw new InvalidDataException("THPS1 initializer-2 source leaves its ROM bank");
        var bank = offset / 16384;
        var result = new Source(bank, bank == 0 ? offset : 0x4000 + offset % 16384, offset, count, Hash(rom.AsSpan(offset, count)));
        _sources.TryAdd(result, rom.AsSpan(offset, count).ToArray());
        return result;
    }
    private static ushort U16(ReadOnlySpan<byte> raw, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(raw[offset..]);
    private static string Hash(ReadOnlySpan<byte> raw) => Convert.ToHexStringLower(SHA256.HashData(raw));

    public sealed record Source(int Bank, int Address, int RomOffset, int Bytes, string Sha256);
    public sealed record Evidence(string Role, Source Source);
    public sealed record SetupContext(int Level, Source Script, IReadOnlyList<int> OrderedTransfers, int FinalTileOwner, int ObjPaletteSelector);
    public sealed record CreatorSite(int Bank, int CallAddress, Source Fragment, int ObjectByte31Value, IReadOnlyList<int> BoundedOwnerObjects);
    public sealed record ProgramCommand(int Address, int Opcode, int? Operand, string Name);
    public sealed record Piece(int Index, int SourceX, int SourceY, int StoredTile, int Tile, int Attributes, int TileOffsetWithinUpload);
    public sealed record Bounds(int Left, int Top, int Width, int Height)
    {
        public int SourceAnchorX => -Left;
        public int SourceAnchorY => -Top;
    }
    public sealed record Frame(int Group, int FrameIndex, int InitializerIndex, int FrameBase, int FrameOffset,
        int TileAddend, int PaletteAddend, Source Pointer, Source PieceSource, IReadOnlyList<Piece> Pieces, Bounds SourceBounds)
    {
        public int PieceCount => Pieces.Count;
        public int PreviewOamX => 8 - SourceBounds.Left;
        public int PreviewOamY => 16 - SourceBounds.Top;
        public int PreviewWidth => SourceBounds.Width;
        public int PreviewHeight => SourceBounds.Height;
    }
}
