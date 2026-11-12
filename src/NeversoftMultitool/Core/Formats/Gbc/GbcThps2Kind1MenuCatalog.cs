using Slfx77.Multitool.Core.Media;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Source-bound kind-1 options and progress assets from THPS2's bank-6 UI scripts.</summary>
public sealed class GbcThps2Kind1MenuCatalog
{
    public const string SupportedSha256 = GbcThps2SpriteCatalog.SupportedSha256;
    public const string VisibilityPolicy =
        "Potential assets after source creator/selection updates. Allocation success, global draw gates, fades, live positions and controller scheduling remain external. Four retained frame41 observations establish WRAM/VRAM data only; no hardware OAM or framebuffer equality is claimed.";
    public const string PreviewPolicy =
        "Normalize the complete signed source box to OAM(8-left,16-top), separate from source UI coordinates. The physical VRAM and64-byte palette inputs are source projections; unreferenced VRAM bytes are zero. Canonical unused OAM slots are F0,0,0,0, distinct from the original helper's preserved stale tail.";
    public const string PalettePolicy =
        "Options use source OBJ palette12: selected rows have frame offset1/palette addend0, unselected rows offset0/addend1; the submenu heading retains offset0/addend0. Progress frames41/42 use source OBJ palette28 with addends0/1. Current fade/effect state is external.";
    private readonly Dictionary<Source, byte[]> _sources = [];
    private readonly Dictionary<int, Frame> _frames = [];
    private readonly Dictionary<int, byte[]> _oam = [];

