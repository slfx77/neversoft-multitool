using Slfx77.Multitool.Core.Media;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Ten source-bound kind-0 menu/HUD templates with explicit artwork and palette ownership.</summary>
public sealed class GbcThps2GenericSpriteCatalog
{
    public const string SupportedSha256 = GbcThps2SpriteCatalog.SupportedSha256;
    public const string VisibilityPolicy =
        "These are source-selected potential asset frames. HUD objects initially have draw enable clear; controller visibility, scheduling, game positions and native framebuffer timing are not inferred.";
    public const string PreviewPolicy =
        "Signed piece bounds and source origin are retained. A transparent preview places the source object at OAM(8-left,16-top) and crops its complete source box. Empty geometry retains zero source extent and uses an explicitly artificial transparent 1x1 preview.";
    public const string PalettePolicy =
        "Menu icons use source OBJ palette11. HUD frames use the source character0..12/clothing0..2 palette expression. Palette slot0 belongs to the character skin; slot3 is shared. No fourth clothing choice or live palette effects are inferred.";
    private static readonly int[] FrameIndices = [0, 1, 3, 4, 6, 7, 8, 9, 10, 11];
    private readonly Dictionary<Source, byte[]> _sources = [];
    private readonly Dictionary<int, Frame> _frames = [];
    private readonly Dictionary<int, byte[]> _oam = [];
    private readonly byte[][] _hudPalettes = new byte[39][];
    private readonly byte[] _menuPalette;
    private readonly byte[] _menuTiles;
    private readonly byte[] _hudTiles;

