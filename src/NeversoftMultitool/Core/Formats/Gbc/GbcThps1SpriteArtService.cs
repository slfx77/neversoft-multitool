using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     Untimed THPS1 raw artwork request, application, preparation and CGB submission calls.
///     Evidence: tools/research/gbc/THPS1-SPRITE-ARTWORK.md. This is not a graphics scheduler.
/// </summary>
public sealed class GbcThps1SpriteArtService
{
    public const int NativeControlBytes = 175;
    public const int VramBytes = 16384;

    public const string StatePolicy =
        "175 explicit native bytes in StateSegments order. Native restore clears all external identity; request, applied frame, queued packet, prepared packet and submitted bytes are distinct. Object geometry, OAM, HUD, controllers and hardware clocks are external";

    public const string TransferPolicy =
        "Source-owned raw 192/256-byte art only, four destinations spaced 192 bytes apart. CGB hardware mode 11 and bank-0 VRAM; unsupported competing graphics work is an explicit boundary. Each call is transactional and untimed";

    public const string IdentityPolicy =
        "An exact raw packet supplies all matching source selectors, not an inferred frame. Only an observed ServiceArt acceptance or a trusted Snapshot preserves exact identity; newer requests never rename prepared work";

    public const string MaterializationPolicy =
        "Ordered copies into a cloned 16 KiB VRAM image. A later overlapping copy invalidates the older complete-upload record; no partial-frame identity or display timing is inferred";

    private static readonly ushort[] OwnerAddresses = [0xC93B, 0xC981, 0xC9A4, 0xC9C7];
    private readonly Dictionary<string, IReadOnlyList<int>> _candidates;
    private readonly GbcThps1SpriteCatalog _catalog;
    private Binding?[] _applied = new Binding?[4];
    private ulong _ordinal;
    private Binding? _prepared;
    private Binding?[] _queued = new Binding?[2];
    private byte[] _state;
    private PacketIdentity? _submitted;

    private GbcThps1SpriteArtService(GbcThps1SpriteCatalog catalog, ReadOnlySpan<byte> state, ulong ordinal)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _state = CopyState(state);
        _ordinal = ordinal;
        var bindings = new List<Binding>(1456);
        for (var slot = 0; slot < 4; slot++)
        {
            for (var mode = 0; mode < 4; mode++)
            {
                foreach (var art in catalog.Contexts[mode].ArtTable.Records)
            {
                var destination = (ushort)(0x8000 + slot * 192);
                var packet = new Packet(art.StoredSource.Bank, art.StoredSource.Bytes, destination,
                    art.StoredSource.Address);
                bindings.Add(new Binding(bindings.Count, slot, mode, art.Index, OwnerAddresses[slot], destination,
                    art.StoredSource, packet.DescriptorHex));
            }
            }
        }

        if (bindings.Count != 1456)
        {
            throw new InvalidDataException("THPS1 artwork source census differs");
        }

