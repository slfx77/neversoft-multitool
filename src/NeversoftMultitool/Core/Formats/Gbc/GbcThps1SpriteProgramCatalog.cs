using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>The complete source-owned THPS1 general object-program union.</summary>
public sealed class GbcThps1SpriteProgramCatalog
{
    public const string SupportedSha256 = GbcThps1SpriteCatalog.SupportedSha256;
    public const int SelectorCount = 88;
    public const int CommandCount = 872;
    public const int ProgramRegionBytes = 1709;

    private const int RomBytes = 1024 * 1024;
    private const int DispatcherAddress = 0x2C7C;
    private const int DispatchTableAddress = 0x2F5B;
    private const int DispatcherWindowBytes = DispatchTableAddress + 72 - DispatcherAddress;
    private const int RootTableAddress = 0x5479;
    private const int ProgramWindowOffset = 0x4000 + RootTableAddress;
    private const int ProgramWindowBytes = 0x5BDE - RootTableAddress;

    // Scope: All source-owned general object programs. Structural control paths assume external consumers are
    // ready; actor selection, applied artwork, physics, sound and call timing are separate boundaries

    private static readonly (string Name, int Operands)[] CommandTypes =
    [
        ("stop", 0), ("waitObjectUpdates", 1), ("call", 2), ("return", 0),
        ("jump", 2), ("loopBegin", 1), ("loopEnd", 0), ("clearObject", 0),
        ("timedVelocityY4_4", 2), ("timedVelocityX4_4", 2), ("timedVelocityXY4_4", 3),
        ("stopVelocity", 0), ("setFrameOffset", 1), ("incrementFrameOffset", 0),
        ("decrementFrameOffset", 0), ("xorObjectAttributes", 1), ("toggleVisible", 0),
        ("selectSimpleTimer", 1), ("selectMovementCallback", 1), ("addYIntegerByte", 1),
        ("addXIntegerByte", 1), ("submitTransfer", 1), ("setFrameBase", 1),
        ("requestArtFrame", 1), ("setObject1E", 1), ("setObject0C", 1),
        ("requestSound", 1), ("stopVelocityY", 0), ("show", 0), ("hide", 0),
        ("soundIfVisible", 1), ("timedCameraOrObjectVelocityXY4_4", 3),
        ("setPaletteAddend", 1), ("setArtModeWhenIdle", 1),
        ("flashObjectPalette", 0), ("restoreObjectPalette", 0)
    ];

    private static readonly ushort[] HandlerAddresses =
    [
        0x2CBF, 0x2CC8, 0x2CDE, 0x2CEF, 0x2CFA, 0x2D01, 0x2D0F, 0x2D1F,
        0x2D24, 0x2D34, 0x2D4F, 0x2D7C, 0x2D89, 0x2D94, 0x2D9D, 0x2DA6,
        0x2DB1, 0x2DB9, 0x2DC4, 0x2DCF, 0x2DD4, 0x2DE0, 0x2DF4, 0x2DFF,
        0x2E1C, 0x2E27, 0x2E32, 0x2E3B, 0x2E45, 0x2E4D, 0x2E55, 0x2E68,
        0x2EC4, 0x2ECF, 0x2EE2, 0x2F1B
    ];

    private readonly Dictionary<ushort, Command> _commands;
    private readonly Dictionary<Source, byte[]> _sources = [];

