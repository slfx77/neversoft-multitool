using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Original THPS1 CGB object-pool assembly into the next shadow OAM buffer.
///     Evidence: tools/research/gbc/THPS1-OAM-RUNTIME.md. Hardware submission is a separate operation.
/// </summary>
public static class GbcThps1OamAssembler
{
    public const int NativeControlBytes = 1186;
    public const int ShadowOamBytes = 160;
    public const int ObjectBytes = 35;
    public const int ObjectCount = 29;
    public const int MaximumPieces = 40;
    public const string RasterPolicy =
        GbcSpritePlane.Policy + ". Shadow-to-hardware freshness remains explicit. THPS1 native display evidence covers " +
        "22 retained cases with at most eight candidate objects per scanline.";

    private const int ShadowOffset = 1021;
    private const int ScratchOffset = 1181;

    public static IReadOnlyList<StateSegment> StateSegments { get; } = Array.AsReadOnly(new StateSegment[]
    {
        new("objects", 0xC800, 1015, 0), new("poolEnable", 0xC025, 3, 1015),
        new("hardwareMode", 0xC02B, 1, 1018), new("cameraYDelta", 0xC1F6, 1, 1019),
        new("cameraXDelta", 0xC1FC, 1, 1020), new("shadowOam", 0xDE00, 160, ShadowOffset),
        new("assemblyScratch", 0xFFFA, 5, ScratchOffset)
    });

    private static readonly Dictionary<ushort, int> Indices = StateSegments
        .SelectMany(segment => Enumerable.Range(0, segment.Bytes)
            .Select(index => ((ushort)(segment.Address + index), segment.Offset + index)))
        .ToDictionary(value => value.Item1, value => value.Item2);

    /// <summary>
    ///     One original 02FB call with ROM bank 2 selected and shadow OAM in physical WRAM bank 1.
    ///     A first-pool capacity exit retains its native C027 destination and -2 stack delta.
    /// </summary>
    public static AssemblyResult Assemble(GbcThps1SpriteCatalog catalog, ReadOnlySpan<byte> nativeControl,
        ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (nativeControl.Length != NativeControlBytes)
        {
            throw new ArgumentException("THPS1 OAM assembly requires all 1,186 native control bytes", nameof(nativeControl));
        }

        token.ThrowIfCancellationRequested();
        bounds ??= new ExecutionBounds();
        if (bounds.MaxObjectVisits is < 1 or > ObjectCount || bounds.MaxPieceRecords is < 1 or > 1160 ||
            bounds.MaxSourceRecordBytes is < 1 or > 8192 || bounds.MaxWrites is < 1 or > 512)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }

        var state = nativeControl.ToArray();
        var writes = new List<NativeWrite>();
        var frames = new List<FrameVisit>();
        var pieces = new List<EmittedPiece>();
        var objectVisits = 0;
        var pieceRecords = 0;
        var sourceBytes = 0;
        if (state[1015] == 0)
        {
            return Finish(AssemblyOutcome.ReturnedToCaller);
        }

        if (state[1018] != 0x11)
        {
            throw new InvalidDataException("THPS1 OAM assembly requires the proven CGB hardware-mode 11 branch");
        }

