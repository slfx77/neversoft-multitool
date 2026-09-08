namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps12AudioSequencer
{
    private void Sequence(int at)
    {
        if ((_state[at] & 0x80) == 0)
        {
            return;
        }

        _music = at >= Music(0);
        _channel = (at - (_music ? Music(0) : Effect(0))) / 0x21;
        if (_state[at + 1] != 0)
        {
            TickWait(at);
            return;
        }

        var pc = Word(at + 3);
        while (true)
        {
            _token.ThrowIfCancellationRequested();
            if (++_commands > _bounds.MaxCommands)
            {
                throw Invalid("Sequence-command bound exceeded");
            }

            _commandAddress = (ushort)pc;
            var opcode = Rom(pc++);
            if (opcode < 0x50)
            {
                PutWord(at + 0x15, opcode << 4);
                MarkPitch(at);
                continue;
            }

            if (opcode < 0x60)
            {
                var target = opcode & 15;
                var previous = _state[at + 0x1C];
                if ((previous & 15) >= target)
                {
                    Put(at + 0x1C, Math.Max((previous & 0xF0) - (((previous & 15) - target) << 4), 0) | target);
                    _state[at] |= 0x10;
                }
                else
                {
                    Put(at + 0x1C, (previous & 0xF0) | target);
                }

                continue;
            }

            if (opcode < 0x70)
            {
                Put(at + 0x15, opcode & 15);
                _state[at] = (byte)((_state[at] & 0xDF) | 0x40);
                continue;
            }

            if (opcode < 0x80)
            {
                if ((opcode & 8) == 0)
                {
                    Put(at + 0xC, (_state[at + 0xC] & 0xF0) | (opcode & 7));
                    _state[at] |= 2;
                }
                else if ((opcode & 4) == 0)
                {
                    Put(at + 0xC, (_state[at + 0xC] & 0x3F) | ((opcode & 3) << 6));
                    _state[at] |= 2;
                }
                else
                {
                    _state[at + 9] = 0;
                    Put(at + 0xB, (_state[at + 0xB] & 0x30) | (opcode & 3));
                    _state[at] |= 1;
                }

                continue;
            }

            if (opcode < 0xC0)
            {
                if (opcode < 0xB0)
                {
                    NoteStart(at);
                }
                else if (_state[at + 2] != 0)
                {
                    NoteRelease(at);
                }

                var duration = Rom(0x4BC0 + _delta + (opcode & 15));
                _state[at + 1] = duration;
                Put(at + 2, (opcode >> 4) switch
                {
                    8 => duration + 1,
                    9 => duration == 2 ? 1 : duration - 2,
                    10 => Math.Max(duration >> 1, 1),
                    _ => 0
                });
                PutWord(at + 3, pc);
                TickWait(at);
                return;
            }

            var command = opcode & 0xFE;
            int value;
            switch (command)
            {
                case 0xC0:
                    Stop(at);
                    return;
                case 0xC2: _state[at + 5] = Rom(pc++); break;
                case 0xC4: _state[at + 6] = Rom(pc++); break;
                case 0xC6:
                case 0xC8:
                    var counter = at + (command == 0xC6 ? 5 : 6);
                    Put(counter, _state[counter] - 1);
                    value = RomWord(pc);
                    pc = _state[counter] != 0 ? value : pc + 2;
                    break;
                case 0xCA:
                    PutWord(at + 7, pc + 2);
                    pc = RomWord(pc);
                    break;
                case 0xCC: pc = RomWord(pc); break;
                case 0xCE: pc = Word(at + 7); break;
                case 0xD0:
                    _state[at + 1] = Rom(pc++);
                    PutWord(at + 3, pc);
                    TickWait(at);
                    return;
                case 0xD2: PutWord(at + 0x19, unchecked((sbyte)Rom(pc++))); break;
                case 0xD4: PutWord(at + 0x19, 0); break;
                case 0xD6:
                    _state[at + 0xD] = 0x80;
                    _state[at + 0xE] = Rom(pc++);
                    _state[at + 0xF] = _state[at + 0x10] = 0;
                    PutWord(at + 0x11, RomWord(0x4CCF + _delta + Rom(pc++)));
                    PutWord(at + 0x13, 0);
                    break;
                case 0xD8:
                    _state[at + 0xD] = 0;
                    PutWord(at + 0x13, 0);
                    break;
                case 0xDA:
                    PutWord(at + 0x17, Word(at + 0x17) + RomWord(pc));
                    pc += 2;
                    _state[at] |= 8;
                    value = Rom(pc); // The native handler always peeks, even when not consuming.
                    if ((value & 0x80) != 0)
                    {
                        break;
                    }

                    pc++;
                    if (value == 0)
                    {
                        break;
                    }

                    Put(at + 1, value);
                    Put(at + 2, value + 1);
                    PutWord(at + 3, pc);
                    TickWait(at);
                    return;
                case 0xDC:
                    _state[at + 0x1E] = Rom(pc++);
                    _state[at] &= 0xDF;
                    break;
                case 0xDE:
                    Put(at + 0x1C, (_state[at + 0x1C] & 0xF0) | ((_state[at + 0x1C] + Rom(pc++)) & 15));
                    break;
                case 0xE0: _state[at + 0x20] = Rom(pc++); break;
                case 0xE2: _state[at + 0x20] = 0; break;
                case 0xE4:
                    _state[at + 9] = Rom(pc++);
                    _state[at + 0xA] = 0;
                    break;
                case 0xE6:
                case 0xE8:
                    value = RomWord(pc);
                    pc += 2;
                    PutWord(at + 0x15, value + (command == 0xE8 ? Word(at + 0x15) : 0));
                    MarkPitch(at);
                    break;
                case 0xEA:
                case 0xEC:
                    value = Rom(pc++);
                    Put(at + 0x15, value + (command == 0xEC ? _state[at + 0x15] : 0));
                    MarkPitch(at);
                    break;
                case 0xEE:
                    Put(at + 0x1C, (_state[at + 0x1C] & 15) | Rom(pc++));
                    _state[at] |= 0x10;
                    break;
                case 0xF0:
                    Put(at + 0x1C, _state[at + 0x1C] + Rom(pc++));
                    _state[at] |= 0x10;
                    break;
                case 0xF2: _state[0x10] = Rom(pc++); break;
                case 0xF4:
                    _state[at + 0x1E] = Rom(pc++);
                    _state[at] = (byte)((_state[at] | 0x20) & 0xBF);
                    break;
                case 0xF6: _state[0] |= 0x40; break;
                default: throw Invalid($"Unavailable native command handler for {opcode:X2}");
            }
        }
    }

    private void MarkPitch(int at)
    {
        _state[at] |= 8;
        if ((_state[at] & 0x40) != 0)
        {
            _state[at] = (byte)((_state[at] & 0xBF) | 3);
        }
    }

    private void TickWait(int at)
    {
        Put(at + 1, _state[at + 1] - 1);
        if (_state[at + 2] == 0)
        {
            return;
        }

        _state[at + 2]--;
        if (_state[at + 2] == 0)
        {
            NoteRelease(at);
        }
    }

    private void NoteRelease(int at)
    {
        if ((_state[at] & 0x20) != 0)
        {
            return;
        }

        _state[at + 0x1D] = 4;
        _state[at + 0x1F] = 0;
    }

    private void NoteStart(int at)
    {
        if (_state[at + 2] != 0)
        {
            return;
        }

        ControlCycle(at, true);
        if ((_state[at] & 0x40) != 0)
        {
            _state[at] |= 4;
            _state[at + 0xD] = _state[at + 0x1D] = 0;
            return;
        }

        if ((_state[at + 0xD] & 0x80) != 0)
        {
            _state[at + 0xD] = 0x81;
        }

        if ((_state[at] & 0x20) != 0)
        {
            _state[at] |= 0x14;
            return;
        }

        _state[at + 0x1C] &= 15;
        _state[at + 0x1D] = 1;
        _state[at + 0x1F] = 0;
    }

    private void ControlCycle(int at, bool noteStart)
    {
        var config = _state[at + 9];
        if (noteStart)
        {
            if ((config & 0xBF) != 0x80)
            {
                return;
            }
        }
        else
        {
            var period = config & 0x3F;
            if (period == 0)
            {
                return;
            }

            Put(at + 0xA, _state[at + 0xA] + 1);
            if (_state[at + 0xA] != period)
            {
                return;
            }

            _state[at + 0xA] = 0;
        }

        Put(at + 0xB, (_state[at + 0xB] & 0x30) | ((_state[at + 0xB] + ((config & 0x40) != 0 ? 2 : 1)) & 3));
        _state[at] |= 1;
    }
}
