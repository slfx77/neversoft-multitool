namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Bounded source state sequencer. Register writes have order, not timestamps or PCM.</summary>
public sealed partial class GbcThps12AudioSequencer
{
    public enum EffectRequestResult
    {
        Accepted,
        RejectedWhileActive
    }

    public enum PendingPhase
    {
        FrameCheck,
        RateCheck
    }

    public enum WorkPhase
    {
        Initialize,
        Frame,
        Rate
    }

    public const int NativeStateBytes = 0x120;
    private readonly Dictionary<int, byte[]> _banks;

    private readonly GbcThps12AudioCatalog _catalog;
    private readonly int _delta;
    private readonly byte[] _state = new byte[NativeStateBytes];
    private ExecutionBounds _bounds = new();
    private int? _channel;
    private ushort? _commandAddress;
    private int _commands, _phases;
    private int _mappedBank, _selectedBank;
    private bool _music;
    private PendingPhase _nextPhase;
    private ulong _ordinal;
    private byte _selectedMusic;
    private CancellationToken _token;
    private WorkPhase _workPhase;
    private List<RegisterWrite> _writes = [];

    private GbcThps12AudioSequencer(GbcThps12AudioCatalog catalog, int bank)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
        _banks = catalog.Banks.ToDictionary(row => row.Bank, row => catalog.ReadAudioBank(row.Bank));
        RequireBank(bank);
        _mappedBank = _selectedBank = bank;
        _delta = catalog.RomSha256 == GbcThps12AudioCatalog.Thps2Sha256 ? 5 : 0;
    }

    public IReadOnlyList<RegisterWrite> InitialRegisterWrites { get; private set; } = [];

    public static GbcThps12AudioSequencer CreateCold(GbcThps12AudioCatalog catalog, int initialBank = 1)
    {
        var result = new GbcThps12AudioSequencer(catalog, initialBank);
        result.InitialRegisterWrites = result.InvokeNativeInitialize().Writes;
        return result;
    }

    public static GbcThps12AudioSequencer Restore(GbcThps12AudioCatalog catalog, int mappedBank,
        ReadOnlySpan<byte> nativeState, int? selectedBank = null, byte selectedMusic = 0)
    {
        if (nativeState.Length != NativeStateBytes)
        {
            throw new ArgumentException("Expected all 288 native driver bytes", nameof(nativeState));
        }

        return Restore(catalog, new Snapshot(catalog.RomSha256, mappedBank, selectedBank ?? mappedBank, selectedMusic,
            PendingPhase.FrameCheck, 0, Array.AsReadOnly(nativeState.ToArray())));
    }

    public static GbcThps12AudioSequencer Restore(GbcThps12AudioCatalog catalog, Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.RomSha256 != catalog.RomSha256 || snapshot.NativeBytes is not { Count: NativeStateBytes }
                                                    || !Enum.IsDefined(snapshot.NextPhase))
        {
            throw new InvalidDataException("Incompatible audio state snapshot");
        }

        var result = new GbcThps12AudioSequencer(catalog, snapshot.MappedBank);
        result.RequireBank(snapshot.SelectedBank);
        result.ApplySnapshot(snapshot);
        return result;
    }

    public Snapshot CaptureState()
    {
        return new Snapshot(_catalog.RomSha256, _mappedBank, _selectedBank, _selectedMusic,
            _nextPhase, _ordinal, Array.AsReadOnly((byte[])_state.Clone()));
    }

    public void SelectMusic(int slot)
    {
        if ((uint)slot >= GbcThps12AudioCatalog.MusicSlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }

        var selection = _catalog.MusicSelections[slot];
        _selectedMusic = _state[1] = (byte)slot;
        if (!selection.PreserveCurrentBank)
        {
            _selectedBank = selection.ConfiguredBank;
        }
    }

    public EffectRequestResult RequestEffect(int slot)
    {
        if ((uint)slot >= _catalog.EffectSlotCount)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }

        var priority = _catalog.ReadEffectPriorityTable();
        var old = _state[2] & 0x7F;
        if (old >= priority.Length)
        {
            throw Invalid("Active effect selector leaves the source priority table");
        }

        var gate = old == slot ? (priority[slot] & 0x80) != 0 : (priority[old] & 0x7F) < (priority[slot] & 0x7F);
        if (gate && _state[0x17] != 0)
        {
            return EffectRequestResult.RejectedWhileActive;
        }

        _state[2] = (byte)slot;
        _state[0x17] = 1;
        return EffectRequestResult.Accepted;
    }

    /// <summary>Native VBlank enqueue and subsequent restoration of the selected audio bank.</summary>
    public void EnqueueVBlank()
    {
        Put(0x12, _state[0x12] + 1);
        Put(0x13, _state[0x13] + 3);
        _mappedBank = _selectedBank;
    }

    public DrainResult InvokeNativeInitialize(ExecutionBounds? bounds = null,
        CancellationToken cancellationToken = default)
    {
        return Execute(bounds, () =>
        {
            _workPhase = WorkPhase.Initialize;
            _channel = null;
            _music = false;
            _commandAddress = null;
            _state[0x12] = _state[0x13] = 0;
            // THPS1's DEC BC preserves XOR A's Z flag and exits after one byte.
            if (_delta == 0)
            {
                _state[4] = 0;
            }
            else
            {
                Array.Clear(_state, 4, NativeStateBytes - 4);
            }

            foreach (var address in (ReadOnlySpan<int>)[0xFF12, 0xFF17, 0xFF1C, 0xFF21, 0xFF25])
            {
                Emit(address, 0, 0x4004);
            }

            Emit(0xFF24, 0x77, 0x4004);
            Emit(0xFF26, 0x80, 0x4004);
            Array.Fill(_state, (byte)0x80, 0, 4);
            _state[0x14] = 0xFF;
            for (var i = 1; i < 4; i++)
            {
                _state[Effect(i) + 0xB] = _state[Music(i) + 0xB] = (byte)(i << 4);
            }

            _nextPhase = PendingPhase.FrameCheck;
            return true;
        }, cancellationToken);
    }

    public DrainResult StepPendingPhase(ExecutionBounds? bounds = null, CancellationToken cancellationToken = default)
    {
        return Execute(bounds, () => !RunNextPhase(), cancellationToken);
    }

    public DrainResult DrainPendingWork(ExecutionBounds? bounds = null, CancellationToken cancellationToken = default)
    {
        return Execute(bounds, () =>
        {
            while (RunNextPhase())
            {
                // RunNextPhase does the work and reports whether any remains.
            }

            return true;
        }, cancellationToken);
    }

    private DrainResult Execute(ExecutionBounds? bounds, Func<bool> run, CancellationToken token = default)
    {
        bounds ??= new ExecutionBounds();
        if (bounds.MaxCommands < 1 || bounds.MaxModulationJumps < 1 || bounds.MaxPhases < 1 ||
            bounds.MaxRegisterWrites < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds));
        }

        var checkpoint = CaptureState();
        _bounds = bounds;
        _token = token;
        _commands = _phases = 0;
        _writes = [];
        try
        {
            token.ThrowIfCancellationRequested();
            var drained = run();
            return new DrainResult(CaptureState(), _writes.AsReadOnly(), _phases, drained);
        }
        catch
        {
            ApplySnapshot(checkpoint);
            _writes = [];
            throw;
        }
    }

    private bool RunNextPhase()
    {
        _token.ThrowIfCancellationRequested();
        _commandAddress = null;
        if (_nextPhase == PendingPhase.FrameCheck)
        {
            _nextPhase = PendingPhase.RateCheck;
            if (_state[0x12] != 0)
            {
                CountPhase();
                _state[0x12]--;
                _workPhase = WorkPhase.Frame;
                FramePass();
                return true;
            }
        }

        if (_state[0x13] == 0)
        {
            _nextPhase = PendingPhase.FrameCheck;
            return false;
        }

        CountPhase();
        _state[0x13]--;
        _workPhase = WorkPhase.Rate;
        RatePass();
        _nextPhase = PendingPhase.FrameCheck;
        return true;
    }

    private void CountPhase()
    {
        if (++_phases > _bounds.MaxPhases)
        {
            throw Invalid("Pending-phase bound exceeded");
        }
    }

    private void FramePass()
    {
        if ((_state[0] & 0x80) == 0)
        {
            _state[0x16] = _state[0];
            _state[0] |= 0x80;
            ConsumeEffects(_state[0]);
        }

        if ((_state[2] & 0x80) == 0)
        {
            var selector = _state[2];
            _state[2] |= 0x80;
            ConsumeEffects(selector);
        }

        _state[7] = _state[0x16] = 0;
        for (var i = 0; i < 4; i++)
        {
            if (_state[8 + i * 2] == 0)
            {
                Sequence(Effect(i));
            }
        }

        for (var i = 0; i < 4; i++)
        {
            ChannelFrame(Effect(i), i, false, true);
        }

        if (_state[0] == 0x80)
        {
            _state[0x16] = 0x80;
            ConsumeMusic();
            Fade();
            _state[7] = _state[6];
            for (var i = 0; i < 4; i++)
            {
                ChannelFrame(Music(i), i, true, (_state[Effect(i)] & 0x80) == 0);
            }
        }

        _channel = null;
        _music = false;
        Emit(0xFF25, _state[0x14], 0x4199);
        _state[0x17] = (byte)(_state[Effect(0)] | _state[Effect(1)] | _state[Effect(2)] | _state[Effect(3)]);
    }

    private void ChannelFrame(int at, int index, bool music, bool output)
    {
        _channel = index;
        _music = music;
        _commandAddress = null;
        if (index != 3)
        {
            Modulation(at); // Native noise channels intentionally skip modulation.
        }

        Envelope(at);
        ControlCycle(at, false);
        if (output)
        {
            Output(at, index);
        }
    }

    private void RatePass()
    {
        SequenceEffects();

        if (_state[0] != 0x80 || !Rate(0x10))
        {
            return;
        }

        _state[0x16] = 1;
        for (var i = 0; i < 4; i++)
        {
            Sequence(Music(i));
        }
    }

    private void SequenceEffects()
    {
        _state[0x16] = 0;
        for (var i = 0; i < 4; i++)
        {
            if (Rate(8 + i * 2))
            {
                Sequence(Effect(i));
            }
        }
    }

    private bool Rate(int at)
    {
        var rate = _state[at];
        var previous = _state[at + 1];
        var boundary = previous <= rate;
        Put(at + 1, previous - rate + (boundary ? 225 : 0));
        return boundary && rate != 0;
    }

    private void ConsumeEffects(int selector)
    {
        var rate = Descriptor(0x4D48 + _delta, selector, Effect(0));
        for (var i = 0; i < 4; i++)
        {
            if ((_state[0x15] & (8 >> i)) != 0)
            {
                _state[8 + i * 2] = rate;
                _state[9 + i * 2] = 0;
            }
        }
    }

    private void ConsumeMusic()
    {
        if ((_state[1] & 0x80) != 0)
        {
            return;
        }

        var selector = _state[1];
        _state[1] |= 0x80;
        _state[3] &= 0x7F;
        var rate = Descriptor(0x4D2A + _delta, selector, Music(0));
        if (_state[0x15] == 0)
        {
            return;
        }

        _state[0x10] = rate;
        _state[0x11] = 0;
    }

    private byte Descriptor(int table, int selector, int group)
    {
        _state[0x15] = 0;
        var pointer = RomWord(table + ((selector * 2) & 255));
        var rate = Rom(pointer++);
        for (var i = 0; i < 4; i++)
        {
            Put(0x15, RotateLeft(_state[0x15], 1));
            var address = RomWord(pointer);
            pointer += 2;
            var at = group + i * 0x21;
            if ((address & 0xFF00) == 0xFF00)
            {
                continue;
            }

            if (address == 0)
            {
                if ((_state[at] & 0x80) != 0)
                {
                    Stop(at);
                }

                continue;
            }

            RequireRom(address);
            _state[at] = 0x90;
            foreach (var field in new[] { 1, 2, 9, 0xD, 0x13, 0x14, 0x17, 0x18, 0x19, 0x1A, 0x1C, 0x1D, 0x20 })
            {
                _state[at + field] = 0;
            }

            PutWord(at + 3, address);
            _state[0x15] |= 1;
        }

        return rate;
    }

    private void Stop(int at)
    {
        _state[at] = 0x10;
        foreach (var field in new[] { 9, 0xD, 0x1C, 0x1D })
        {
            _state[at + field] = 0;
        }

        if (_state[0x16] != 0)
        {
            return;
        }

        _state[0] &= 0xBF;
        var music = at + 0x84;
        if (music >= _state.Length || (_state[music] & 0x80) == 0)
        {
            return;
        }

        _state[music] = (_state[music] & 0x60) switch
        {
            0x40 or 0x60 => 0xC1,
            0x20 => 0xAB,
            _ => 0x9B
        };
    }

    private void Fade()
    {
        var changed = false;
        if ((_state[3] & 0x80) == 0)
        {
            _state[3] |= 0x80;
            _state[4] = _state[3];
            _state[5] = 0;
            _state[6] = (byte)((_state[3] & 0x10) != 0 ? 0xF0 : 0);
            changed = true;
        }
        else if ((_state[4] & 0x30) != 0)
        {
            Put(5, _state[5] + 1);
            if (_state[5] == (_state[4] & 15))
            {
                _state[5] = 0;
                var subtract = (_state[4] & 0x10) != 0;
                Put(6, _state[6] + (subtract ? -16 : 16));
                if (_state[6] == (subtract ? 0 : 0xF0))
                {
                    _state[4] = 0;
                }

                changed = true;
            }
        }

        if (changed)
        {
            for (var i = 0; i < 4; i++)
            {
                if ((_state[Music(i)] & 0xC0) == 0x80)
                {
                    _state[Music(i)] |= 0x10;
                }
            }
        }
    }

    private static int Effect(int index)
    {
        return 0x18 + index * 0x21;
    }

    private static int Music(int index)
    {
        return 0x9C + index * 0x21;
    }

    private void Put(int at, int value)
    {
        _state[at] = unchecked((byte)value);
    }

    private int Word(int at)
    {
        return _state[at] | _state[at + 1] << 8;
    }

    private void PutWord(int at, int value)
    {
        Put(at, value);
        Put(at + 1, value >> 8);
    }

    private byte Rom(int address)
    {
        RequireRom(address);
        return _banks[_mappedBank][address - 0x4000];
    }

    private int RomWord(int address)
    {
        return Rom(address) | Rom(address + 1) << 8;
    }

    private void RequireRom(int address)
    {
        if (address is < 0x4000 or >= 0x8000)
        {
            throw Invalid($"Source address {address:X4} leaves the mapped audio bank");
        }
    }

    private void RequireBank(int bank)
    {
        if (!_banks.ContainsKey(bank))
        {
            throw new ArgumentOutOfRangeException(nameof(bank));
        }
    }

    private static int RotateLeft(int value, int amount)
    {
        return ((value << amount) | (value >> (8 - amount))) & 255;
    }

    private InvalidDataException Invalid(string message)
    {
        return new InvalidDataException(
            $"{message}; ROM={_catalog.RomSha256}, bank={_mappedBank}, command={_commandAddress:X4}");
    }

    private void ApplySnapshot(Snapshot snapshot)
    {
        for (var i = 0; i < NativeStateBytes; i++)
        {
            _state[i] = snapshot.NativeBytes[i];
        }

        _mappedBank = snapshot.MappedBank;
        _selectedBank = snapshot.SelectedBank;
        _selectedMusic = snapshot.SelectedMusic;
        _nextPhase = snapshot.NextPhase;
        _ordinal = snapshot.WriteOrdinal;
    }

    private void Emit(int register, int value, int handler)
    {
        if (_writes.Count >= _bounds.MaxRegisterWrites)
        {
            throw Invalid("Register-write bound exceeded");
        }

        _writes.Add(new RegisterWrite(++_ordinal, _workPhase, _mappedBank, (ushort)register, unchecked((byte)value),
            _channel, _music, (ushort)(handler == 0x4004 ? handler : handler + _delta), _commandAddress));
    }

    public sealed record ExecutionBounds(
        int MaxCommands = 250000,
        int MaxModulationJumps = 256,
        int MaxPhases = 4096,
        int MaxRegisterWrites = 65536);

    public sealed record Snapshot(
        string RomSha256,
        int MappedBank,
        int SelectedBank,
        byte SelectedMusic,
        PendingPhase NextPhase,
        ulong WriteOrdinal,
        IReadOnlyList<byte> NativeBytes);

    public sealed record RegisterWrite(
        ulong Ordinal,
        WorkPhase Phase,
        int Bank,
        ushort Register,
        byte Value,
        int? Channel,
        bool IsMusic,
        ushort HandlerAddress,
        ushort? CommandAddress);

    public sealed record DrainResult(Snapshot State, IReadOnlyList<RegisterWrite> Writes, int Phases, bool Drained);
}