    private GbcThps2GenericSpriteCatalog(byte[] rom, CancellationToken token)
    {
        var evidence = new List<Evidence>();
        foreach (var (role, offset, size) in new (string, int, int)[]
                 {
                     ("drawHelper", 0x200A6, 0x121), ("kind0Root", 0x201C7, 2),
                     ("initializerConsumer", 0x2D37, 0x65), ("initializerPointerTable", 0xCAEC, 52),
                     ("menuScript", 0x18530, 0x45), ("menuCreator", 0x185C9, 0x49),
                     ("menuFrameSelection", 0x18612, 5), ("gameplayCreator", 0x174BB, 0x53),
                     ("gameplayUploads", 0x1C76, 0x2C), ("gameplayPaletteBuilder", 0x1CEA, 0x4D),
                     ("frameProgramConsumer", 0x2AA6, 0x10E), ("frameProgramPointerTable", 0x10000, 16),
                     ("frameProgram0", 0x10010, 5), ("frameProgram1", 0x10015, 9),
                     ("menuCompressionDescriptor", 0x1F4C2, 4), ("menuPalettePointer", 0x1073E, 2),
                     ("characterSelector", 0x1870A, 0x1B), ("clothingSelector", 0x19DDC, 0x48)
                 })
        {
            token.ThrowIfCancellationRequested();
            evidence.Add(new Evidence(role, Add(rom, offset, size)));
        }

        if (U16(rom, 0x201C7) != 0x4681 ||
            !rom.AsSpan(0x18612, 5).SequenceEqual(new byte[] { 0, 5, 3, 4, 1 }))
            throw new InvalidDataException("THPS2 generic template selection changed");
        var decoded = GbcThps2Compression.Decompress(rom.AsSpan(0x1EB00E, 0x8000 - 0x700E), 960, token);
        if (decoded.ConsumedBytes != 493 || decoded.Data.Length != 960)
            throw new InvalidDataException("THPS2 menu graphics source extent changed");
        _menuTiles = decoded.Data;
        _hudTiles = rom.AsSpan(0x40000, 288).ToArray();
        _menuPalette = rom.AsSpan(0x10A14, 64).ToArray();
        MenuCompressedSource = Add(rom, 0x1EB00E, decoded.ConsumedBytes);
        MenuTransfer = Add(rom, 0x1F1EC + 23 * 6, 6);
        MenuPalette = Add(rom, 0x10A14, 64);
        HudTileSource = Add(rom, 0x40000, 288);
        HudTransfer = Add(rom, 0x1F1EC + 7 * 6, 6);
        MenuDecodedSha256 = Hash(_menuTiles);
        if (MenuDecodedSha256 != "c4b08094679bba8e01596ad03d5af1ff6569d435a2a9199f0d49d777c0ecd809")
            throw new InvalidDataException("THPS2 menu graphics decode changed");

        var initializers = new Dictionary<int, (Source Pointer, Source Data)>();
        foreach (var index in new[] { 1, 5, 7 })
        {
            var pointer = Add(rom, 0xCAEC + index * 2, 2);
            var address = U16(_sources[pointer], 0);
            if (address != 0x4B20 + index * 11)
                throw new InvalidDataException("THPS2 generic initializer source changed");
            initializers.Add(index, (pointer, Add(rom, 0x8000 + address, 11)));
        }

        var palettes = new List<PaletteContext>();
        for (var character = 0; character < 13; character++)
        for (var clothing = 0; clothing < 3; clothing++)
        {
            token.ThrowIfCancellationRequested();
            var skin = Add(rom, 0x1116C + character * 16, 16);
            var shared = Add(rom, 0x1123C, 48);
            var word = Add(rom, 0x1126C + character * 8 + clothing * 2, 2);
            var palette = new byte[64];
            _sources[skin].CopyTo(palette, 0);
            _sources[shared].CopyTo(palette, 16);
            _sources[word].CopyTo(palette, 14);
            _hudPalettes[character * 3 + clothing] = palette;
            palettes.Add(new PaletteContext(character, clothing, skin, shared, word, Hash(palette)));
        }
        PaletteContexts = palettes.AsReadOnly();

        var frames = new List<Frame>();
        foreach (var index in FrameIndices)
        {
            token.ThrowIfCancellationRequested();
            var menu = index is >= 3 and <= 8;
            var type = menu ? 5 : index < 2 ? 1 : 7;
            var init = initializers[type];
            var raw = _sources[init.Data];
            var pointer = Add(rom, 0x20681 + index * 2, 2);
            var address = U16(_sources[pointer], 0);
            if (address is < 0x4000 or >= 0x8000)
                throw new InvalidDataException("Generic asset does not own a ROM piece frame");
            var at = 0x1C000 + address;
            var count = rom[at];
            if (count > 5)
                throw new InvalidDataException("Generic asset piece count leaves its source-bound family");
            var pieces = Add(rom, at, 1 + count * 5);
            var left = 0;
            var top = 0;
            var width = 0;
            var height = 0;
            if (count != 0)
            {
                left = int.MaxValue;
                top = int.MaxValue;
                var right = int.MinValue;
                var bottom = int.MinValue;
                for (var i = 0; i < count; i++)
                {
                    var p = at + 1 + i * 5;
                    var x = unchecked((sbyte)rom[p + 1]);
                    var y = unchecked((sbyte)rom[p]);
                    left = Math.Min(left, x);
                    top = Math.Min(top, y);
                    right = Math.Max(right, x + 8);
                    bottom = Math.Max(bottom, y + 16);
                }
                width = right - left;
                height = bottom - top;
            }
            if (width > 40 || height > 16)
                throw new InvalidDataException("Generic source bounds exceed the proven asset family");
            var oam = new byte[160];
            for (var i = 0; i < 40; i++) oam[i * 4] = 0xF0;
            for (var i = 0; i < count; i++)
            {
                var p = at + 1 + i * 5;
                var tile = (byte)(rom[p + 2] + raw[6]);
                var flags = (byte)((rom[p + 3] | rom[p + 4]) + raw[2]);
                var first = (tile & 254) * 16;
                if ((flags & 8) != 0 || first < (menu ? 0 : 512) || first + 32 > (menu ? 960 : 800))
                    throw new InvalidDataException("Generic sprite reads outside its source-owned tile upload");
                var sourceY = unchecked((sbyte)rom[p]);
                var sourceX = unchecked((sbyte)rom[p + 1]);
                oam[i * 4] = checked((byte)(16 - top + sourceY));
                oam[i * 4 + 1] = checked((byte)(8 - left + sourceX));
                oam[i * 4 + 2] = tile;
                oam[i * 4 + 3] = flags;
            }
            var frame = new Frame(index, menu ? Family.MenuIcons : Family.GameplayHud, type,
                init.Pointer, init.Data, raw[3], index - raw[3], menu ? null : raw[9],
                raw[6], raw[2], pointer, pieces, count, new Bounds(left, top, width, height));
            frames.Add(frame);
            _frames.Add(index, frame);
            _oam.Add(index, oam);
        }
        Frames = frames.AsReadOnly();
        SourceEvidence = evidence.AsReadOnly();
        Sources = Array.AsReadOnly(_sources.Keys.OrderBy(value => value.RomOffset).ThenBy(value => value.Bytes).ToArray());
        token.ThrowIfCancellationRequested();
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Frame> Frames { get; }
    public IReadOnlyList<PaletteContext> PaletteContexts { get; }
    public IReadOnlyList<Evidence> SourceEvidence { get; }
    public IReadOnlyList<Source> Sources { get; }
    public Source MenuCompressedSource { get; }
    public Source MenuTransfer { get; }
    public Source MenuPalette { get; }
    public Source HudTileSource { get; }
    public Source HudTransfer { get; }
    public string MenuDecodedSha256 { get; }

    public static GbcThps2GenericSpriteCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 2097152) throw new InvalidDataException("Unsupported THPS2 generic sprite cartridge extent");
        var snapshot = rom.ToArray();
        if (Hash(snapshot) != SupportedSha256) throw new InvalidDataException("Unverified THPS2 generic sprite cartridge");
        return new GbcThps2GenericSpriteCatalog(snapshot, token);
    }

    public Frame GetFrame(int frameIndex) => _frames.TryGetValue(frameIndex, out var frame)
        ? frame : throw new ArgumentOutOfRangeException(nameof(frameIndex), "Frame has no complete generic artwork binding");

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var raw) ? (byte[])raw.Clone()
            : throw new ArgumentException("Source is not owned by this generic sprite catalog", nameof(source));
    }

    public byte[] ReadNormalizedOam(int frameIndex)
    {
        GetFrame(frameIndex);
        return (byte[])_oam[frameIndex].Clone();
    }

    public byte[] ReadTileUpload(int frameIndex) =>
        (byte[])(GetFrame(frameIndex).Family == Family.MenuIcons ? _menuTiles : _hudTiles).Clone();

    public byte[] ReadPalette(int frameIndex, int character = 0, int clothing = 0)
    {
        var frame = GetFrame(frameIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(character);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(character, 13);
        ArgumentOutOfRangeException.ThrowIfNegative(clothing);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(clothing, 3);
        if (frame.Family == Family.MenuIcons)
        {
            if (character != 0 || clothing != 0)
                throw new ArgumentException("Menu artwork has one fixed palette context; character/clothing must be zero");
            return (byte[])_menuPalette.Clone();
        }
        return (byte[])_hudPalettes[character * 3 + clothing].Clone();
    }

    public DecodedImage RenderFrame(int frameIndex, int character = 0, int clothing = 0,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var frame = GetFrame(frameIndex);
        var palette = ReadPalette(frameIndex, character, clothing);
        if (frame.IsEmpty) return new DecodedImage(1, 1, new byte[4]);
        var vram = new byte[16384];
        (frame.Family == Family.MenuIcons ? _menuTiles : _hudTiles)
            .CopyTo(vram, frame.Family == Family.MenuIcons ? 0 : 512);
        var plane = GbcSpritePlane.Render(_oam[frameIndex], vram, palette, token);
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
        if (offset < 0 || count <= 0 || offset > rom.Length - count ||
            offset / 16384 != (offset + count - 1) / 16384)
            throw new InvalidDataException("Generic sprite source leaves its ROM bank");
        var bank = offset / 16384;
        var source = new Source(bank, bank == 0 ? offset : 0x4000 + offset % 16384,
            offset, count, Hash(rom.AsSpan(offset, count)));
        _sources.TryAdd(source, rom.AsSpan(offset, count).ToArray());
        return source;
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public enum Family { MenuIcons, GameplayHud }
    public sealed record Source(int Bank, int Address, int RomOffset, int Bytes, string Sha256);
    public sealed record Evidence(string Role, Source Source);
    public sealed record Bounds(int Left, int Top, int Width, int Height)
    {
        public int SourceAnchorX => -Left;
        public int SourceAnchorY => -Top;
    }
    public sealed record Frame(int FrameIndex, Family Family, int InitializerIndex, Source InitializerPointer,
        Source InitializerSource, int FrameBase, int FrameOffset, int? FrameProgram, int TileAddend,
        int PaletteAddend, Source Pointer, Source PieceSource, int PieceCount, Bounds SourceBounds)
    {
        public bool IsEmpty => PieceCount == 0;
        public int PreviewWidth => Math.Max(1, SourceBounds.Width);
        public int PreviewHeight => Math.Max(1, SourceBounds.Height);
    }
    public sealed record PaletteContext(int Character, int Clothing, Source Skin, Source Shared,
        Source ClothingWord, string Sha256);
}