        Write(0x4008, 0xFFFA, MaximumPieces);
        for (var pool = 0; pool < 2; pool++)
        {
            if (state[1016 + pool] == 0)
            {
                continue;
            }

            var first = pool == 0 ? 0 : 27;
            var end = pool == 0 ? 27 : ObjectCount;
            for (var objectIndex = first; objectIndex < end; objectIndex++)
            {
                token.ThrowIfCancellationRequested();
                if (objectVisits >= bounds.MaxObjectVisits)
                {
                    throw new InvalidDataException("THPS1 OAM call exceeds its object-visit budget");
                }

                objectVisits++;
                var at = objectIndex * ObjectBytes;
                var address = (ushort)(0xC800 + at);
                var flags = state[at];
                if ((flags & 128) != 0)
                {
                    if ((state[at + 1] & 2) != 0)
                    {
                        Write(0x40CA, (ushort)(address + 7), unchecked((byte)(state[at + 7] + state[1019])));
                    }

                    if ((state[at + 1] & 1) != 0)
                    {
                        Write(0x40D7, (ushort)(address + 10), unchecked((byte)(state[at + 10] + state[1020])));
                    }
                }

                if ((flags & 64) == 0)
                {
                    continue;
                }

                var groupIndex = flags & 15;
                var selector = ((state[at + 3] + state[at + 4]) * 2 & 255) / 2;
                if (groupIndex >= catalog.Groups.Count || selector >= catalog.Groups[groupIndex].Frames.Count)
                {
                    throw new InvalidDataException("THPS1 visible object frame lies outside its source-owned group partition");
                }

                var group = catalog.Groups[groupIndex];
                var frame = group.Frames[selector];
                var sourceSize = group.RootPointer.Bytes + frame.Pointer.Bytes + frame.Template.Source.Bytes;
                if (sourceSize > bounds.MaxSourceRecordBytes - sourceBytes)
                {
                    throw new InvalidDataException("THPS1 OAM call exceeds its source-record byte budget");
                }

                // This bound counts complete source-owned records, not a hardware read trace.
                sourceBytes += sourceSize;
                var attributeFlags = (byte)(state[at + 1] & 240);
                var flipY = (attributeFlags & 64) != 0;
                var flipX = (attributeFlags & 32) != 0;
                var yAnchor = unchecked((byte)(state[at + 7] - (flipY ? 16 : 0)));
                var xAnchor = unchecked((byte)(state[at + 10] - (flipX ? 8 : 0)));
                Write(0x40E7, 0xFFFE, state[at + 2]);
                Write(0x40F8, 0xFFFB, yAnchor);
                Write(0x4103, 0xFFFC, xAnchor);
                Write(0x4108, 0xFFFD, state[at + 13]);
                frames.Add(new FrameVisit(address, pieces.Count, state[ScratchOffset], groupIndex, frame));
                for (var index = 0; index < frame.Template.Pieces.Count; index++)
                {
                    if (pieceRecords >= bounds.MaxPieceRecords)
                    {
                        throw new InvalidDataException("THPS1 OAM call exceeds its piece-record budget");
                    }

                    pieceRecords++;
                    var piece = frame.Template.Pieces[index];
                    var y = unchecked((byte)(yAnchor + (flipY ? -piece.Y : piece.Y)));
                    var x = unchecked((byte)(xAnchor + (flipX ? -piece.X : piece.X)));
                    if (y >= 160 || x >= 168)
                    {
                        continue;
                    }

                    var tile = unchecked((byte)(piece.Tile + state[at + 13]));
                    var attributes = unchecked((byte)(((piece.XorFlags ^ attributeFlags) | piece.OrFlags) + state[at + 2]));
                    var oamIndex = pieces.Count;
                    var destination = (ushort)(0xDE00 + oamIndex * 4);
                    Write(0x4149, destination, y);
                    Write(0x414C, (ushort)(destination + 1), x);
                    Write(0x4153, (ushort)(destination + 2), tile);
                    Write(0x415D, (ushort)(destination + 3), attributes);
                    Write(0x4162, 0xFFFA, (byte)(state[ScratchOffset] - 1));
                    pieces.Add(new EmittedPiece(address, oamIndex, groupIndex, selector, index,
                        frame.Template.Source, y, x, tile, attributes));
                    if (pieces.Count == MaximumPieces)
                    {
                        // The first pool still has saved HL=C027 on the stack at 4084.
                        // The second pool already popped that word at 4088.
                        return Finish(pool == 0
                            ? AssemblyOutcome.FirstPoolCapacityReturnsThroughSavedC027
                            : AssemblyOutcome.ReturnedToCaller);
                    }
                }
            }
        }

        for (var index = pieces.Count; index < MaximumPieces; index++)
        {
            // Original 40B3 changes only the unused Y byte; X/tile/attributes stay stale.
            Write(0x40B3, (ushort)(0xDE00 + index * 4), 0xF0);
        }

        return Finish(AssemblyOutcome.ReturnedToCaller);

