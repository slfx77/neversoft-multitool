using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Eight source-owned short frame programs consumed by original 2AA6, independently of general scripts.</summary>
public sealed class GbcThps2FrameProgramCatalog
{
    public const int ProgramCount = 8;
    public const string SupportedSha256 = GbcThps2SpriteCatalog.SupportedSha256;
    internal const int RomBytes = 2_097_152;
    private readonly Dictionary<Source, byte[]> _sources = [];

    private GbcThps2FrameProgramCatalog(ReadOnlySpan<byte> rom)
    {
        RootTable = Add(4, 0x4000, rom.Slice(0x10000, 16));
        Dispatcher = Add(0, 0x2AA6, rom.Slice(0x2AA6, 0x2B32 - 0x2AA6));
        Wrapper = Add(0, 0x275F, rom.Slice(0x275F, 15));
        RequestHelper = Add(0, 0x24CA, rom.Slice(0x24CA, 0x2502 - 0x24CA));
        var programs = new List<Program>();
        for (var index = 0; index < ProgramCount; index++)
        {
            var pointer = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(0x10000 + index * 2, 2));
            var end = index + 1 < ProgramCount
                ? BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(0x10000 + (index + 1) * 2, 2))
                : 0x4038;
            var cursor = (int)pointer;
            var records = new List<Record>();
            while (cursor < end)
            {
                var duration = rom[0xC000 + cursor];
                var value = rom[0xC000 + cursor + 1];
                // Native 2ADD/2ADE read two bytes even at a one-byte FE terminator.
                var source = Add(4, cursor, rom.Slice(0xC000 + cursor, 2));
                records.Add(new Record((byte)(cursor - pointer), duration, value, source));
                cursor += duration == 254 ? 1 : 2;
                if (duration == 254)
                {
                    break;
                }
            }

            if (cursor != end || records[^1].Duration != 254)
            {
                throw new InvalidDataException("Unverified THPS2 frame-program extent");
            }

            programs.Add(new Program(index, pointer, Add(4, pointer, rom.Slice(0xC000 + pointer, end - pointer)),
                records.AsReadOnly()));
        }

        Programs = programs.AsReadOnly();
    }

    public Source RootTable { get; }
    public Source Dispatcher { get; }
    public Source Wrapper { get; }
    public Source RequestHelper { get; }
    public IReadOnlyList<Program> Programs { get; }

    public static GbcThps2FrameProgramCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != RomBytes)
        {
            throw new InvalidDataException("Unverified THPS2 GBC cartridge identity");
        }

        return VerifyAndParse(rom.ToArray(), token);
    }

    internal static GbcThps2FrameProgramCatalog LoadFrom(Stream rom, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(rom);
        token.ThrowIfCancellationRequested();
        if (rom.CanSeek && rom.Length - rom.Position != RomBytes)
        {
            throw new InvalidDataException("Unverified THPS2 GBC cartridge identity");
        }
        var owned = new byte[RomBytes];
        const int chunkBytes = 32 * 1024;
        for (var offset = 0; offset < owned.Length; offset += chunkBytes)
        {
            token.ThrowIfCancellationRequested();
            rom.ReadExactly(owned.AsSpan(offset, Math.Min(chunkBytes, owned.Length - offset)));
        }
        token.ThrowIfCancellationRequested();
        if (rom.ReadByte() != -1)
        {
            throw new InvalidDataException("Unverified THPS2 GBC cartridge identity");
        }
        return VerifyAndParse(owned, token);
    }

    private static GbcThps2FrameProgramCatalog VerifyAndParse(byte[] owned, CancellationToken token)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(owned)) != SupportedSha256)
        {
            throw new InvalidDataException("Unverified THPS2 GBC cartridge identity");
        }

        token.ThrowIfCancellationRequested();
        return new GbcThps2FrameProgramCatalog(owned);
    }

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!_sources.TryGetValue(source, out var bytes))
        {
            throw new ArgumentException("Source is not registered by this frame-program catalog", nameof(source));
        }

        return (byte[])bytes.Clone();
    }

    private Source Add(int bank, int address, ReadOnlySpan<byte> bytes)
    {
        var source = new Source(bank, (ushort)address, bank == 0 ? address : bank * 16384 + address - 0x4000,
            bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        _sources[source] = bytes.ToArray();
        return source;
    }

    public sealed record Source(int Bank, ushort Address, int RomOffset, int Bytes, string Sha256);
    public sealed record Record(byte Offset, byte Duration, byte Value, Source Source);
    public sealed record Program(int Index, ushort Address, Source Source, IReadOnlyList<Record> Records);
}
