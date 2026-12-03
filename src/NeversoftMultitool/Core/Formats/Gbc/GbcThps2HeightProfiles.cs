using System.Buffers.Binary;
using System.Security.Cryptography;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     The four group-1 word prefixes consumed by original 2E71. Each ends at
///     an independently owned counted record. These bounds do not imply that
///     every index is reachable or aligned with rendered background pixels.
/// </summary>
public sealed class GbcThps2HeightProfiles
{
    public const string SupportedSha256 = GbcThps2LevelCatalog.SupportedSha256;
    public const int NativeControlBytes = 5;
    public const int NativeWrapperBytes = 9;
    public const string CoordinatePolicy =
        "Canonical indices select only the owned word prefix. Native input doubles world X modulo 65536, preserving bit-15 aliases only when the resulting two-byte read remains owned. Authored camera bounds are separate evidence and do not authorize profile reads.";

    private readonly Dictionary<Source, byte[]> _sources = [];

    private GbcThps2HeightProfiles(ReadOnlySpan<byte> rom, CancellationToken token)
    {
        Consumer = Add(rom, 0, 0x2E71, 0x3B);
        Wrapper = Add(rom, 0, 0x2E64, 13);
        Mapper = Add(rom, 0, 0x12C2, 11);
        BoundaryConsumer = Add(rom, 0, 0x323C, 0x6C);
        CameraConsumer = Add(rom, 0, 0x1854, 18);
        StageScriptSelector = Add(rom, 0, 0x1E28, 28);
        CameraCommandDispatch = Add(rom, 0, 0x1984, 2);
        int[] scriptEnds = [0x1EFE, 0x1F29, 0x1F54, 0x1F80];
        ReadOnlySpan<byte> cameraPrefix = [0x16, 0x02];
        var levels = new List<Level>();
        for (var global = 0; global <= 6; global += 2)
        {
            token.ThrowIfCancellationRequested();
            var selection = Add(rom, 6, 0x4BBB + global * 2, 2);
            var selector = _sources[selection][1];
            var root = Add(rom, 8, 0x6DFC + selector * 3, 3);
            var far = _sources[root];
            var bank = far[0];
            var start = BinaryPrimitives.ReadUInt16LittleEndian(far.AsSpan(1));
            var boundaryPointer = Add(rom, 11, 0x4758 + selector * 3, 3);
            var boundary = _sources[boundaryPointer];
            var end = BinaryPrimitives.ReadUInt16LittleEndian(boundary.AsSpan(1));
            var data = Add(rom, bank, start, end - start);
            var count = rom[data.RomOffset + data.Bytes];
            var following = Add(rom, bank, end, 1 + count * 4);
            var opposite = Add(rom, 11, 0x474C + selector * 3, 3);
            var oppositeBytes = _sources[opposite];
            if (_sources[selection][0] != 1 || selector != levels.Count || boundary[0] != bank ||
                start >= end || (data.Bytes & 1) != 0 || oppositeBytes[0] != bank ||
                BinaryPrimitives.ReadUInt16LittleEndian(oppositeBytes.AsSpan(1)) != end + following.Bytes)
            {
                throw new InvalidDataException("Unverified THPS2 height-profile ownership");
            }

            var scriptPointer = Add(rom, 0, 0x1E4A + selector * 2, 2);
            var scriptAddress = BinaryPrimitives.ReadUInt16LittleEndian(_sources[scriptPointer]);
            var script = Add(rom, 0, scriptAddress, scriptEnds[selector] - scriptAddress);
            var commandOffset = _sources[script].AsSpan().IndexOf(cameraPrefix);
            if (commandOffset < 0)
            {
                throw new InvalidDataException("Unverified THPS2 authored camera command");
            }

            var command = Add(rom, 0, scriptAddress + commandOffset, 10);
            var camera = _sources[command].AsSpan(2);
            var bounds = new CameraBounds(BinaryPrimitives.ReadUInt16LittleEndian(camera),
                BinaryPrimitives.ReadUInt16LittleEndian(camera[2..]),
                BinaryPrimitives.ReadUInt16LittleEndian(camera[4..]),
                BinaryPrimitives.ReadUInt16LittleEndian(camera[6..]));
            levels.Add(new Level(global, selector, selection, root, data, data.Bytes / 2,
                boundaryPointer, following, count, opposite, scriptPointer, script, command, bounds));
        }

        token.ThrowIfCancellationRequested();
        Levels = levels.AsReadOnly();
    }

