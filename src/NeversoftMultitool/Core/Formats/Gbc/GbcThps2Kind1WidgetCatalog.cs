using Slfx77.Multitool.Core.Media;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Two kind-1 widgets owned by THPS2's map-18 display script.</summary>
public sealed class GbcThps2Kind1WidgetCatalog
{
    public const string SupportedSha256 = GbcThps2SpriteCatalog.SupportedSha256;
    public const int PaletteIndex = 22;
    public const string VisibilityPolicy =
        "Source initial fields set object draw enable for first-pool slots8/9. Global renderer enables, fades, subsequent UI positions and native screen timing remain external.";
    public const string InitialFieldsPolicy =
        "Only initializer-owned fields and source UI coordinates are authored initial metadata. The proof's complete object arrays use zero filler in untouched gaps20..26,29..33,38; they are helper fixtures, not captured full post-initializer objects.";
    public const string PreviewPolicy =
        "Normalize the complete signed source box by placing the object at OAM(8-left,16-top); retain that placement separately from authored initial object coordinates. Transparent CGB asset previews do not imply a captured framebuffer.";
    private readonly Dictionary<Source, byte[]> _sources = [];
    private readonly Dictionary<int, Frame> _frames = [];
    private readonly Dictionary<int, byte[]> _oam = [];
    private readonly byte[] _palette;

