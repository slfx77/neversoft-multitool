namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps3MapCopyCatalog
{
    internal int GetContextLevel(int context)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(context);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(context, ContextCount);
        return context == DescriptorCount ? GeneratedProgram.LevelIndex : Descriptors[context].LevelIndex;
    }

    internal (byte[] InitialWram, byte[] ResultingWram) ProjectContext(int context, CancellationToken token,
        Action<ProjectionStep>? observeStep = null)
    {
        var initial = CreateInitialWram(GetContextLevel(context), token);
        var generated = context == DescriptorCount;
        var state = generated ? (byte[])initial.Clone() : initial;
        var stepCount = generated ? GeneratedDescriptors.Count : 1;
        for (var ordinal = 0; ordinal < stepCount; ordinal++)
        {
            token.ThrowIfCancellationRequested();
            var raw = Convert.FromHexString(generated ? GeneratedDescriptors[ordinal].RawHex : Descriptors[context].RawHex);
            if (generated)
            {
                raw.CopyTo(state, GeneratedProgram.DescriptorAddress - 0xC000);
            }

            var result = generated
                ? ApplyGeneratedDescriptor(ordinal, state, token: token)
                : ApplyDescriptor(context, state, token: token);
            var next = result.ReadWram();
            observeStep?.Invoke(new ProjectionStep(ordinal, raw, state, result, next));
            state = next;
        }

        return (initial, state);
    }

    // The observer consumes the WRAM arrays during the callback, before the next generated descriptor is installed.
    internal sealed record ProjectionStep(int Ordinal, byte[] Descriptor, byte[] Before, CopyResult Copy, byte[] After);

    public CopyResult ApplyDescriptor(int index, ReadOnlySpan<byte> wram, int initialWramBank = 1,
        int cellLimit = 4096, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, DescriptorCount);
        var descriptor = Descriptors[index];
        return Apply(wram, descriptor.Copy, (ushort)descriptor.Source.Address, initialWramBank,
            cellLimit, descriptor.Source, null, token);
    }

    public CopyResult ApplyGeneratedDescriptor(int ordinal, ReadOnlySpan<byte> wram, int initialWramBank = 1,
        int cellLimit = 4096, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(ordinal, GeneratedDescriptorCount);
        var descriptor = GeneratedDescriptors[ordinal];
        var raw = Convert.FromHexString(descriptor.RawHex);
        var snapshot = Snapshot(wram);
        ValidateRawDescriptor(snapshot, raw, descriptor.DescriptorAddress);
        return Apply(snapshot, descriptor.Copy, descriptor.DescriptorAddress, initialWramBank,
            cellLimit, null, descriptor.ProducerSource, token);
    }

    public CopyResult ApplyRawDescriptor(ReadOnlySpan<byte> wram, ReadOnlySpan<byte> descriptor,
        ushort descriptorAddress, int initialWramBank = 1, int cellLimit = 4096,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (descriptor.Length != 10)
        {
            throw new ArgumentException("Map-copy descriptor requires exactly ten bytes", nameof(descriptor));
        }

        var raw = descriptor.ToArray();
        var snapshot = Snapshot(wram);
        ValidateRawDescriptor(snapshot, raw, descriptorAddress);
        return Apply(snapshot, Parse(raw), descriptorAddress, initialWramBank, cellLimit, null, null, token);
    }

    private static byte[] Snapshot(ReadOnlySpan<byte> wram)
    {
        if (wram.Length != WramBytes)
        {
            throw new ArgumentException("Requires exactly 32768 WRAM bytes", nameof(wram));
        }

        return wram.ToArray();
    }

    private static void ValidateRawDescriptor(ReadOnlySpan<byte> wram, ReadOnlySpan<byte> raw, ushort address)
    {
        if (wram.Length != WramBytes || raw.Length != 10)
        {
            throw new ArgumentException("Requires exactly 32768 WRAM bytes and ten descriptor bytes");
        }

        if (address is < 0xC000 or > 0xCFF6)
        {
            throw new ArgumentOutOfRangeException(nameof(address), "Raw descriptor must reside in fixed WRAM");
        }

        if (!wram.Slice(address - 0xC000, 10).SequenceEqual(raw))
        {
            throw new InvalidDataException("Raw descriptor does not match the supplied fixed WRAM");
        }
    }

    private static CopyResult Apply(ReadOnlySpan<byte> input, CopyDescriptor descriptor, ushort address,
        int initialBank, int cellLimit, Source? descriptorSource, Source? producerSource, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (input.Length != WramBytes)
        {
            throw new ArgumentException("Requires exactly 32768 WRAM bytes", nameof(input));
        }

        if (initialBank is < 1 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(initialBank), "Selected WRAM page must be 1..7");
        }

        if (cellLimit is < 1 or > 65536)
        {
            throw new ArgumentOutOfRangeException(nameof(cellLimit), "Copy budget must be 1..65536 cells");
        }

        var count = descriptor.Columns * descriptor.Rows;
        if (count > cellLimit)
        {
            throw new InvalidDataException("Map-copy cell budget exceeded");
        }

        var output = input.ToArray();
        var width = U16(output, 0x9AB);
        var actions = new List<MapAction>(count * 12 + 1);
        for (var row = 0; row < descriptor.Rows; row++)
        {
            for (var column = 0; column < descriptor.Columns; column++)
            {
                token.ThrowIfCancellationRequested();
                var xOffset = column * 16 & 255;
                var yOffset = row * 16 & 255;
                var sourceX = (descriptor.SourceX + xOffset) & 65535;
                var sourceY = (descriptor.SourceY + yOffset) & 65535;
                var destinationX = (descriptor.DestinationX + xOffset) & 65535;
                var destinationY = (descriptor.DestinationY + yOffset) & 65535;
                var source = Locate(width, sourceX, sourceY, true);
                var destination = Locate(width, destinationX, destinationY, true);
                Select(source.Bank, 0x34EF);
                var low = Read(source.Bank, source.Address, 0x34F1);
                Select(source.Bank + 1, 0x34F4);
                var high = Read(source.Bank + 1, source.Address, 0x34F6);
                Select(destination.Bank, 0x3503);
                Write(destination.Bank, destination.Address, low, 0x3505);
                Select(destination.Bank + 1, 0x3508);
                Write(destination.Bank + 1, destination.Address, high, 0x350A);
                source = Locate(width, sourceX, sourceY, false);
                destination = Locate(width, destinationX, destinationY, false);
                Select(source.Bank, 0x3516);
                var collision = Read(source.Bank, source.Address, 0x3518);
                Select(destination.Bank, 0x3525);
                Write(destination.Bank, destination.Address, collision, 0x3527);
            }
        }

        Select(1, 0x353C);
        token.ThrowIfCancellationRequested();
        var registers = new Registers(1, (byte)(0xC0 | (descriptor.Rows % 16 == 0 ? 0x10 : 0)),
            descriptor.WidthByte,
            (ushort)(((descriptor.Rows * 16 & 255) << 8) | (descriptor.Columns * 16 & 255)),
            (ushort)(address + 2));
        return new CopyResult(output, actions.AsReadOnly(), registers, count, initialBank,
            address, descriptorSource, producerSource);

        void Select(int bank, ushort pc)
        {
            actions.Add(new MapAction(ActionKind.SelectWramBank, pc, bank, 0xFF70, (byte)bank));
        }

        byte Read(int bank, int at, ushort pc)
        {
            var value = output[bank * 4096 + at - 0xD000];
            actions.Add(new MapAction(ActionKind.ReadMapByte, pc, bank, (ushort)at, value));
            return value;
        }

        void Write(int bank, int at, byte value, ushort pc)
        {
            output[bank * 4096 + at - 0xD000] = value;
            actions.Add(new MapAction(ActionKind.WriteMapByte, pc, bank, (ushort)at, value));
        }
    }

    private static (int Bank, int Address) Locate(ushort width, int x, int y, bool visual)
    {
        var index = ((y >> 4) * width + (x >> 4)) & 65535;
        if (index >= 8192)
        {
            throw new InvalidDataException("Native map index leaves the two supported WRAM pages");
        }

        var bank = visual ? 2 + (index >> 12) * 2 : 6 + (index >> 12);
        return (bank, 0xD000 + (index & 4095));
    }

    public enum ActionKind
    {
        SelectWramBank,
        ReadMapByte,
        WriteMapByte
    }

    public sealed record MapAction(ActionKind Kind, ushort InstructionAddress, int Bank, ushort Address, byte Value);

    public sealed record Registers(byte A, byte F, ushort BC, ushort DE, ushort HL);

    public sealed class CopyResult
    {
        private readonly byte[] _wram;

        internal CopyResult(byte[] wram, IReadOnlyList<MapAction> actions, Registers registers, int cellCount,
            int initialBank, ushort descriptorAddress, Source? descriptorSource, Source? producerSource)
        {
            _wram = wram;
            Actions = actions;
            ReturnedRegisters = registers;
            CellCount = cellCount;
            InitialWramBank = initialBank;
            DescriptorAddress = descriptorAddress;
            DescriptorSource = descriptorSource;
            ProducerSource = producerSource;
        }

        public IReadOnlyList<MapAction> Actions { get; }
        public Registers ReturnedRegisters { get; }
        public int CellCount { get; }
        public int InitialWramBank { get; }
        public int FinalWramBank => 1;
        public int StackPointerDelta => 2;
        public ushort DescriptorAddress { get; }
        public Source? DescriptorSource { get; }
        public Source? ProducerSource { get; }

        public byte[] ReadWram()
        {
            return (byte[])_wram.Clone();
        }
    }
}