    private GbcThps2Kind1MenuCatalog(byte[] rom, CancellationToken token)
    {
        var evidence = new List<Evidence>();
        foreach (var (role, offset, bytes) in new (string, int, int)[]
                 {
                     ("optionsScriptStarter", 0x1A579, 6), ("optionsSubmenuEntry", 0x1A625, 16),
                     ("optionsMainMenuReturn", 0x1A644, 16), ("optionsMainCreator", 0x1A6B7, 78),
                     ("optionsMainSelection", 0x1A705, 79), ("optionsSubmenuCreator", 0x1A754, 69),
                     ("optionsSubmenuSelection", 0x1A799, 79), ("optionsMainFrameYTable", 0x1A7E8, 8),
                     ("optionsSubmenuFrameYTable", 0x1A7F0, 6), ("optionsFrameXTable", 0x1A7F6, 13),
                     ("optionsMainFourObjectLoop", 0x1A6F8, 8), ("optionsSubmenuThreeObjectLoop", 0x1A78C, 8),
                     ("optionsMainFrameAndPaletteUpdate", 0x1A705, 23), ("optionsSubmenuFrameAndPaletteUpdate", 0x1A799, 23),
                     ("progressScriptStarter", 0x1B3DF, 6), ("progressMapCallback", 0x1B45D, 15),
                     ("progressHeadingCreator", 0x1B46C, 33), ("progressConditionalMarkerCreator", 0x1B85D, 108),
                     ("progressMarkerYTable", 0x1B8C9, 28), ("progressHeadingInitialFields", 0x1B46C, 23),
                     ("progressMarkerInitialFields", 0x1B89C, 18), ("drawHelper", 0x200A6, 0x121),
                     ("kind1Root", 0x201C9, 2), ("initializerConsumer", 0x2D37, 0x65)
                 })
        {
            token.ThrowIfCancellationRequested();
            evidence.Add(new Evidence(role, Add(rom, offset, bytes)));
        }
        SourceEvidence = evidence.AsReadOnly();
        if (U16(rom, 0x201C9) != 0x4943 ||
            !rom.AsSpan(0x1A7E8, 14).SequenceEqual(new byte[] { 30, 40, 32, 72, 34, 104, 36, 136, 25, 48, 26, 80, 28, 104 }))
            throw new InvalidDataException("THPS2 kind-1 menu selection changed");

        var options = MakeFamily(Family.Options, 0x1A654, 61, 12,
            [46, 47, 48, 49, 50, 51, 29, 30, 31, 32], [46, 47, 48, 49, 50, 51]);
        var progress = MakeFamily(Family.Progress, 0x1B412, 47, 28, [74, 75], [75]);
        Families = Array.AsReadOnly(new[] { options, progress });
        var frames = new List<Frame>();
        foreach (var index in Enumerable.Range(25, 13).Concat(new[] { 41, 42 }))
        {
            token.ThrowIfCancellationRequested();
            var family = index <= 37 ? options : progress;
            var type = index <= 37 ? 10 : index == 41 ? 17 : 18;
            var initializerPointer = Add(rom, 0xCAEC + type * 2, 2);
            var initializerSource = Add(rom, 0x8000 + U16(_sources[initializerPointer], 0), 11);
            var initial = _sources[initializerSource];
            if (initial[0] != 0xC1 || initial[1] != 0 || initial[4] != 0 || initial[5] != 0 ||
                initial[6] != 0 || initial[7] != 0 || initial[8] != 0 || initial[9] != 0 || initial[10] != 0 ||
                initial[3] != (index <= 37 ? 25 : index))
                throw new InvalidDataException("THPS2 kind-1 menu initializer changed");
            var frameBase = index <= 37 && index != 25 ? index & ~1 : index;
            var frameOffset = index - frameBase;
            var paletteAddend = index <= 37 ? index == 25 || frameOffset == 1 ? 0 : 1 : initial[2];
            UiContext context;
            if (index <= 37)
            {
                var submenu = index < 30;
                var table = submenu ? 0x1A7F0 : 0x1A7E8;
                var ordinal = submenu ? index == 25 ? 0 : (frameBase - 26) / 2 + 1 : (frameBase - 30) / 2;
                if (rom[table + ordinal * 2] != frameBase)
                    throw new InvalidDataException("THPS2 options creator base frame changed");
                context = new UiContext(submenu ? "submenu" : "main", index == 25,
                    index == 25 ? null : frameOffset == 1, rom[0x1A7F6 + index - 25], rom[table + ordinal * 2 + 1], null,
                    "Source menu creator and completed selection update; allocator capacity and live UI state remain external.");
            }
            else
                context = new UiContext(null, null, null, index == 41 ? 80 : 16, index == 41 ? 24 : null,
                    index == 42 ? evidence.Single(row => row.Role == "progressMarkerYTable").Source : null,
                    index == 41 ? "One heading; ordinary allocator capacity applies."
                        : "One marker per set bit among four progress bits; selected level chooses one four-byte Y row.");

            var pointer = Add(rom, 0x20943 + index * 2, 2);
            var at = 0x1C000 + U16(_sources[pointer], 0);
            var count = rom[at];
            if (count is < 1 or > 40) throw new InvalidDataException("Invalid THPS2 menu piece count");
            var pieceSource = Add(rom, at, 1 + count * 5);
            var pieces = new List<Piece>();
            var left = int.MaxValue; var top = int.MaxValue;
            var right = int.MinValue; var bottom = int.MinValue;
            TransferBinding? owner = null;
            for (var pieceIndex = 0; pieceIndex < count; pieceIndex++)
            {
                var p = at + 1 + pieceIndex * 5;
                var y = unchecked((sbyte)rom[p]); var x = unchecked((sbyte)rom[p + 1]);
                var tile = rom[p + 2];
                var attributes = (byte)((rom[p + 3] | rom[p + 4]) + paletteAddend);
                var bank = (attributes >> 3) & 1;
                var tileAddress = 0x8000 + (tile & 254) * 16;
                var matches = family.SetupTransfers.Where(t => t.DestinationBank == bank &&
                    t.DestinationAddress < tileAddress + 32 && tileAddress < t.DestinationAddress + t.UploadBytes).ToArray();
                if (matches.Length == 0) throw new InvalidDataException("THPS2 menu piece has no source owner");
                var transfer = matches[^1];
                if (transfer.TileSource is null || transfer.DestinationAddress > tileAddress ||
                    tileAddress + 32 > transfer.DestinationAddress + transfer.UploadBytes ||
                    owner is not null && owner != transfer)
                    throw new InvalidDataException("THPS2 menu piece does not have one complete upload owner");
                owner = transfer;
                var consumed = Add(rom, transfer.TileSource.RomOffset + tileAddress - transfer.DestinationAddress, 32);
                pieces.Add(new Piece(pieceIndex, x, y, tile, attributes, consumed));
                left = Math.Min(left, x); top = Math.Min(top, y);
                right = Math.Max(right, x + 8); bottom = Math.Max(bottom, y + 16);
            }
            var bounds = new Bounds(left, top, right - left, bottom - top);
            if (bounds.Width is < 1 or > 160 || bounds.Height is < 1 or > 144 || owner?.TileSource is null)
                throw new InvalidDataException("THPS2 menu source box exceeds its preview plane");
            var candidates = Enumerable.Range(top, bounds.Height)
                .Max(y => pieces.Count(piece => piece.SourceY <= y && y < piece.SourceY + 16));
            if (candidates > 10) throw new InvalidDataException("THPS2 menu source exceeds its proven scanline limit");
            var oam = new byte[160];
            for (var i = 0; i < 40; i++) oam[i * 4] = 240;
            foreach (var piece in pieces)
            {
                var p = piece.Index * 4;
                oam[p] = checked((byte)(16 - top + piece.SourceY));
                oam[p + 1] = checked((byte)(8 - left + piece.SourceX));
                oam[p + 2] = (byte)piece.Tile;
                oam[p + 3] = (byte)piece.Attributes;
            }
            var frame = new Frame(1, index, family.Family, type, initializerPointer, initializerSource,
                frameBase, frameOffset, 0, paletteAddend, family.PaletteIndex, family.PalettePointer,
                family.PaletteSource, owner.Index, owner.Descriptor, owner.TileSource, owner.DestinationBank,
                owner.DestinationAddress, pointer, pieceSource, pieces.AsReadOnly(), bounds, context, candidates, index == 41 ? 4 : 0);
            frames.Add(frame); _frames.Add(index, frame); _oam.Add(index, oam);
        }
        Frames = frames.AsReadOnly();
        Sources = Array.AsReadOnly(_sources.Keys.OrderBy(s => s.RomOffset).ThenBy(s => s.Bytes).ToArray());
        if (Sources.Count != 190) throw new InvalidDataException("THPS2 kind-1 menu source census changed");
        token.ThrowIfCancellationRequested();

        FamilyBinding MakeFamily(Family family, int scriptOffset, int scriptBytes, int paletteIndex,
            int[] transferIndices, int[] ownedIndices)
        {
            var script = Add(rom, scriptOffset, scriptBytes);
            var palettePointer = Add(rom, 0x10728 + paletteIndex * 2, 2);
            var palette = Add(rom, 0xC000 + U16(_sources[palettePointer], 0), 64);
            var transfers = new List<TransferBinding>();
            foreach (var index in transferIndices)
            {
                token.ThrowIfCancellationRequested();
                var descriptor = Add(rom, 0x1F1EC + index * 6, 6);
                var bytes = _sources[descriptor];
                var size = bytes[0] * 16;
                var bank = bytes[1] & 127;
                var address = U16(bytes, 2);
                var destination = U16(bytes, 4);
                if (size == 0 || bank == 0 || address < 0x4000 || address + size > 0x8000 ||
                    destination < 0x8000 || destination + size > 0xA000)
                    throw new InvalidDataException("THPS2 menu transfer leaves its physical bank");
                var tiles = ownedIndices.Contains(index) ? Add(rom, bank * 16384 + address - 0x4000, size) : null;
                transfers.Add(new TransferBinding(index, descriptor, bytes[1] >> 7, destination, size, tiles));
            }
            return new FamilyBinding(family, script, paletteIndex, palettePointer, palette, transfers.AsReadOnly());
        }
    }