    public Source Consumer { get; }
    public Source Wrapper { get; }
    public Source Mapper { get; }
    public Source BoundaryConsumer { get; }
    public Source CameraConsumer { get; }
    public Source StageScriptSelector { get; }
    public Source CameraCommandDispatch { get; }
    public IReadOnlyList<Level> Levels { get; }
    public static IReadOnlyList<ushort> NativeAddresses { get; } =
        Array.AsReadOnly<ushort>([0xC008, 0xC009, 0xC021, 0xC5F5, 0xFFFA]);
    public static IReadOnlyList<ushort> WrapperAddresses { get; } =
        Array.AsReadOnly<ushort>([0xC008, 0xC009, 0xC021, 0xC5F5, 0xFFFA, 0xC198, 0xC199, 0xC91E, 0xC91F]);

    public static GbcThps2HeightProfiles Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != 2097152)
        {
            throw new InvalidDataException("Unverified THPS2 height-profile cartridge extent");
        }

        var owned = rom.ToArray();
        if (Convert.ToHexStringLower(SHA256.HashData(owned)) != SupportedSha256)
        {
            throw new InvalidDataException("Unverified THPS2 height-profile cartridge identity");
        }

        return FromVerifiedCartridge(owned, token);
    }

    /// <summary>Builds profile metadata from the level catalog's already verified cartridge snapshot.</summary>
    internal static GbcThps2HeightProfiles FromVerifiedCartridge(ReadOnlySpan<byte> rom,
        CancellationToken token = default) => new(rom, token);

    /// <summary>Plots the original profile with one opaque pixel at each X index and its stored Y.</summary>
    internal DecodedImage RenderDiagnostic(int globalLevel, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var level = GetLevel(globalLevel);
        var data = _sources[level.Data];
        var width = level.WordCount;
        var height = 1;
        for (var x = 0; x < width; x++)
        {
            token.ThrowIfCancellationRequested();
            height = Math.Max(height, ReadHeight(x) + 1);
        }

        // The exact supported profiles reach at most 4,304 columns and 528 rows.
        var pixels = new byte[checked(width * height * 4)];
        ReadOnlySpan<byte> marker = [255, 192, 64, 255];
        for (var x = 0; x < width; x++)
        {
            token.ThrowIfCancellationRequested();
            var pixel = (ReadHeight(x) * width + x) * 4;
            marker.CopyTo(pixels.AsSpan(pixel, 4));
        }
        return new DecodedImage(width, height, pixels);

        ushort ReadHeight(int x) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(x * sizeof(ushort), sizeof(ushort)));
    }

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var bytes)
            ? (byte[])bytes.Clone()
            : throw new ArgumentException("Source is not owned by this height-profile catalog", nameof(source));
    }

    public Sample Query(int globalLevel, int index, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var level = GetLevel(globalLevel);
        if (index < 0 || index >= level.WordCount)
        {
            throw new ArgumentOutOfRangeException(nameof(index), "Index must select an owned height word");
        }

        return ReadSample(level, (ushort)index);
    }

    private Level GetLevel(int globalLevel) => Levels.FirstOrDefault(value => value.GlobalLevel == globalLevel)
        ?? throw new ArgumentOutOfRangeException(nameof(globalLevel), "Height-profile levels are global IDs 0, 2, 4 and 6");

    /// <summary>
    ///     Projects direct entry 2E71. The five bytes are C008/C009, C021,
    ///     C5F5 and FFFA; incoming HL is worldX. The actual bank may differ
    ///     from C021. Both end at the incoming shadow. Stack and timing are external.
    /// </summary>
    public CallResult QueryNative(ReadOnlySpan<byte> nativeControl, ushort worldX, byte actualRomBank,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (nativeControl.Length != NativeControlBytes)
        {
            throw new ArgumentException("Height-profile state requires five native control bytes", nameof(nativeControl));
        }

        return Execute(nativeControl.ToArray(), worldX, actualRomBank, false, token);
    }

    /// <summary>
    ///     Projects wrapper 2E64: the five control bytes followed by C198/C199
    ///     and C91E/C91F. Camera X plus object X wraps modulo 65536.
    /// </summary>
    public CallResult QueryFromObject(ReadOnlySpan<byte> nativeControl, byte actualRomBank,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (nativeControl.Length != NativeWrapperBytes)
        {
            throw new ArgumentException("Height-profile wrapper requires nine native control bytes", nameof(nativeControl));
        }

        var camera = BinaryPrimitives.ReadUInt16LittleEndian(nativeControl[5..]);
        var screen = BinaryPrimitives.ReadUInt16LittleEndian(nativeControl[7..]);
        return Execute(nativeControl.ToArray(), (ushort)((camera + screen) & 0xFFFF), actualRomBank, true, token);
    }

    private CallResult Execute(byte[] state, ushort worldX, byte actualRomBank, bool wrapper,
        CancellationToken token)
    {
        if (actualRomBank >= 128)
        {
            throw new ArgumentOutOfRangeException(nameof(actualRomBank), "ROM bank must be within the verified cartridge");
        }

        if (state[2] >= 128 || state[3] >= Levels.Count)
        {
            throw new InvalidDataException("Unregistered THPS2 height-profile bank shadow or selector");
        }

        var level = Levels[state[3]];
        var sample = ReadSample(level, worldX);
        var shadow = state[2];
        BinaryPrimitives.WriteUInt16LittleEndian(state, worldX);
        state[4] = shadow;
        var writes = new List<NativeWrite>
        {
            new(0x2E72, 0xC008, state[0]), new(0x2E76, 0xC009, state[1]), new(0x2E7C, 0xFFFA, shadow)
        };
        SelectBank(8);
        SelectBank((byte)level.Data.Bank);
        SelectBank(shadow);
        var flags = (sample.ByteOffset >> 8 == 0 ? 0x80 : 0) |
                    ((level.Data.Address & 0xFFF) + (sample.ByteOffset & 0xFFF) > 0xFFF ? 0x20 : 0) |
                    (level.Data.Address + sample.ByteOffset > 0xFFFF ? 0x10 : 0);
        var registers = new Registers((byte)(sample.Word & 0xFF), (byte)flags, (ushort)sample.ByteOffset,
            sample.Word, (ushort)(sample.SourceAddress + 1));
        token.ThrowIfCancellationRequested();
        return new CallResult(new Snapshot(state, shadow), sample, registers, writes.AsReadOnly(), wrapper);

        void SelectBank(byte bank)
        {
            writes.Add(new NativeWrite(0x12C2, 0xC021, bank));
            writes.Add(new NativeWrite(0x12C5, 0x2000, bank));
            writes.Add(new NativeWrite(0x12C9, 0x3000, 0));
        }
    }

    private Sample ReadSample(Level level, ushort worldX)
    {
        var offset = (worldX * 2) & 0xFFFF;
        if (offset + 2 > level.Data.Bytes)
        {
            throw new ArgumentOutOfRangeException(nameof(worldX), "Native read crosses the owned height-word prefix");
        }

        return new Sample(level.GlobalLevel, level.Selector, worldX, offset / 2, level.Data, offset,
            BinaryPrimitives.ReadUInt16LittleEndian(_sources[level.Data].AsSpan(offset, 2)));
    }

    private Source Add(ReadOnlySpan<byte> rom, int bank, int address, int count)
    {
        var minimum = bank == 0 ? 0 : 0x4000;
        var maximum = bank == 0 ? 0x4000 : 0x8000;
        if (bank is < 0 or >= 128 || address < minimum || count <= 0 || address > maximum - count)
        {
            throw new InvalidDataException("Height-profile source crosses its physical ROM bank");
        }

        var offset = bank == 0 ? address : bank * 16384 + address - 0x4000;
        var data = rom.Slice(offset, count).ToArray();
        var source = new Source(bank, (ushort)address, offset, count,
            Convert.ToHexStringLower(SHA256.HashData(data)));
        _sources[source] = data;
        return source;
    }

    public sealed record Source(int Bank, ushort Address, int RomOffset, int Bytes, string Sha256);
    public sealed record CameraBounds(ushort MinimumY, ushort MaximumY, ushort MinimumX, ushort MaximumX);
    public sealed record Level(int GlobalLevel, int Selector, Source Selection, Source Root, Source Data, int WordCount,
        Source BoundaryPointer, Source FollowingRecord, int FollowingRecordCount, Source OppositeDirectionPointer,
        Source CameraScriptPointer, Source CameraScript, Source CameraCommand, CameraBounds AuthoredCameraBounds);
    public sealed record Sample(int GlobalLevel, int Selector, ushort WorldX, int CanonicalIndex, Source Data,
        int ByteOffset, ushort Word)
    {
        public ushort SourceAddress => (ushort)(Data.Address + ByteOffset);
        public int SourceRomOffset => Data.RomOffset + ByteOffset;
    }

    public sealed record NativeWrite(ushort InstructionAddress, ushort Address, byte Value);
    public sealed record Registers(byte A, byte F, ushort BC, ushort DE, ushort HL);
    public sealed record CallResult(Snapshot State, Sample Sample, Registers Registers,
        IReadOnlyList<NativeWrite> OrderedWrites, bool UsesCameraWrapper);

    public sealed class Snapshot
    {
        private readonly byte[] _bytes;

        internal Snapshot(byte[] bytes, byte bank)
        {
            _bytes = (byte[])bytes.Clone();
            NativeControl = Array.AsReadOnly(_bytes);
            RomBank = bank;
        }

        public IReadOnlyList<byte> NativeControl { get; }
        public byte RomBank { get; }
        public byte[] CopyNativeControl() => (byte[])_bytes.Clone();
    }
}
