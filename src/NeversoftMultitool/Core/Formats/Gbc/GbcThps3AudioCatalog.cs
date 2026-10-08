using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Verified THPS3 audio selectors and direct wave resources; sequence starts retain bank ownership.</summary>
public sealed class GbcThps3AudioCatalog
{
    public const string SupportedSha256 = "1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec";
    public const int SupportedRomBytes = 1048576;
    public const int GameSelectorCount = 43;
    public const int StreamCount = 8;
    public const int WaveBlockBytes = 16;

    public const string SequenceExtentPolicy =
        "Catalog retains source order-list starts; command/instrument asset extents and clock duration are not inferred from neighboring pointers";

    public const string SecondaryExtentPolicy =
        "Source pattern/event-stream starts only; command, loop and instrument extents are not inferred from neighboring pointers";

    public const string StreamExtentPolicy =
        "Exact blockCount*16 bytes copied by the native timer, including the final copied/retriggered block whose channel is then unpanned; no audible duration is inferred";

    public const string NibblePolicy =
        "Upper then lower nibble as unsigned 0..15 values in wave-RAM memory order; no trigger/sample-buffer, DAC, mixing, filtering, timing or PCM rendering";

    private readonly byte[] _rom;

    private GbcThps3AudioCatalog(byte[] rom, GameSelector[] selectors, Driver[] drivers, WaveStream[] streams)
    {
        _rom = rom;
        GameSelectors = Array.AsReadOnly(selectors);
        Drivers = Array.AsReadOnly(drivers);
        Streams = Array.AsReadOnly(streams);
        GameSelectorTable = CreateSourceRange(rom, 0, 0x2140, GameSelectorCount * 2);
        StreamDescriptorTable = CreateSourceRange(rom, 0x3D, 0x54BE, StreamCount * 6);
    }

    public string RomSha256 => SupportedSha256;
    public string TitleId => "thps3-gbc";
    public IReadOnlyList<GameSelector> GameSelectors { get; }
    public IReadOnlyList<Driver> Drivers { get; }
    public IReadOnlyList<WaveStream> Streams { get; }
    public SourceRange GameSelectorTable { get; }
    public SourceRange StreamDescriptorTable { get; }