        Bindings = bindings.AsReadOnly();
        _candidates = bindings.GroupBy(value => value.DescriptorHex).ToDictionary(value => value.Key,
            value => (IReadOnlyList<int>)Array.AsReadOnly(value.Select(binding => binding.Index).ToArray()));
    }

    public static IReadOnlyList<StateSegment> StateSegments { get; } = Array.AsReadOnly(new StateSegment[]
    {
        new("graphicsBankScratch", 0xC000, 1, 0), new("frameScratch", 0xC007, 1, 1),
        new("romBankShadow", 0xC021, 1, 2), new("hardwareMode", 0xC02B, 1, 3),
        new("queueAndWork", 0xC02F, 81, 4), new("paletteProducer", 0xC10C, 2, 85),
        new("activeObjectPalettes", 0xC158, 64, 87), new("requestRecords", 0xC433, 16, 151),
        new("ownerFrame0", 0xC93F, 1, 167), new("ownerFrame1", 0xC985, 1, 168),
        new("ownerFrame2", 0xC9A8, 1, 169), new("ownerFrame3", 0xC9CB, 1, 170),
        new("hramScratch", 0xFFFA, 1, 171), new("currentRomBank", null, 1, 172),
        new("currentWramBank", null, 1, 173), new("currentVramBank", null, 1, 174)
    });

    private static readonly Dictionary<ushort, int> NativeIndices = StateSegments
        .Where(value => value.Address.HasValue)
        .SelectMany(value => Enumerable.Range(0, value.Bytes)
            .Select(index => ((ushort)(value.Address!.Value + index), value.Offset + index)))
        .ToDictionary(value => value.Item1, value => value.Item2);
    public IReadOnlyList<Binding> Bindings { get; }
    public string RomSha256 => GbcThps1SpriteCatalog.SupportedSha256;

    public static GbcThps1SpriteArtService Restore(GbcThps1SpriteCatalog catalog, ReadOnlySpan<byte> nativeControl,
        ulong operationOrdinal = 0)
    {
        return new GbcThps1SpriteArtService(catalog, nativeControl, operationOrdinal);
    }

    public static GbcThps1SpriteArtService Restore(GbcThps1SpriteCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new GbcThps1SpriteArtService(catalog, snapshot.CopyNativeControl(), snapshot.OperationOrdinal)
        {
            _applied = snapshot.AppliedOwnership.ToArray(), _queued = snapshot.QueuedOwnership.ToArray(),
            _prepared = snapshot.PreparedOwnership, _submitted = snapshot.SubmittedOwnership
        };
    }

    public Snapshot CaptureState()
    {
        return new Snapshot(_state, _ordinal, _applied, _queued, _prepared, _submitted);
    }

    public void RestoreNativeState(ReadOnlySpan<byte> nativeControl, ulong operationOrdinal = 0)
    {
        var replacement = CopyState(nativeControl);
        _state = replacement;
        _ordinal = operationOrdinal;
        _applied = new Binding?[4];
        _queued = new Binding?[2];
        _prepared = null;
        _submitted = null;
    }

    /// <summary>Inspects raw payload bytes without claiming that they are active queued work.</summary>
    public PacketIdentity InspectRawPayload(int payloadIndex)
    {
        if (payloadIndex is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(payloadIndex));
        }

        return Identify(ReadPacket(_state, 0xC047 + payloadIndex * 7), _queued[payloadIndex]);
    }

    public PacketIdentity? InspectPreparedPacket()
    {
        return (_state[NativeIndex(0xC078)] & 4) == 0
            ? null
            : Identify(ReadPrepared(_state), _prepared);
    }

    public byte[] ReadSource(Binding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if ((uint)binding.Index >= Bindings.Count || Bindings[binding.Index] != binding)
        {
            throw new ArgumentException("Artwork binding does not belong to this source catalog", nameof(binding));
        }

        return _catalog.ReadSource(binding.Source);
    }

    public OperationResult RequestArt(int slot, byte frame, ExecutionBounds? bounds = null,
        CancellationToken token = default)
    {
        if (slot is < 0 or > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }

        var work = Begin(bounds, token);
        var at = 0xC433 + slot * 4;
        var changed = work.Read(at + 1) != frame;
        if (changed)
        {
            work.Write(0x28AC, at + 1, frame);
            work.Write(0x28AF, at, 1);
        }

        return Complete(work, changed ? "requested" : "sameRequest", token);
    }

    public OperationResult ServiceArt(ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        var work = Begin(bounds, token);
        var pending = false;
        for (var slot = 0; slot < 4; slot++)
        {
            var at = 0xC433 + slot * 4;
            if ((work.Read(at) & 1) == 0)
            {
                continue;
            }

            pending = true;
            if ((work.Read(0xC041) | work.Read(0xC057) | work.Read(0xC078) | work.Read(0xC02F)) != 0)
            {
                continue;
            }

            var mode = work.Read(at + 2);
            var frame = work.Read(at + 1);
            if (mode > 3 || frame >= (mode < 2 ? 54 : 128))
            {
                throw new InvalidDataException("Eligible THPS1 artwork request has no source-owned mode/frame");
            }

            var binding = Bindings[slot * 364 + mode switch { 0 => 0, 1 => 54, 2 => 108, _ => 236 } + frame];
            var packet = Convert.FromHexString(binding.DescriptorHex);
            work.Write(0x28D6, 0xFFFA, (byte)slot);
            work.Write(0x28E8, at, 0);
            work.Write(0x28EA, 0xC007, frame);
            work.Write(mode < 2 ? 0x2947 : 0x293A, 0xC033, packet[0]);
            work.Write(mode < 2 ? 0x294B : 0x293E, 0xC034, packet[1]);
            work.Write(mode < 2 ? 0x294E : 0x2942, 0xC035, packet[2]);
            work.Write(0x2965, 0xC036, packet[3]);
            work.Write(0x2968, 0xC037, packet[4]);
            work.Write(0x296B, 0xC038, packet[5]);
            work.Write(0x296E, 0xC039, packet[6]);
            work.Write(0x08CC, 0xC041, 1);
            work.Write(0x08CE, 0xC042, 0);
            work.Write(0x08D2, 0xC043, 0);
            for (var i = 0; i < packet.Length; i++)
            {
                work.Write(0x0891, 0xC047 + i, packet[i]);
            }

            work.Write(0x298A, binding.AppliedFrameAddress, frame);
            work.Applied[slot] = binding;
            work.Queued[0] = binding;
            work.QueuedPacket = Identify(ReadPacket(work.Bytes, 0xC047), binding);
            // C041 is now nonzero: original ascending pass cannot accept another slot.
            return Complete(work, "queued", token);
        }

        return Complete(work, pending ? "busy" : "idle", token);
    }

    public OperationResult PrepareTransfer(ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        var work = Begin(bounds, token);
        if (work.Read(0xC02F) != 0)
        {
            throw Boundary("higher-priority queued graphics work");
        }

        if (work.Read(0xC041) == 0)
        {
            if ((work.Read(0xC057) | work.Read(0xC072) | work.Read(0xC079)) != 0)
            {
                throw Boundary("another graphics queue");
            }

            return Complete(work, "idle", token);
        }

        if (work.Read(0xC041) != 1 || work.Read(0xC042) != 0 || work.Read(0xC043) > 1)
        {
            throw Boundary("indexed or continuation graphics work");
        }

        var payload = work.Read(0xC043);
        var identity = Identify(ReadPacket(work.Bytes, 0xC047 + payload * 7), work.Queued[payload]);
        RequireOwned(identity);
        var packet = identity.Packet;
        work.Write(0x073D, 0xC041, 2);
        work.Write(0x0008, 0xC021, 7);
        work.Bytes[172] = 7;
        work.Write(0x0777, 0xC07A, packet.Bank);
        work.Write(0x077F, 0xC07C, (byte)packet.DestinationAddress);
        work.Write(0x0782, 0xC07D, (byte)(packet.DestinationAddress >> 8));
        work.Write(0x0785, 0xC07E, (byte)packet.SourceAddress);
        work.Write(0x0788, 0xC07F, (byte)(packet.SourceAddress >> 8));
        work.Write(0x07A7, 0xC07B, unchecked((byte)packet.Bytes));
        // Original 0705 has no C078 busy guard: a second call can replace prepared bytes.
        work.Write(0x07AD, 0xC078, (byte)(work.Read(0xC078) | 4));
        if (work.Read(0xC044) != 0)
        {
            work.Write(0x08FA, 0xC044, 0);
            work.Write(0x0900, 0xC043, work.Read(0xC046));
            work.Write(0x0902, 0xC042, work.Read(0xC045));
            work.Write(0x0903, 0xC041, 1);
        }
        else
        {
            work.Write(0x0909, 0xC041, 0);
        }

        work.Prepared = identity.AcceptedBinding;
        work.Queued[payload] = null;
        work.PreparedPacket = identity;
        return Complete(work, "prepared", token);
    }

    /// <summary>One original CGB dispatcher call: a DMA submission, one active OBJ palette, or idle.</summary>
    public OperationResult SubmitTransfer(ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        var work = Begin(bounds, token);
        if (work.Read(0xC02B) != 0x11)
        {
            throw Boundary("non-CGB hardware mode");
        }

        var flags = work.Read(0xC078);
        if ((flags & 3) != 0)
        {
            throw Boundary("higher-priority map work");
        }

        if ((flags & 4) != 0)
        {
            if ((flags & 64) != 0)
            {
                throw Boundary("DMA with an external background palette");
            }

            if (work.Bytes[174] != 0)
            {
                throw Boundary("art submission outside the proven bank-0 VRAM profile");
            }

            var identity = Identify(ReadPrepared(work.Bytes), work.Prepared);
            RequireOwned(identity);
            var packet = identity.Packet;
            if (packet.Bytes > work.Bounds.MaxTransferBytes)
            {
                throw new InvalidDataException("THPS1 artwork transfer exceeds its byte budget");
            }

            var bytes = ReadSource(Bindings[identity.CandidateBindingIndices[0]]);
            work.SourceBytes = bytes.Length;
            var control = (byte)(packet.Bytes / 16 - 1);
            work.Write(0x04A9, 0xC000, packet.Bank);
            work.Bytes[172] = (byte)(packet.Bank & 127);
            work.Write(0x04BB, 0xFFFA, control);
            work.Io(0x0502, 0xFF54, (byte)packet.DestinationAddress);
            work.Io(0x0507, 0xFF53, (byte)((packet.DestinationAddress >> 8) - 0x80));
            work.Io(0x050A, 0xFF52, (byte)packet.SourceAddress);
            work.Io(0x050D, 0xFF51, (byte)(packet.SourceAddress >> 8));
            work.Io(0x0525, 0xFF55, control);
            work.Write(0x04FD, 0xC078, (byte)(flags & ~4));
            work.Transfers.Add(new Transfer(identity, bytes, control, work.Bytes[174]));
            work.Submitted = identity;
            work.Prepared = null;
            return Complete(work, "submitted", token);
        }

        if ((flags & 0x38) != 0)
        {
            throw Boundary("other pending graphics work");
        }

        var paletteFlags = work.Read(0xC10C);
        if ((paletteFlags & 4) != 0)
        {
            var slot = work.Read(0xC10D);
            if (slot > 7)
            {
                throw Boundary("OBJ palette slot outside the retained eight palettes");
            }

            var bytes = work.Bytes.AsSpan(NativeIndex(0xC158) + slot * 8, 8).ToArray();
            work.Io(0x05EA, 0xFF6A, (byte)(0x80 + slot * 8));
            foreach (var value in bytes)
            {
                work.Io(0x05F4, 0xFF6B, value);
            }

            work.Write(0x05C3, 0xC10C, (byte)(paletteFlags & ~4));
            work.Palette = new PaletteSubmission(slot, bytes);
            return Complete(work, "paletteSubmitted", token);
        }

        if ((paletteFlags & 3) != 0)
        {
            throw Boundary("full palette submission");
        }

        return Complete(work, "idle", token);
    }

    public static VramSnapshot MaterializeVram(ReadOnlySpan<byte> vram, IEnumerable<Transfer> transfers,
        CancellationToken token = default)
    {
        if (vram.Length != VramBytes)
        {
            throw new ArgumentException("Materialization requires both complete 8 KiB VRAM banks", nameof(vram));
        }

        return MaterializeVram(new VramSnapshot(vram.ToArray(), []), transfers, token);
    }

    public static VramSnapshot MaterializeVram(VramSnapshot previous, IEnumerable<Transfer> transfers,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(transfers);
        token.ThrowIfCancellationRequested();
        var bytes = previous.CopyBytes();
        var complete = previous.CompleteUploads.ToList();
        var count = 0;
        foreach (var transfer in transfers)
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(transfer);
            if (++count > 4096)
            {
                throw new InvalidDataException("THPS1 materialization exceeds its ordered transfer bound");
            }

            var start = transfer.VramBank * 8192 + transfer.DestinationAddress - 0x8000;
            if (start < 0 || transfer.Bytes > bytes.Length - start)
            {
                throw new InvalidDataException("THPS1 upload exceeds VRAM");
            }

            transfer.CopyBytes().CopyTo(bytes, start);
            complete.RemoveAll(old => old.VramBank == transfer.VramBank
                                      && old.DestinationAddress < transfer.DestinationAddress + transfer.Bytes
                                      && transfer.DestinationAddress < old.DestinationAddress + old.Bytes);
            complete.Add(transfer);
        }

        token.ThrowIfCancellationRequested();
        return new VramSnapshot(bytes, complete);
    }

    public static byte[] MaterializeObjectPalette(ReadOnlySpan<byte> palettes, PaletteSubmission submission)
    {
        ArgumentNullException.ThrowIfNull(submission);
        if (palettes.Length != 64)
        {
            throw new ArgumentException("OBJ palette materialization requires 64 bytes", nameof(palettes));
        }

        var bytes = palettes.ToArray();
        submission.CopyBytes().CopyTo(bytes, submission.Slot * 8);
        return bytes;
    }

    private PacketIdentity Identify(Packet packet, Binding? accepted)
    {
        var candidates = _candidates.GetValueOrDefault(packet.DescriptorHex) ?? Array.Empty<int>();
        return new PacketIdentity(packet, accepted?.DescriptorHex == packet.DescriptorHex ? accepted : null,
            candidates);
    }

    private static void RequireOwned(PacketIdentity identity)
    {
        if (identity.CandidateBindingIndices.Count == 0)
        {
            throw Boundary("raw packet outside source-owned artwork");
        }
    }

    private static Packet ReadPacket(byte[] bytes, int address)
    {
        var at = NativeIndex((ushort)address);
        return new Packet(bytes[at], Word(bytes, at + 1), Word(bytes, at + 3), Word(bytes, at + 5));
    }

    private static Packet ReadPrepared(byte[] bytes)
    {
        var at = NativeIndex(0xC07A);
        return new Packet(bytes[at], bytes[at + 1] == 0 ? 256 : bytes[at + 1], Word(bytes, at + 2),
            Word(bytes, at + 4));
    }

    private Work Begin(ExecutionBounds? bounds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bounds ??= new ExecutionBounds();
        if (bounds.MaxTransferBytes is < 0 or > 256 || bounds.MaxWrites is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }

        if (_ordinal == ulong.MaxValue)
        {
            throw new InvalidDataException("THPS1 artwork operation ordinal overflow");
        }

        return new Work(_state, _applied, _queued, _prepared, _submitted, bounds);
    }

    private OperationResult Complete(Work work, string outcome, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _state = work.Bytes;
        _applied = work.Applied;
        _queued = work.Queued;
        _prepared = work.Prepared;
        _submitted = work.Submitted;
        _ordinal++;
        return new OperationResult(CaptureState(), outcome, work.SourceBytes, work.NativeWrites.AsReadOnly(),
            work.RegisterWrites.AsReadOnly(),
            work.QueuedPacket, work.PreparedPacket, work.Transfers.AsReadOnly(), work.Palette);
    }

    private static byte[] CopyState(ReadOnlySpan<byte> state)
    {
        if (state.Length != NativeControlBytes)
        {
            throw new ArgumentException("THPS1 artwork state requires all 175 native bytes", nameof(state));
        }

        return state.ToArray();
    }

    private static int NativeIndex(ushort address)
    {
        return NativeIndices.TryGetValue(address, out var at)
            ? at
            : throw new ArgumentOutOfRangeException(nameof(address), "Address is outside the THPS1 artwork contract");
    }

    private static ushort Word(ReadOnlySpan<byte> bytes, int at)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes[at..]);
    }

    private static InvalidDataException Boundary(string work)
    {
        return new InvalidDataException($"THPS1 artwork service does not execute {work}");
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public sealed record StateSegment(string Name, ushort? Address, int Bytes, int Offset);

    public sealed record Binding(
        int Index,
        int Slot,
        int Mode,
        int Frame,
        ushort OwnerAddress,
        ushort DestinationAddress,
        GbcThps1SpriteCatalog.Source Source,
        string DescriptorHex)
    {
        public int Bytes => Source.Bytes;
        public int VramBank => 0;
        public ushort AppliedFrameAddress => (ushort)(OwnerAddress + 4);
    }

    public sealed record Packet(byte Bank, int Bytes, ushort DestinationAddress, ushort SourceAddress)
    {
        public string DescriptorHex
        {
            get
            {
                Span<byte> bytes = stackalloc byte[7];
                bytes[0] = Bank;
                BinaryPrimitives.WriteUInt16LittleEndian(bytes[1..], checked((ushort)Bytes));
                BinaryPrimitives.WriteUInt16LittleEndian(bytes[3..], DestinationAddress);
                BinaryPrimitives.WriteUInt16LittleEndian(bytes[5..], SourceAddress);
                return Convert.ToHexStringLower(bytes);
            }
        }
    }

    public sealed record PacketIdentity(
        Packet Packet,
        Binding? AcceptedBinding,
        IReadOnlyList<int> CandidateBindingIndices);

    public sealed record NativeWrite(ushort InstructionAddress, ushort Address, byte Value);

    public sealed record RegisterWrite(
        ushort InstructionAddress,
        ushort Register,
        byte Value,
        byte RomBank,
        byte WramBank,
        byte VramBank);

    public sealed record ExecutionBounds(int MaxTransferBytes = 256, int MaxWrites = 64);

    public sealed record OperationResult(
        Snapshot State,
        string Outcome,
        int SourceBytes,
        IReadOnlyList<NativeWrite> NativeWrites,
        IReadOnlyList<RegisterWrite> RegisterWrites,
        PacketIdentity? QueuedPacket,
        PacketIdentity? PreparedPacket,
        IReadOnlyList<Transfer> Transfers,
        PaletteSubmission? Palette);

    public sealed class Snapshot
    {
        private readonly byte[] _bytes;

        internal Snapshot(byte[] bytes, ulong ordinal, Binding?[] applied, Binding?[] queued,
            Binding? prepared, PacketIdentity? submitted)
        {
            _bytes = (byte[])bytes.Clone();
            NativeControl = Array.AsReadOnly(_bytes);
            OperationOrdinal = ordinal;
            AppliedOwnership = Array.AsReadOnly((Binding?[])applied.Clone());
            QueuedOwnership = Array.AsReadOnly((Binding?[])queued.Clone());
            PreparedOwnership = prepared;
            SubmittedOwnership = submitted;
        }

        public string RomSha256 => GbcThps1SpriteCatalog.SupportedSha256;
        public IReadOnlyList<byte> NativeControl { get; }
        public ulong OperationOrdinal { get; }
        public IReadOnlyList<Binding?> AppliedOwnership { get; }

        /// <summary>Exact accepted identities indexed by raw payload slot, independent of newer requests.</summary>
        public IReadOnlyList<Binding?> QueuedOwnership { get; }

        public Binding? PreparedOwnership { get; }
        public PacketIdentity? SubmittedOwnership { get; }
        public byte RomBank => _bytes[172];
        public byte WramBank => _bytes[173];
        public byte VramBank => _bytes[174];

        public byte[] CopyNativeControl()
        {
            return (byte[])_bytes.Clone();
        }

        public byte ReadNative(ushort address)
        {
            return _bytes[NativeIndex(address)];
        }
    }

    public sealed class Transfer
    {
        private readonly byte[] _bytes;

        internal Transfer(PacketIdentity identity, byte[] bytes, byte control, byte vramBank)
        {
            Ownership = identity;
            _bytes = (byte[])bytes.Clone();
            Data = Array.AsReadOnly(_bytes);
            Control = control;
            VramBank = vramBank;
            Sha256 = Hash(_bytes);
        }

        public PacketIdentity Ownership { get; }
        public IReadOnlyList<byte> Data { get; }
        public int Bytes => _bytes.Length;
        public ushort InstructionAddress => 0x0525;
        public byte SourceBank => Ownership.Packet.Bank;
        public ushort SourceAddress => Ownership.Packet.SourceAddress;
        public ushort DestinationAddress => Ownership.Packet.DestinationAddress;
        public byte VramBank { get; }
        public byte Control { get; }
        public string Sha256 { get; }

        public byte[] CopyBytes()
        {
            return (byte[])_bytes.Clone();
        }
    }

    public sealed class PaletteSubmission
    {
        private readonly byte[] _bytes;

        internal PaletteSubmission(int slot, byte[] bytes)
        {
            Slot = slot;
            _bytes = (byte[])bytes.Clone();
            Data = Array.AsReadOnly(_bytes);
        }

        public int Slot { get; }
        public IReadOnlyList<byte> Data { get; }

        public string Policy =>
            "Eight current active OBJ palette bytes, submitted verbatim on a distinct original dispatcher call; no source palette selection, fade or repack is implied";

        public byte[] CopyBytes()
        {
            return (byte[])_bytes.Clone();
        }
    }

    public sealed class VramSnapshot
    {
        private readonly byte[] _bytes;

        internal VramSnapshot(byte[] bytes, IEnumerable<Transfer> uploads)
        {
            _bytes = (byte[])bytes.Clone();
            Data = Array.AsReadOnly(_bytes);
            CompleteUploads = Array.AsReadOnly(uploads.ToArray());
            Sha256 = Hash(_bytes);
        }

        public IReadOnlyList<byte> Data { get; }
        public IReadOnlyList<Transfer> CompleteUploads { get; }
        public string Sha256 { get; }

        public byte[] CopyBytes()
        {
            return (byte[])_bytes.Clone();
        }
    }

    private sealed class Work(
        byte[] bytes,
        Binding?[] applied,
        Binding?[] queued,
        Binding? prepared,
        PacketIdentity? submitted,
        ExecutionBounds bounds)
    {
        public readonly Binding?[] Applied = (Binding?[])applied.Clone(), Queued = (Binding?[])queued.Clone();
        public readonly ExecutionBounds Bounds = bounds;
        public readonly byte[] Bytes = (byte[])bytes.Clone();
        public readonly List<NativeWrite> NativeWrites = [];
        public readonly List<RegisterWrite> RegisterWrites = [];
        public readonly List<Transfer> Transfers = [];
        public PaletteSubmission? Palette;
        public Binding? Prepared = prepared;
        public int SourceBytes;
        public PacketIdentity? Submitted = submitted, QueuedPacket, PreparedPacket;

        public byte Read(int address)
        {
            return Bytes[NativeIndex((ushort)address)];
        }

        public void Write(int pc, int address, byte value)
        {
            CheckWrite();
            Bytes[NativeIndex((ushort)address)] = value;
            NativeWrites.Add(new NativeWrite((ushort)pc, (ushort)address, value));
        }

        public void Io(int pc, ushort register, byte value)
        {
            CheckWrite();
            RegisterWrites.Add(new RegisterWrite((ushort)pc, register, value, Bytes[172], Bytes[173], Bytes[174]));
        }

        private void CheckWrite()
        {
            if (NativeWrites.Count + RegisterWrites.Count >= Bounds.MaxWrites)
            {
                throw new InvalidDataException("THPS1 artwork operation exceeds its native-write budget");
            }
        }
    }
}
