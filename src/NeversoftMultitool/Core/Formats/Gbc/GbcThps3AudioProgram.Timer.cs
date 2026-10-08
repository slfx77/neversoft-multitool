namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps3AudioProgram
{
    public const int MaximumTimerStatReads = 256;

    /// <summary>
    /// Original095E through the boundary before RETI0A0C. FF8B and each STAT read
    /// are explicit; actual mapping belongs to this restored program. No interrupt schedule is inferred.
    /// </summary>
    public OperationResult ServiceTimer(byte bankShadow, IReadOnlyList<byte> statReadValues,
        HardwareInputs hardware, TimerExecutionBounds? bounds = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(statReadValues);
        cancellationToken.ThrowIfCancellationRequested();
        bounds ??= new TimerExecutionBounds();
        if (bounds.MaxStatReads is < 2 or > MaximumTimerStatReads
            || bounds.MaxSourceReads is < 1 or > 1000000 || bounds.MaxHardwareWrites is < 1 or > 65536)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }
        if (statReadValues.Count < 2 || statReadValues.Count > bounds.MaxStatReads)
        {
            throw Invalid("Timer requires a bounded explicit STAT list containing both polling loops");
        }
        var observations = new byte[statReadValues.Count];
        for (var index = 0; index < observations.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            observations[index] = statReadValues[index];
        }
        TimerDetails? details = null;
        var result = Execute(WorkPhase.Timer, hardware,
            new ExecutionBounds(bounds.MaxSourceReads, bounds.MaxHardwareWrites),
            () => details = RunTimer(bankShadow, observations), cancellationToken);
        return result with { Timer = details };
    }

    private TimerDetails RunTimer(byte bankShadow, byte[] observations)
    {
        var disposition = TimerDisposition.Disabled;
        GbcThps3AudioCatalog.SourceBlock? block = null;
        // Original095F exits before reading the stream count when C977 is zero.
        if (Get(0xC977) != 0)
        {
            var count = TimerWord(0x67);
            disposition = TimerDisposition.Exhausted;
            if (count != 0)
            {
                if (bankShadow >= 64)
                {
                    throw Invalid("Active timer restoration shadow leaves the verified cartridge mapping");
                }
                block = _catalog.ResolvePendingBlock(_state[0x6A], TimerWord(0x6B), count);
                AddReads(GbcThps3AudioCatalog.WaveBlockBytes);
                var packed = _catalog.ReadBlock(block.StreamIndex, block.BlockIndex);
                TimerPutWord(0x67, --count);
                disposition = count == 0 ? TimerDisposition.FinalTransfer : TimerDisposition.Transfer;
                if (count == 0)
                {
                    _state[0x69] = 0;
                    _state[0x6E] = 0;
                }
                TimerPutWord(0x6B, TimerWord(0x6B) + GbcThps3AudioCatalog.WaveBlockBytes);
                _actions.Add(new InterruptAction(-1, 0, 0x0998,
                    GbcThps3Bank3DAudioSequencer.InterruptActionKind.Enable, _ordinal));
                Emit(0x099A, 0xFF8B, block.Source.Bank);
                _mappedBank = block.Source.Bank;
                Emit(0x099C, 0x2150, _mappedBank);
                Emit(0x09A9, 0xFF25, 0xBB);
                Emit(0x09AC, 0xFF1A, 0);
                Emit(0x09AE, 0xFF1A, 0);
                for (var index = 0; index < packed.Length; index++)
                {
                    Emit(0x09B0 + index * 3, 0xFF30 + index, packed[index]);
                }
                Emit(0x09DF, 0xFF1A, 0xFF);
                Emit(0x09E2, 0xFF1A, 0x80);
                Emit(0x09E6, 0xFF1E, 0x87);
                Emit(0x09EA, 0xFF25, 0xFF);
                Emit(0x09EE, 0xFF8B, bankShadow);
                _mappedBank = bankShadow;
                Emit(0x09F0, 0x2150, _mappedBank);
                if (count == 0)
                {
                    Emit(0x09FC, 0xFF25, _hardware.Nr51 & 0xBB);
                }
            }
        }

        var reads = new List<TimerStatRead>(observations.Length);
        var consumed = 0;
        while ((ReadStat(0x09FF) & 3) == 0)
        {
        }
        while ((ReadStat(0x0A05) & 2) != 0)
        {
        }
        if (consumed != observations.Length)
        {
            throw Invalid("Timer left unused explicit STAT observations");
        }
        return new TimerDetails(disposition, bankShadow, block, reads.AsReadOnly(),
            new TimerReturnBoundary(0, 0x0A0C, 0xD9, _ordinal));

        byte ReadStat(ushort pc)
        {
            _token.ThrowIfCancellationRequested();
            if (consumed == observations.Length)
            {
                throw Invalid("Explicit STAT observations do not terminate both timer polling loops");
            }
            var value = observations[consumed];
            reads.Add(new TimerStatRead(consumed++, pc, 0xFF41, value, _ordinal));
            return value;
        }
    }

    private int TimerWord(int offset) => _state[offset] | _state[offset + 1] << 8;

    private void TimerPutWord(int offset, int value)
    {
        _state[offset] = unchecked((byte)value);
        _state[offset + 1] = unchecked((byte)(value >> 8));
    }

    public enum TimerDisposition
    {
        Disabled,
        Exhausted,
        Transfer,
        FinalTransfer
    }

    public sealed record TimerExecutionBounds(int MaxStatReads = MaximumTimerStatReads,
        int MaxHardwareWrites = 28, int MaxSourceReads = 16);
    public sealed record TimerStatRead(int Index, ushort InstructionAddress, ushort Register, byte Value,
        ulong AfterWriteOrdinal);
    /// <summary>Untimed source return boundary before RETI; no return address, IME or interrupt scheduling is executed.</summary>
    public sealed record TimerReturnBoundary(int CodeBank, ushort InstructionAddress, byte Opcode,
        ulong AfterWriteOrdinal);
    public sealed record TimerDetails(TimerDisposition Disposition, byte BankShadow,
        GbcThps3AudioCatalog.SourceBlock? SourceBlock, IReadOnlyList<TimerStatRead> StatReads,
        TimerReturnBoundary SourceReturn);
}