    public static GbcThps3AudioCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != SupportedRomBytes)
        {
            throw new InvalidDataException("Unverified THPS3 GBC audio cartridge");
        }

        var bytes = rom.ToArray();
        if (Hash(bytes) != SupportedSha256)
        {
            throw new InvalidDataException("Unverified THPS3 GBC audio cartridge");
        }

        GbcCartridgeHeader.Read(bytes);
        var selectors = new GameSelector[GameSelectorCount];
        for (var index = 0; index < selectors.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var at = 0x2140 + index * 2;
            var flags = bytes[at];
            if ((flags & ~0x83) != 0)
            {
                throw new InvalidDataException("Unknown THPS3 audio selector flags");
            }

            selectors[index] = new GameSelector(index, CreateSourceRange(bytes, 0, at, 2), flags, bytes[at + 1],
                (flags & 1) != 0 ? 0xC974 : 0xC975, true, (flags & 1) == 0,
                (flags & 0x80) != 0 ? 0x3D : 0x3F, (byte)((flags & 0x80) | ((flags >> 1) & 1)),
                (flags & 2) != 0 ? 0x4003 : 0x4000);
        }

        var drivers = new[] { ReadDriver(bytes, 0x3D, token), ReadDriver(bytes, 0x3F, token) };
        var streams = new WaveStream[StreamCount];
        for (var index = 0; index < streams.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var descriptor = CreateSourceRange(bytes, 0x3D, 0x54BE + index * 6, 6);
            var raw = bytes.AsSpan(descriptor.RomOffset, descriptor.Bytes);
            var pointer = BinaryPrimitives.ReadUInt16LittleEndian(raw[1..]);
            var blocks = BinaryPrimitives.ReadUInt16LittleEndian(raw[3..]);
            if (raw[0] > 1 || blocks is < 1 or > 1024 || raw[5] is not (0x3D or 0x3E))
            {
                throw new InvalidDataException("Invalid THPS3 wave descriptor");
            }

            streams[index] = new WaveStream(index, descriptor, raw[0],
                CreateSourceRange(bytes, raw[5], pointer, blocks * WaveBlockBytes),
                blocks, blocks * 32, [], StreamExtentPolicy);
        }

        if (streams.Where(stream => stream.Source.Bank == 0x3D).Min(stream => stream.Source.Address) != 0x54EE)
        {
            throw new InvalidDataException("THPS3 stream table no longer ends at its first referenced payload");
        }

        for (var index = 0; index < streams.Length; index++)
        {
            var item = streams[index];
            var overlaps = streams.Where(other => other.Index != index)
                .Select(other => new Overlap(other.Index, Math.Min(item.Source.RomOffset + item.Source.Bytes,
                                                              other.Source.RomOffset + other.Source.Bytes) -
                                                          Math.Max(item.Source.RomOffset, other.Source.RomOffset)))
                .Where(overlap => overlap.Bytes > 0).ToArray();
            streams[index] = item with { Overlaps = Array.AsReadOnly(overlaps) };
        }

        return new GbcThps3AudioCatalog(bytes, selectors, drivers, streams);
    }

    public byte[] ReadGameSelectorTable()
    {
        return Copy(GameSelectorTable);
    }

    public byte[] ReadStreamDescriptorTable()
    {
        return Copy(StreamDescriptorTable);
    }

    public byte[] ReadPrimaryTable(int bank)
    {
        return Copy(GetDriver(bank).PrimaryTable);
    }

    public byte[] ReadSecondaryTable(int bank)
    {
        return Copy(GetDriver(bank).SecondaryTable);
    }

    public byte[] ReadSequenceDescriptor(int bank, int index)
    {
        var driver = GetDriver(bank);
        if ((uint)index >= driver.Sequences.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        return Copy(driver.Sequences[index].Source);
    }

    public byte[] ReadStreamDescriptor(int index)
    {
        return Copy(GetStream(index).Descriptor);
    }

    public byte[] ReadPackedStream(int index)
    {
        return Copy(GetStream(index).Source);
    }

    public byte[] ReadNibbleIndices(int index)
    {
        var packed = ReadPackedStream(index);
        var values = new byte[packed.Length * 2];
        for (var i = 0; i < packed.Length; i++)
        {
            values[i * 2] = (byte)(packed[i] >> 4);
            values[i * 2 + 1] = (byte)(packed[i] & 15);
        }

        return values;
    }

    public SourceBlock GetBlock(int streamIndex, int blockIndex)
    {
        var stream = GetStream(streamIndex);
        if ((uint)blockIndex >= stream.Blocks)
        {
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        }

        return new SourceBlock(streamIndex, blockIndex, CreateSourceRange(_rom, stream.Source.Bank,
            stream.Source.Address + blockIndex * WaveBlockBytes, WaveBlockBytes));
    }

    public byte[] ReadBlock(int streamIndex, int blockIndex)
    {
        return Copy(GetBlock(streamIndex, blockIndex).Source);
    }

    internal byte[] ReadBank3FSequencerMemory()
    {
        var memory = new byte[0x8000];
        _rom.AsSpan(0, 0x4000).CopyTo(memory);
        _rom.AsSpan(0xFC000, 0x4000).CopyTo(memory.AsSpan(0x4000));
        return memory;
    }

    internal byte[] ReadBank3DSequencerMemory()
    {
        var memory = new byte[0x8000];
        _rom.AsSpan(0, 0x4000).CopyTo(memory);
        _rom.AsSpan(0xF4000, 0x4000).CopyTo(memory.AsSpan(0x4000));
        return memory;
    }

    internal SourceBlock ResolvePendingBlock(int bank, int pointer, int remaining)
    {
        foreach (var stream in Streams)
        {
            var displacement = pointer - stream.Source.Address;
            if (stream.Source.Bank == bank && displacement >= 0 && displacement < stream.Source.Bytes
                && displacement % WaveBlockBytes == 0 && remaining == stream.Blocks - displacement / WaveBlockBytes)
            {
                return GetBlock(stream.Index, displacement / WaveBlockBytes);
            }
        }

        throw new InvalidDataException("Native wave pointer/count does not resolve within a verified stream");
    }

    internal WaveStream GetStream(int index)
    {
        return (uint)index < Streams.Count
            ? Streams[index]
            : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private Driver GetDriver(int bank)
    {
        return Drivers.FirstOrDefault(driver => driver.Bank == bank)
               ?? throw new ArgumentOutOfRangeException(nameof(bank));
    }

    private byte[] Copy(SourceRange range)
    {
        return _rom.AsSpan(range.RomOffset, range.Bytes).ToArray();
    }

    private static Driver ReadDriver(byte[] rom, int bank, CancellationToken token)
    {
        var first = bank == 0x3D ? 0x485A : 0x4A07;
        var end = bank == 0x3D ? 0x4A1A : 0x4A69;
        var sequences = new Sequence[(end - first) / 14];
        for (var index = 0; index < sequences.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var range = CreateSourceRange(rom, bank, first + index * 14, 14);
            var raw = rom.AsSpan(range.RomOffset, range.Bytes);
            var mask = raw[1];
            if ((mask & 0xF0) != 0)
            {
                throw new InvalidDataException("Unknown THPS3 sequence channel mask");
            }

            var channels = new Channel[4];
            var cursor = 2;
            for (var channel = 0; channel < channels.Length; channel++)
            {
                if ((mask & (1 << channel)) == 0)
                {
                    channels[channel] = new Channel(channel, false, null, null);
                }
                else
                {
                    var pointer = BinaryPrimitives.ReadUInt16LittleEndian(raw[cursor..]);
                    CreateSourceRange(rom, bank, pointer, 1);
                    channels[channel] =
                        new Channel(channel, true, pointer, CreateSourceRange(rom, bank, range.Address + cursor, 2));
                    cursor += 2;
                }
            }

            WaveInitialization? wave = null;
            if (bank == 0x3F && (mask & 4) != 0)
            {
                var envelope = BinaryPrimitives.ReadUInt16LittleEndian(raw[cursor..]);
                var pointer = BinaryPrimitives.ReadUInt16LittleEndian(raw[(cursor + 2)..]);
                CreateSourceRange(rom, bank, envelope, 1);
                wave = new WaveInitialization(envelope, CreateSourceRange(rom, bank, range.Address + cursor, 2),
                    CreateSourceRange(rom, bank, range.Address + cursor + 2, 2), CreateSourceRange(rom, bank, pointer, 16));
                cursor += 4;
            }

            sequences[index] = new Sequence(index, range, raw[0], mask, Array.AsReadOnly(channels), wave,
                cursor, CreateSourceRange(rom, bank, range.Address + cursor, 14 - cursor), SequenceExtentPolicy);
        }

        var secondaryBase = bank == 0x3D ? 0x4850 : 0x4987;
        var secondary = new SecondaryEffect[bank == 0x3D ? 1 : 32];
        for (var index = 0; index < secondary.Length; index++)
        {
            var range = CreateSourceRange(rom, bank, secondaryBase + index * 4, 4);
            var raw = rom.AsSpan(range.RomOffset, range.Bytes);
            var pointer = BinaryPrimitives.ReadUInt16LittleEndian(raw[1..]);
            CreateSourceRange(rom, bank, pointer, 1);
            if (raw[3] is not (2 or 3))
            {
                throw new InvalidDataException("Unknown THPS3 secondary effect channel");
            }

            secondary[index] = new SecondaryEffect(bank == 0x3D ? 31 : index, range, raw[0], pointer, raw[3],
                raw[3] == 2 ? "pulse2" : "noise", SecondaryExtentPolicy);
        }

        return new Driver(bank, CreateSourceRange(rom, bank, 0x4000, 0x4000), CreateSourceRange(rom, bank, first, end - first),
            CreateSourceRange(rom, bank, secondaryBase, secondary.Length * 4), bank == 0x3D ? CreateSourceRange(rom, bank, 0x4854, 6) : null,
            Array.AsReadOnly(sequences), Array.AsReadOnly(secondary));
    }

    private static SourceRange CreateSourceRange(byte[] rom, int bank, int address, int bytes)
    {
        var limit = bank == 0 ? 0x4000 : 0x8000;
        if (bank is < 0 or >= 64 || address < (bank == 0 ? 0 : 0x4000)
                                 || address > limit || bytes < 0 || bytes > limit - address)
        {
            throw new InvalidDataException("THPS3 audio source range leaves its ROM bank");
        }

        var offset = bank == 0 ? address : bank * 0x4000 + address - 0x4000;
        return new SourceRange(bank, address, offset, bytes, Hash(rom.AsSpan(offset, bytes)));
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public sealed record SourceRange(int Bank, int Address, int RomOffset, int Bytes, string Sha256);

    public sealed record GameSelector(
        int Index,
        SourceRange Source,
        byte Flags,
        byte Selection,
        int EnableAddress,
        bool ComparesRetainedSelection,
        bool UpdatesRetainedSelection,
        int DriverBank,
        byte QueueB,
        int DriverEntry);

    public sealed record Channel(int Index, bool ReplacesOrderList, int? OrderAddress, SourceRange? PointerSource);

    public sealed record WaveInitialization(
        int EnvelopeAddress,
        SourceRange EnvelopePointerSource,
        SourceRange WavePointerSource,
        SourceRange Wave);

    public sealed record Sequence(
        int Index,
        SourceRange Source,
        byte RateDivider,
        byte ChannelMask,
        IReadOnlyList<Channel> Channels,
        WaveInitialization? WaveInitialization,
        int BytesRead,
        SourceRange UnreadTail,
        string ExtentPolicy);

    public sealed record SecondaryEffect(
        int Index,
        SourceRange Source,
        byte Priority,
        int PatternAddress,
        byte NativeChannelValue,
        string Channel,
        string ExtentPolicy);

    public sealed record Driver(
        int Bank,
        SourceRange Source,
        SourceRange PrimaryTable,
        SourceRange SecondaryTable,
        SourceRange? UnresolvedSecondaryTail,
        IReadOnlyList<Sequence> Sequences,
        IReadOnlyList<SecondaryEffect> SecondaryEffects);

    public sealed record Overlap(int OtherStreamIndex, int Bytes);

    public sealed record WaveStream(
        int Index,
        SourceRange Descriptor,
        byte Priority,
        SourceRange Source,
        int Blocks,
        int StoredNibbles,
        IReadOnlyList<Overlap> Overlaps,
        string ExtentPolicy);

    public sealed record SourceBlock(int StreamIndex, int BlockIndex, SourceRange Source);
}