    private GbcThps2Kind1WidgetCatalog(byte[] rom, CancellationToken token)
    {
        var evidence = new List<Evidence>();
        foreach (var (role, offset, bytes) in new (string, int, int)[]
                 {
                     ("displayScript", 0x1AE1D, 0x2F), ("palettePointer", 0x10754, 2),
                     ("palette", 0x10D14, 64), ("followingMapUpload", 0x1F1EC, 6),
                     ("scriptStarter", 0x1AAB7, 6), ("widgetCreator", 0x1AED6, 0x2D),
                     ("mapUploadAfterWidgets", 0x1AF03, 9), ("initializer", 0x2D37, 0x65),
                     ("drawHelper", 0x200A6, 0x121), ("kind1Root", 0x201C9, 2)
                 })
        {
            token.ThrowIfCancellationRequested();
            evidence.Add(new Evidence(role, Add(rom, offset, bytes)));
        }
        SourceEvidence = evidence.AsReadOnly();
        Palette = evidence.Single(value => value.Role == "palette").Source;
        PalettePointer = evidence.Single(value => value.Role == "palettePointer").Source;
        _palette = _sources[Palette];
        if (U16(rom, 0x201C9) != 0x4943 || U16(rom, 0x10754) != 0x4D14 ||
            !rom.AsSpan(0x1AE3F, 6).SequenceEqual(new byte[] { 0x12, 0xE4, 0xE4, 0xE4, 21, 22 }))
            throw new InvalidDataException("THPS2 widget source selection changed");

        var frames = new List<Frame>();
        foreach (var (index, type, objectAddress, initialY, initialX, transferIndex) in new (int, int, int, int, int, int)[]
                 {
                     (40, 11, 0xC938, 0x2C, 0x34, 55), (39, 12, 0xC95F, 0x5C, 0x20, 87)
                 })
        {
            token.ThrowIfCancellationRequested();
            var initialPointer = Add(rom, 0xCAEC + type * 2, 2);
            var initialSource = Add(rom, 0x8000 + U16(_sources[initialPointer], 0), 11);
            var initial = _sources[initialSource];
            if (initial[0] != 0xC1 || initial[1] != 0 || initial[3] != index || initial[4] != 0 ||
                initial[5] != 0 || initial[7] != 0 || initial[8] != 0 || initial[9] != 0 || initial[10] != 0)
                throw new InvalidDataException("THPS2 widget initializer leaves its proven family");
            var pointer = Add(rom, 0x20943 + index * 2, 2);
            var frameAt = 0x1C000 + U16(_sources[pointer], 0);
            var count = rom[frameAt];
            if (count != (index == 40 ? 2 : 1))
                throw new InvalidDataException("THPS2 widget piece count changed");
            var pieceSource = Add(rom, frameAt, 1 + count * 5);
            var transfer = Add(rom, 0x1F1EC + transferIndex * 6, 6);
            var descriptor = _sources[transfer];
            var uploadCount = descriptor[0] * 16;
            var sourceBank = descriptor[1] & 127;
            var sourceAddress = U16(descriptor, 2);
            var destination = U16(descriptor, 4);
            if ((descriptor[1] & 128) != 0 || sourceAddress is < 0x4000 or >= 0x8000 ||
                destination != (index == 40 ? 0x8000 : 0x8100) || uploadCount != (index == 40 ? 64 : 96))
                throw new InvalidDataException("THPS2 widget transfer leaves its proven allocation");
            var upload = Add(rom, sourceBank * 16384 + sourceAddress - 0x4000, uploadCount);
            var pieces = new List<Piece>();
            var oam = new byte[160];
            for (var i = 0; i < 40; i++) oam[i * 4] = 0xF0;
            for (var i = 0; i < count; i++)
            {
                var at = frameAt + 1 + i * 5;
                var x = unchecked((sbyte)rom[at + 1]);
                var y = unchecked((sbyte)rom[at]);
                if (x != i * 8 || y != 0 || rom[at + 3] != 0 || rom[at + 4] != 0)
                    throw new InvalidDataException("THPS2 widget geometry leaves its proven source box");
                var tile = (byte)(rom[at + 2] + initial[6]);
                var flags = (byte)((rom[at + 3] | rom[at + 4]) + initial[2]);
                var tileAddress = 0x8000 + (tile & 254) * 16;
                if ((flags & 8) != 0 || tileAddress < destination || tileAddress + 32 > destination + uploadCount)
                    throw new InvalidDataException("THPS2 widget piece reads beyond its owned upload");
                var consumed = Add(rom, upload.RomOffset + tileAddress - destination, 32);
                pieces.Add(new Piece(i, x, y, rom[at + 2], tile, flags, consumed));
                oam[i * 4] = checked((byte)(16 + y));
                oam[i * 4 + 1] = checked((byte)(8 + x));
                oam[i * 4 + 2] = tile;
                oam[i * 4 + 3] = flags;
            }
            var frame = new Frame(1, index, type, initialPointer, initialSource,
                new InitialFields(objectAddress, initialX, initialY, initial[0], initial[1], initial[3], initial[4]),
                initial[6], initial[2], pointer, pieceSource, pieces.AsReadOnly(), transferIndex,
                transfer, upload, 0, destination, new Bounds(0, 0, count * 8, 16));
            frames.Add(frame);
            _frames.Add(index, frame);
            _oam.Add(index, oam);
        }
        Frames = frames.AsReadOnly();
        Sources = Array.AsReadOnly(_sources.Keys.OrderBy(source => source.RomOffset).ThenBy(source => source.Bytes).ToArray());
        if (Sources.Count != 25) throw new InvalidDataException("THPS2 widget source census changed");
        token.ThrowIfCancellationRequested();
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Frame> Frames { get; }
    public IReadOnlyList<Source> Sources { get; }
    public IReadOnlyList<Evidence> SourceEvidence { get; }
    public Source Palette { get; }
    public Source PalettePointer { get; }

    public static GbcThps2Kind1WidgetCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 2097152) throw new InvalidDataException("Unsupported THPS2 widget cartridge extent");
        var snapshot = rom.ToArray();
        if (Hash(snapshot) != SupportedSha256) throw new InvalidDataException("Unverified THPS2 widget cartridge identity");
        return new GbcThps2Kind1WidgetCatalog(snapshot, token);
    }

    public Frame GetFrame(int frameIndex) => _frames.TryGetValue(frameIndex, out var frame)
        ? frame : throw new ArgumentOutOfRangeException(nameof(frameIndex), "No kind-1 widget source binding for this frame");

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var raw) ? (byte[])raw.Clone()
            : throw new ArgumentException("Source is not owned by this widget catalog", nameof(source));
    }
    public byte[] ReadPalette() => (byte[])_palette.Clone();
    public byte[] ReadTileUpload(int frameIndex) => ReadSource(GetFrame(frameIndex).TileUpload);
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
        _sources[frame.TileUpload].CopyTo(vram, frame.DestinationAddress - 0x8000);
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

    private Source Add(byte[] rom, int offset, int bytes)
    {
        if (offset < 0 || bytes <= 0 || offset > rom.Length - bytes || offset / 16384 != (offset + bytes - 1) / 16384)
            throw new InvalidDataException("THPS2 widget source leaves its ROM bank");
        var bank = offset / 16384;
        var source = new Source(bank, bank == 0 ? offset : 0x4000 + offset % 16384,
            offset, bytes, Hash(rom.AsSpan(offset, bytes)));
        _sources.TryAdd(source, rom.AsSpan(offset, bytes).ToArray());
        return source;
    }
    private static ushort U16(ReadOnlySpan<byte> raw, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(raw[offset..]);
    private static string Hash(ReadOnlySpan<byte> raw) => Convert.ToHexStringLower(SHA256.HashData(raw));

    public sealed record Source(int Bank, int Address, int RomOffset, int Bytes, string Sha256);
    public sealed record Evidence(string Role, Source Source);
    public sealed record InitialFields(int ObjectAddress, int ObjectX, int ObjectY, byte Status, byte Flags, int FrameBase, int FrameOffset)
    {
        public bool ObjectDrawEnabled => (Status & 64) != 0;
    }
    public sealed record Bounds(int Left, int Top, int Width, int Height)
    {
        public int SourceAnchorX => -Left;
        public int SourceAnchorY => -Top;
    }
    public sealed record Piece(int Index, int SourceX, int SourceY, int StoredTile, int Tile, int Attributes, Source TileSource);
    public sealed record Frame(int Kind, int FrameIndex, int InitializerIndex, Source InitializerPointer,
        Source InitializerSource, InitialFields Initial, int TileAddend, int PaletteAddend,
        Source Pointer, Source PieceSource, IReadOnlyList<Piece> Pieces, int TransferIndex,
        Source Transfer, Source TileUpload, int DestinationBank, int DestinationAddress, Bounds SourceBounds)
    {
        public int PreviewOamX => 8 - SourceBounds.Left;
        public int PreviewOamY => 16 - SourceBounds.Top;
    }
}