        void Write(ushort pc, ushort address, byte value)
        {
            if (writes.Count >= bounds.MaxWrites)
            {
                throw new InvalidDataException("THPS1 OAM call exceeds its native-write budget");
            }

            state[Indices[address]] = value;
            writes.Add(new NativeWrite(pc, address, value));
        }

        AssemblyResult Finish(AssemblyOutcome outcome)
        {
            token.ThrowIfCancellationRequested();
            return new AssemblyResult(new Snapshot(state), outcome, objectVisits, pieceRecords, sourceBytes,
                writes.AsReadOnly(), frames.AsReadOnly(), pieces.AsReadOnly());
        }
    }

    /// <summary>Renders the explicitly supplied OAM bytes under RasterPolicy; it does not choose shadow freshness.</summary>
    public static Image<Rgba32> RenderOam(ReadOnlySpan<byte> oam, ReadOnlySpan<byte> vram,
        ReadOnlySpan<byte> objectPalettes, CancellationToken token = default)
    {
        return GbcSpritePlane.Render(oam, vram, objectPalettes, token);
    }

    public sealed record StateSegment(string Name, ushort Address, int Bytes, int Offset);
    public sealed record ExecutionBounds(int MaxObjectVisits = 29, int MaxPieceRecords = 1160,
        int MaxSourceRecordBytes = 8192, int MaxWrites = 512);
    public sealed record NativeWrite(ushort InstructionAddress, ushort Address, byte Value);

    public sealed record FrameVisit(ushort ObjectAddress, int FirstOamIndex, byte RemainingSlotsAtEntry,
        int GroupIndex, GbcThps1SpriteCatalog.FrameReference Frame);

    public sealed record EmittedPiece(ushort ObjectAddress, int OamIndex, int GroupIndex, int FrameIndex,
        int PieceIndex, GbcThps1SpriteCatalog.Source FrameSource, byte Y, byte X, byte Tile, byte Attributes)
    {
        public ushort SourceAddress => (ushort)(FrameSource.Address + 1 + PieceIndex * 5);
        public int SourceRomOffset => FrameSource.RomOffset + 1 + PieceIndex * 5;
        public ushort DestinationAddress => (ushort)(0xDE00 + OamIndex * 4);
    }

    public enum AssemblyOutcome
    {
        ReturnedToCaller,
        FirstPoolCapacityReturnsThroughSavedC027
    }

    public sealed record AssemblyResult(Snapshot State, AssemblyOutcome Outcome, int ObjectVisits,
        int PieceRecords, int SourceRecordBytes, IReadOnlyList<NativeWrite> NativeWrites,
        IReadOnlyList<FrameVisit> Frames, IReadOnlyList<EmittedPiece> Pieces)
    {
        public ushort NativeReturnAddress => Outcome == AssemblyOutcome.ReturnedToCaller ? (ushort)0x02FE : (ushort)0xC027;
        public int StackPointerDelta => Outcome == AssemblyOutcome.ReturnedToCaller ? 0 : -2;
        public bool CapacityExhausted => Pieces.Count == MaximumPieces;
    }

    public sealed class Snapshot
    {
        private readonly byte[] _bytes;

        internal Snapshot(byte[] bytes)
        {
            _bytes = (byte[])bytes.Clone();
            NativeControl = Array.AsReadOnly(_bytes);
        }

        public IReadOnlyList<byte> NativeControl { get; }
        public byte RawRemainingSlots => _bytes[ScratchOffset];
        public byte[] CopyNativeControl() => (byte[])_bytes.Clone();
        public byte[] CopyShadowOam() => _bytes.AsSpan(ShadowOffset, ShadowOamBytes).ToArray();

        public byte ReadNative(ushort address)
        {
            return Indices.TryGetValue(address, out var at)
                ? _bytes[at]
                : throw new ArgumentOutOfRangeException(nameof(address), "Address is outside THPS1 OAM state");
        }

        public byte[] CopyObject(ushort objectAddress)
        {
            var offset = objectAddress - 0xC800;
            if (offset < 0 || offset % ObjectBytes != 0 || offset >= ObjectCount * ObjectBytes)
            {
                throw new ArgumentOutOfRangeException(nameof(objectAddress));
            }

            return _bytes.AsSpan(offset, ObjectBytes).ToArray();
        }
    }
}