    private GbcThps1SpriteProgramCatalog(ReadOnlyMemory<byte> dispatcher, ReadOnlyMemory<byte> program,
        CancellationToken token)
    {
        RootTable = Register(2, RootTableAddress, SelectorCount * 2);
        ProgramRegion = Register(2, 0x5529, ProgramRegionBytes);
        DispatchTable = Register(0, DispatchTableAddress, 72);
        TimerRootTable = Register(2, 0x5BD6, 2);
        TimerProgram = Register(2, 0x5BD8, 6);
        Dispatcher = Register(0, DispatcherAddress, DispatchTableAddress - DispatcherAddress);
        var roots = Enumerable.Range(0, SelectorCount).Select(i => Word(program.Span, i * 2)).ToArray();
        if (roots.Count(value => value == 0) != 1 || roots.Where(value => value != 0).Min() != 0x5529)
        {
            throw new InvalidDataException("THPS1 program root extent differs");
        }

        _commands = [];
        var pending = new Stack<ushort>(roots.Where(value => value != 0));
        var edges = new List<Edge>();
        var owned = new bool[ProgramRegionBytes];
        while (pending.TryPop(out var pc))
        {
            token.ThrowIfCancellationRequested();
            if (_commands.ContainsKey(pc))
            {
                continue;
            }

            if (pc is < 0x5529 or >= 0x5BD6)
            {
                throw new InvalidDataException("THPS1 program target is outside source ownership");
            }

            var opcode = program.Span[pc - RootTableAddress];
            if ((opcode & 1) != 0 || opcode >= 72)
            {
                throw new InvalidDataException("Invalid THPS1 program opcode");
            }

            var (name, operands) = CommandTypes[opcode / 2];
            var end = pc + operands + 1;
            if (end > 0x5BD6)
            {
                throw new InvalidDataException("THPS1 source command crosses its region");
            }

            for (var at = pc; at < end; at++)
            {
                if (owned[at - 0x5529])
                {
                    throw new InvalidDataException("THPS1 source commands overlap");
                }

                owned[at - 0x5529] = true;
            }

            _commands.Add(pc, new Command(pc, opcode, name, Register(2, pc, operands + 1)));
            if (opcode is 4 or 8)
            {
                AddEdge(Word(program.Span, pc + 1 - RootTableAddress));
            }

            if (opcode is not (0 or 6 or 8 or 14))
            {
                AddEdge((ushort)end);
            }

            void AddEdge(ushort target)
            {
                edges.Add(new Edge(pc, target));
                pending.Push(target);
            }
        }

        if (_commands.Count != CommandCount || owned.Any(value => !value))
        {
            throw new InvalidDataException("THPS1 program union does not exactly cover its source region");
        }

        Commands = Array.AsReadOnly(_commands.Values.OrderBy(command => command.Address).ToArray());
        StaticEdges = edges.OrderBy(edge => edge.Source).ThenBy(edge => edge.Target).ToList().AsReadOnly();
        Handlers = Array.AsReadOnly(CommandTypes.Select((type, i) =>
        {
            if (Word(dispatcher.Span, DispatchTableAddress - DispatcherAddress + i * 2) != HandlerAddresses[i])
            {
                throw new InvalidDataException("THPS1 dispatch handler differs");
            }

            return new Handler((byte)(i * 2), type.Name, type.Operands, HandlerAddresses[i],
                Commands.Any(c => c.Opcode == i * 2));
        }).ToArray());
        Programs = Array.AsReadOnly(roots.Select((address, index) =>
        {
            var pointer = Register(2, RootTableAddress + index * 2, 2);
            if (address == 0)
            {
                return new Program(index, pointer, address, "null", [], []);
            }

            var pc = address;
            ushort? loopStart = null, returnPointer = null;
            byte? loopCount = null;
            var seen = new HashSet<(ushort, ushort?, byte?, ushort?)>();
            var visits = new List<ushort>();
            var dynamicEdges = new List<LoopEdge>();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (seen.Count >= 100000)
                {
                    throw new InvalidDataException("THPS1 structural control walk exceeds its bound");
                }

                if (!seen.Add((pc, loopStart, loopCount, returnPointer)))
                {
                    return Finish("repeatedControlState");
                }

                var command = GetCommand(pc);
                var raw = ReadSource(command.Source);
                visits.Add(pc);
                var next = (ushort)(pc + raw.Length);
                switch (command.Opcode)
                {
                    case 0: return Finish("stop");
                    case 14: return Finish("clearObject");
                    case 4:
                        returnPointer = next;
                        next = Word(raw, 1);
                        break;
                    case 6:
                        if (returnPointer is null)
                        {
                            return Finish("unknownReturnPointer");
                        }

                        next = returnPointer.Value;
                        break;
                    case 8: next = Word(raw, 1); break;
                    case 10:
                        loopCount = raw[1];
                        loopStart = next;
                        break;
                    case 12:
                        if (loopStart is null || loopCount is null)
                        {
                            return Finish("unknownLoopPointer");
                        }

                        loopCount = unchecked((byte)(loopCount.Value - 1));
                        if (loopCount != 0)
                        {
                            next = loopStart.Value;
                        }

                        dynamicEdges.Add(new LoopEdge(pc, next, loopCount.Value));
                        break;
                }

                pc = next;
            }

            Program Finish(string outcome)
            {
                return new Program(index, pointer, address, outcome, visits.AsReadOnly(), dynamicEdges.AsReadOnly());
            }
        }).ToArray());
        Sources = Array.AsReadOnly(_sources.Keys.OrderBy(source => source.RomOffset).ThenBy(source => source.Bytes)
            .ToArray());

