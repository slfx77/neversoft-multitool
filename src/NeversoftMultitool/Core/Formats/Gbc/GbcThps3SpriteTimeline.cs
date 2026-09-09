namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Original37A9/37BE/384B/388E/38E3 object state, without inferred controller or clock.</summary>
public sealed class GbcThps3SpriteTimeline
{
    public enum AccumulatorDisposition
    {
        Reset,
        Retained
    }

    public enum OperationKind
    {
        InitializeClip,
        SelectOrientation,
        SelectSlope,
        SelectSpeedFrame,
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ReSharper", "UnusedMember.Global",
            Justification = "Preserves the operation name for the active frame-advance API; AdvanceFrame returns AdvanceResult rather than a SelectionResult containing OperationKind.")]
        AdvanceFrame
    }

    public const int NativeObjectBytes = 27;
    public const int MaximumBatchCommands = 4096;
    private readonly GbcThps3SpriteClipCatalog _catalog;
    private readonly byte[] _state;
    private ExecutionBounds _bounds = new();
    private ulong _ordinal;
    private int _reads;
    private ushort _rootShadow;
    private CancellationToken _token;

    private GbcThps3SpriteTimeline(GbcThps3SpriteClipCatalog catalog, byte[] state, ushort rootShadow, ulong ordinal)
    {
        _catalog = catalog;
        _state = state;
        _rootShadow = rootShadow;
        _ordinal = ordinal;
    }

    /// <summary>Preserves all27 bytes, including stale pointer/cursor state that a later initializer may repair.</summary>
    public static GbcThps3SpriteTimeline Restore(GbcThps3SpriteClipCatalog catalog, ReadOnlySpan<byte> nativeState,
        ushort slopeRootShadow = 0, ulong commandOrdinal = 0)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (nativeState.Length != NativeObjectBytes)
        {
            throw new ArgumentException("Expected all27 native object bytes", nameof(nativeState));
        }

        return new GbcThps3SpriteTimeline(catalog, nativeState.ToArray(), slopeRootShadow, commandOrdinal);
    }

    public static GbcThps3SpriteTimeline Restore(GbcThps3SpriteClipCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.RomSha256 != catalog.RomSha256 || snapshot.NativeBytes is not { Count: NativeObjectBytes })
        {
            throw new InvalidDataException("Incompatible THPS3 sprite timeline snapshot");
        }

        return Restore(catalog, snapshot.NativeBytes.ToArray(), snapshot.SlopeRootShadow, snapshot.CommandOrdinal);
    }

    public Snapshot CaptureState()
    {
        return new Snapshot(_catalog.RomSha256, Array.AsReadOnly((byte[])_state.Clone()), _rootShadow, _ordinal);
    }

    /// <summary>Original37A9: pointer/rate installation and accumulator zero; group and root shadow are retained.</summary>
    public SelectionResult InitializeClip(ushort clipAddress, ushort rate, ExecutionBounds? bounds = null,
        CancellationToken token = default)
    {
        _catalog.GetClip(clipAddress);
        return Execute(1, bounds, () =>
        {
            Initialize(clipAddress, rate);
            return Selection(OperationKind.InitializeClip, 0x37A9, clipAddress, AccumulatorDisposition.Reset);
        }, token);
    }

    /// <summary>Original388E: D7A7 is masked to two bits; membership of the previous clip controls reset.</summary>
    public SelectionResult SelectOrientation(ushort tableAddress, byte orientationSelector, ushort rate,
        ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        RequireTable(tableAddress, GbcThps3SpriteClipCatalog.SelectorKind.Orientation);
        return Execute(1, bounds, () =>
        {
            var retained = ContainsPreviousClip(tableAddress);
            var clip = ReadWord(tableAddress + (orientationSelector & 3) * 2);
            Select(clip, rate, retained);
            return Selection(OperationKind.SelectOrientation, 0x388E, clip,
                retained ? AccumulatorDisposition.Retained : AccumulatorDisposition.Reset);
        }, token);
    }

    /// <summary>Original384B, with explicit raw D7C2/D7A7 inputs and external D7AB/D7AC root shadow.</summary>
    public SelectionResult SelectSlope(ushort rootAddress, byte slopeSelector, byte orientationSelector, ushort rate,
        ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        _catalog.GetRoot(rootAddress);
        return Execute(1, bounds, () =>
        {
            var unchanged = _rootShadow == rootAddress;
            _rootShadow = rootAddress;
            var table = ReadWord(rootAddress + (slopeSelector & 7) * 2);
            RequireTable(table, GbcThps3SpriteClipCatalog.SelectorKind.Orientation);
            var retained = unchanged || ContainsPreviousClip(table);
            var clip = ReadWord(table + (orientationSelector & 3) * 2);
            Select(clip, rate, retained);
            return Selection(OperationKind.SelectSlope, 0x384B, clip,
                retained ? AccumulatorDisposition.Retained : AccumulatorDisposition.Reset);
        }, token);
    }

    /// <summary>Original38E3 for a registered speed-row pointer. Caller supplies an already selected0..4 bucket.</summary>
    public SelectionResult SelectSpeedFrame(ushort tableAddress, int bucket, ExecutionBounds? bounds = null,
        CancellationToken token = default)
    {
        RequireTable(tableAddress, GbcThps3SpriteClipCatalog.SelectorKind.SpeedBucket);
        if ((uint)bucket >= 5)
        {
            throw new ArgumentOutOfRangeException(nameof(bucket));
        }

        return Execute(1, bounds, () =>
        {
            var clip = ReadWord(tableAddress + bucket * 2);
            Initialize(clip, 0);
            return Selection(OperationKind.SelectSpeedFrame, 0x38E3, clip, AccumulatorDisposition.Reset);
        }, token);
    }

    public AdvanceResult AdvanceFrame(ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        return AdvanceFrames(1, bounds, token);
    }

    /// <summary>Atomic bounded original37BE calls. Each call selects the old frame before advancing the counter.</summary>
    public AdvanceResult AdvanceFrames(int commands, ExecutionBounds? bounds = null, CancellationToken token = default)
    {
        if (commands is < 1 or > MaximumBatchCommands)
        {
            throw new ArgumentOutOfRangeException(nameof(commands));
        }

        return Execute(commands, bounds, () =>
        {
            var steps = new List<FrameStep>(commands);
            for (var index = 0; index < commands; index++)
            {
                _token.ThrowIfCancellationRequested();
                var address = Word(17);
                var clip = _catalog.GetClip(address);
                var previous = Word(21);
                var previousIndex = previous >> 8;
                if (previousIndex >= clip.FrameCount)
                {
                    throw new InvalidDataException("Restored THPS3 cursor lies outside its registered clip");
                }

                var selected = ReadWord(address + 1 + previousIndex * 2);
                var orientation = (byte)((selected >> 8) & 0x60);
                _state[0] = (byte)((_state[0] & 0x9F) | orientation);
                PutWord(10, selected & 0xFFF);
                var sum = previous + Word(19);
                var accumulator = unchecked((ushort)sum);
                // Read count at the same stage as380B. A low command/read
                // budget can fail here after the frame write; Execute rolls
                // back the complete batch, not only the current step.
                var count = Read(address);
                var boundary = accumulator >> 8 >= count;
                var looped = false;
                if (boundary)
                {
                    looped = (Read(address + count * 2) & 0x80) != 0;
                    accumulator = looped
                        ? (ushort)((((accumulator >> 8) % count) << 8) | (accumulator & 255))
                        : (ushort)((count - 1) << 8);
                }

                PutWord(21, accumulator);
                _ordinal = checked(_ordinal + 1);
                steps.Add(new FrameStep(CaptureState(), address, previousIndex, selected & 0xFFF, orientation,
                    previous, accumulator, sum > ushort.MaxValue, boundary, looped, boundary && !looped));
            }

            return new AdvanceResult(CaptureState(), steps.AsReadOnly(), _reads);
        }, token);
    }

    private T Execute<T>(int commands, ExecutionBounds? bounds, Func<T> operation, CancellationToken token = default)
    {
        bounds ??= new ExecutionBounds();
        if (bounds.MaxCommands is < 1 or > MaximumBatchCommands || bounds.MaxSourceReads is < 1 or > 1000000)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }

        token.ThrowIfCancellationRequested();
        if (commands > bounds.MaxCommands)
        {
            throw new InvalidDataException("THPS3 sprite command bound exceeded");
        }

        var checkpoint = (byte[])_state.Clone();
        var root = _rootShadow;
        var ordinal = _ordinal;
        _bounds = bounds;
        _token = token;
        _reads = 0;
        try
        {
            var result = operation();
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch
        {
            checkpoint.CopyTo(_state, 0);
            _rootShadow = root;
            _ordinal = ordinal;
            throw;
        }
    }

    private SelectionResult Selection(OperationKind operation, ushort instruction, ushort clip,
        AccumulatorDisposition accumulator)
    {
        _ordinal = checked(_ordinal + 1);
        return new SelectionResult(CaptureState(), operation, instruction, clip, accumulator, _reads);
    }

    private void Initialize(ushort clip, ushort rate)
    {
        PutWord(17, clip);
        PutWord(19, rate);
        PutWord(21, 0);
    }

    private void Select(ushort clip, ushort rate, bool retained)
    {
        _catalog.GetClip(clip);
        PutWord(19, rate);
        if (!retained)
        {
            PutWord(21, 0);
        }

        PutWord(17, clip);
    }

    private bool ContainsPreviousClip(ushort table)
    {
        // Native38AE skips the high-byte read when the low byte differs.
        for (var index = 0; index < 4; index++)
        {
            var at = table + index * 2;
            if (Read(at) == _state[17] && Read(at + 1) == _state[18])
            {
                return true;
            }
        }

        return false;
    }

    private void RequireTable(ushort address, GbcThps3SpriteClipCatalog.SelectorKind kind)
    {
        if (_catalog.GetSelectorTable(address).Kind != kind)
        {
            throw new ArgumentException("Incorrect THPS3 sprite selector table kind", nameof(address));
        }
    }

    private byte Read(int address)
    {
        _token.ThrowIfCancellationRequested();
        if (_reads >= _bounds.MaxSourceReads)
        {
            throw new InvalidDataException("THPS3 sprite source-read bound exceeded");
        }

        _reads++;
        return _catalog.ReadBank5Byte(address);
    }

    private ushort ReadWord(int address)
    {
        return (ushort)(Read(address) | Read(address + 1) << 8);
    }

    private ushort Word(int offset)
    {
        return (ushort)(_state[offset] | _state[offset + 1] << 8);
    }

    private void PutWord(int offset, int value)
    {
        _state[offset] = unchecked((byte)value);
        _state[offset + 1] = unchecked((byte)(value >> 8));
    }

    public sealed record ExecutionBounds(int MaxCommands = MaximumBatchCommands, int MaxSourceReads = 65536);

    public sealed record Snapshot(
        string RomSha256,
        IReadOnlyList<byte> NativeBytes,
        ushort SlopeRootShadow,
        ulong CommandOrdinal);

    public sealed record SelectionResult(
        Snapshot State,
        OperationKind Operation,
        ushort InstructionAddress,
        ushort ClipAddress,
        AccumulatorDisposition Accumulator,
        int SourceReads);

    /// <summary>A frame update from the sprite clip bank, executed by the original routine at 0x37BE.</summary>
    public sealed record FrameStep(
        Snapshot State,
        ushort ClipAddress,
        int PreviousFrameIndex,
        int SourceFrameIndex,
        byte Orientation,
        ushort PreviousAccumulator,
        ushort Accumulator,
        bool CounterWrapped,
        bool Carry,
        bool Looped,
        bool Clamped);

    public sealed record AdvanceResult(Snapshot State, IReadOnlyList<FrameStep> Steps, int SourceReads);
}