    public string RomSha256 => SupportedSha256;
    public IReadOnlyList<Frame> Frames { get; }
    public IReadOnlyList<FamilyBinding> Families { get; }
    public IReadOnlyList<Source> Sources { get; }
    public IReadOnlyList<Evidence> SourceEvidence { get; }

    public static GbcThps2Kind1MenuCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 2097152) throw new InvalidDataException("Unsupported THPS2 menu cartridge extent");
        var snapshot = rom.ToArray();
        if (Hash(snapshot) != SupportedSha256) throw new InvalidDataException("Unverified THPS2 menu cartridge identity");
        return new GbcThps2Kind1MenuCatalog(snapshot, token);
    }

    public Frame GetFrame(int frameIndex) => _frames.TryGetValue(frameIndex, out var frame) ? frame
        : throw new ArgumentOutOfRangeException(nameof(frameIndex), "No source-bound kind-1 menu frame at this index");
    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var raw) ? (byte[])raw.Clone()
            : throw new ArgumentException("Source is not owned by this menu catalog", nameof(source));
    }
    public byte[] ReadPalette(int frameIndex) => ReadSource(GetFrame(frameIndex).PaletteSource);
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
        _sources[frame.TileUpload].CopyTo(vram, frame.DestinationBank * 8192 + frame.DestinationAddress - 0x8000);
        var plane = GbcSpritePlane.Render(_oam[frameIndex], vram, _sources[frame.PaletteSource], token);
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
            throw new InvalidDataException("THPS2 menu source leaves its ROM bank");
        var bank = offset / 16384;
        var source = new Source(bank, bank == 0 ? offset : 0x4000 + offset % 16384, offset, bytes, Hash(rom.AsSpan(offset, bytes)));
        _sources.TryAdd(source, rom.AsSpan(offset, bytes).ToArray());
        return source;
    }
    private static ushort U16(ReadOnlySpan<byte> raw, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(raw[offset..]);
    private static string Hash(ReadOnlySpan<byte> raw) => Convert.ToHexStringLower(SHA256.HashData(raw));

    public enum Family { Options, Progress }
    public sealed record Source(int Bank, int Address, int RomOffset, int Bytes, string Sha256);
    public sealed record Evidence(string Role, Source Source);
    public sealed record TransferBinding(int Index, Source Descriptor, int DestinationBank, int DestinationAddress, int UploadBytes, Source? TileSource);
    public sealed record FamilyBinding(Family Family, Source Script, int PaletteIndex, Source PalettePointer, Source PaletteSource,
        IReadOnlyList<TransferBinding> SetupTransfers);
    public sealed record UiContext(string? Menu, bool? Header, bool? Selected, int ObjectX, int? ObjectY, Source? ObjectYSource, string AllocationPolicy);
    public sealed record Bounds(int Left, int Top, int Width, int Height)
    {
        public int SourceAnchorX => -Left;
        public int SourceAnchorY => -Top;
    }
    public sealed record Piece(int Index, int SourceX, int SourceY, int Tile, int Attributes, Source TileSource);
    public sealed record Frame(int Kind, int FrameIndex, Family Family, int InitializerIndex,
        Source InitializerPointer, Source InitializerSource, int FrameBase, int FrameOffset, int TileAddend,
        int PaletteAddend, int PaletteIndex, Source PalettePointer, Source PaletteSource, int TransferIndex,
        Source Transfer, Source TileUpload, int DestinationBank, int DestinationAddress,
        Source Pointer, Source PieceSource, IReadOnlyList<Piece> Pieces, Bounds SourceBounds, UiContext Context,
        int MaxScanlineCandidates, int RetainedDataPlaneObservationCount)
    {
        public int PieceCount => Pieces.Count;
        public int PreviewOamX => 8 - SourceBounds.Left;
        public int PreviewOamY => 16 - SourceBounds.Top;
        public int PreviewWidth => SourceBounds.Width;
        public int PreviewHeight => SourceBounds.Height;
    }
}