        Source Register(byte bank, int address, int length)
        {
            var offset = bank * 16384 + address - (bank == 0 ? 0 : 0x4000);
            var bytes = bank == 0
                ? dispatcher.Span.Slice(address - DispatcherAddress, length).ToArray()
                : program.Span.Slice(address - RootTableAddress, length).ToArray();
            var source = new Source(bank, (ushort)address, offset, length,
                Convert.ToHexStringLower(SHA256.HashData(bytes)));
            _sources.TryAdd(source, bytes);
            return source;
        }
    }

    public string RomSha256 => SupportedSha256;
    public Source RootTable { get; }
    public Source ProgramRegion { get; }
    public Source DispatchTable { get; }
    public Source Dispatcher { get; }
    public Source TimerRootTable { get; }
    public Source TimerProgram { get; }
    public IReadOnlyList<Program> Programs { get; }
    public IReadOnlyList<Command> Commands { get; }
    public IReadOnlyList<Handler> Handlers { get; }
    public IReadOnlyList<Edge> StaticEdges { get; }
    public IReadOnlyList<Source> Sources { get; }

    public static GbcThps1SpriteProgramCatalog Load(ReadOnlySpan<byte> rom, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (rom.Length != RomBytes)
        {
            throw new InvalidDataException("Unsupported THPS1 cartridge size");
        }

        var copy = rom.ToArray();
        if (!GbcThps1SpriteCatalog.IsSupported(copy))
        {
            throw new InvalidDataException("Unverified THPS1 cartridge identity");
        }

        return new GbcThps1SpriteProgramCatalog(copy.AsMemory(DispatcherAddress, DispatcherWindowBytes),
            copy.AsMemory(ProgramWindowOffset, ProgramWindowBytes), token);
    }

    /// <summary>Validates the original cartridge from the borrowed stream and retains only its program sources.</summary>
    internal static GbcThps1SpriteProgramCatalog LoadFrom(Stream rom, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(rom);
        token.ThrowIfCancellationRequested();
        if (rom.CanSeek && rom.Length - rom.Position != RomBytes)
        {
            throw new InvalidDataException("Unsupported THPS1 cartridge size");
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var dispatcher = new byte[DispatcherWindowBytes];
        var program = new byte[ProgramWindowBytes];
        var buffer = new byte[16 * 1024];
        var position = 0;

        HashThrough(DispatcherAddress);
        ReadAndHash(dispatcher);
        HashThrough(ProgramWindowOffset);
        ReadAndHash(program);
        HashThrough(RomBytes);
        token.ThrowIfCancellationRequested();
        if (rom.ReadByte() != -1)
        {
            throw new InvalidDataException("Unsupported THPS1 cartridge size");
        }
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != SupportedSha256)
        {
            throw new InvalidDataException("Unverified THPS1 cartridge identity");
        }

        return new GbcThps1SpriteProgramCatalog(dispatcher, program, token);

        void HashThrough(int end)
        {
            while (position < end)
            {
                ReadAndHash(buffer.AsSpan(0, Math.Min(end - position, buffer.Length)));
            }
        }

        void ReadAndHash(Span<byte> destination)
        {
            token.ThrowIfCancellationRequested();
            rom.ReadExactly(destination);
            hash.AppendData(destination);
            position += destination.Length;
        }
    }

    public Command GetCommand(ushort address)
    {
        return _commands.TryGetValue(address, out var command)
            ? command
            : throw new InvalidDataException("THPS1 program address is not a source command boundary");
    }

    public byte[] ReadSource(Source source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return _sources.TryGetValue(source, out var bytes)
            ? (byte[])bytes.Clone()
            : throw new ArgumentException("Source does not belong to the THPS1 program catalog", nameof(source));
    }

    private static ushort Word(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    }

    public sealed record Source(byte Bank, ushort Address, int RomOffset, int Bytes, string Sha256);

    public sealed record Handler(byte Opcode, string Name, int OperandBytes, ushort Address, bool Used);

    public sealed record Command(ushort Address, byte Opcode, string Name, Source Source);

    public sealed record Edge(ushort Source, ushort Target);

    public sealed record LoopEdge(ushort Source, ushort Target, byte Remaining);

    public sealed record Program(
        int Index,
        Source Pointer,
        ushort Address,
        string ControlOutcome,
        IReadOnlyList<ushort> ControlCommands,
        IReadOnlyList<LoopEdge> DynamicEdges)
    {
        public bool IsNull => Address == 0;
    }
}
