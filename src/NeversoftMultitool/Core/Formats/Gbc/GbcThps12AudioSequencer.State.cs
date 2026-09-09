namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps12AudioSequencer
{
    private void Modulation(int at)
    {
        var phase = _state[at + 0xD] & 0x7F;
        if (phase == 0)
        {
            return;
        }

        if (phase is not (2 or 3))
        {
            _state[at + 0xD] = 0x82;
            var delay = _state[at + 0xE];
            if (delay != 0)
            {
                Put(at + 0xF, delay - 1);
                _state[at + 0x10] = 0;
                PutWord(at + 0x13, 0);
                _state[at] |= 8;
                if (delay != 1)
                {
                    return;
                }
            }

            _state[at + 0xD]++;
        }
        else if (phase == 2)
        {
            Put(at + 0xF, _state[at + 0xF] - 1);
            if (_state[at + 0xF] != 0)
            {
                return;
            }

            _state[at + 0xD]++;
        }

        for (var count = 0; count < _bounds.MaxModulationJumps; count++)
        {
            _token.ThrowIfCancellationRequested();
            var pc = (Word(at + 0x11) + unchecked((sbyte)_state[at + 0x10])) & 65535;
            var command = Rom(pc);
            if (command is 1 or 3)
            {
                Put(at + 0xF, _state[at + 0xF] + 1);
                if (_state[at + 0xF] == Rom(pc + 1))
                {
                    _state[at + 0xF] = 0;
                    Put(at + 0x10, _state[at + 0x10] + (command == 1 ? 3 : 2));
                }

                if (command == 1)
                {
                    PutWord(at + 0x13, Word(at + 0x13) + unchecked((sbyte)Rom(pc + 2)));
                    _state[at] |= 8;
                }

                return;
            }

            if (command == 2)
            {
                Put(at + 0x10, _state[at + 0x10] + Rom(pc + 1));
            }
            else
            {
                _state[at + 0xD] = 0x80;
                return;
            }
        }

        throw Invalid("Immediate modulation-jump bound exceeded");
    }

    private void Envelope(int at)
    {
        if ((_state[at] & 0xE0) != 0x80 || _state[at + 0x1D] == 0)
        {
            return;
        }

        var phase = _state[at + 0x1D];
        var target = _state[at + 0x1C] & 15;
        var volume = _state[at + 0x1C] >> 4;
        if ((phase & 0x80) != 0)
        {
            Put(at + 0x1F, _state[at + 0x1F] - 1);
            if (_state[at + 0x1F] != 0)
            {
                return;
            }

            _state[at + 0x1D] = 0;
            volume = 0;
        }
        else
        {
            var address = 0x4BCF + _delta + ((_state[at + 0x1E] + phase) & 255);
            var data = Rom(address);
            Put(at + 0x1F, _state[at + 0x1F] + 16);
            if (_state[at + 0x1F] != (data & 0xF0))
            {
                return;
            }

            _state[at + 0x1F] = 0;
            var step = data & 15;
            if (phase == 1)
            {
                volume += step;
                if (volume >= target)
                {
                    volume = target;
                    _state[at + 0x1D] = 2;
                }
            }
            else if (phase is 2 or 4)
            {
                volume -= step;
                if (volume <= 0)
                {
                    var tail = _state[at + 0x20];
                    if (tail != 0)
                    {
                        Put(at + 0x1F, tail & 0xFC);
                        _state[at + 0x1D] = 0x80;
                        volume = (tail & 3) + 1;
                    }
                    else
                    {
                        _state[at + 0x1D] = 0;
                        volume = 0;
                    }
                }
                else if (phase == 2 && volume <= Math.Max(target - Rom(address + 1), 0))
                {
                    volume = Math.Max(target - Rom(address + 1), 0);
                    _state[at + 0x1D] = 3;
                }
            }
            else
            {
                return;
            }
        }

        Put(at + 0x1C, (volume << 4) | target);
        _state[at] |= 0x10;
    }

    private void Output(int at, int index)
    {
        var flags = _state[at];
        _state[at] &= 0xE0;
        if (index is 0 or 3 && (flags & 0x44) == 0x44 && Preset(at, index))
        {
            return;
        }

        if ((flags & 1) != 0)
        {
            Routing(_state[at + 0xB]);
        }

        if (index < 2)
        {
            if ((flags & 2) != 0)
            {
                Emit(index == 0 ? 0xFF11 : 0xFF16, _state[at + 0xC], 0x4621);
            }
        }
        else if (index == 2 && (flags & 2) != 0)
        {
            var source = 0x4C4F + _delta + ((_state[at + 0xC] & 15) << 4);
            Emit(0xFF1A, 0, 0x4629);
            for (var i = 0; i < 16; i++)
            {
                Emit(0xFF30 + i, Rom(source + i), 0x4629);
            }

            var control = _state[at + 0x1B] | 0x80;
            Emit(0xFF1A, control, 0x4629);
            Emit(0xFF1E, control, 0x4629);
        }

        if ((flags & 8) != 0)
        {
            if (index == 3)
            {
                Emit(0xFF22, _state[at + 0x15], 0x46A8);
            }
            else
            {
                var pitch = (Word(at + 0x13) + Word(at + 0x15) + Word(at + 0x17) + Word(at + 0x19)) & 65535;
                var octave = (pitch / 192) & 255;
                var period = RomWord(0x4A40 + _delta + pitch % 192 * 2);
                var frequency = (2048 - (octave >= 16 ? 0 : period >> octave)) & 2047;
                var register = index switch { 0 => 0xFF13, 1 => 0xFF18, _ => 0xFF1D };
                Emit(register, frequency, 0x465A);
                Emit(register + 1, frequency >> 8, 0x465A);
                Put(at + 0x1B, frequency >> 8);
            }

            if (index == 0)
            {
                Emit(0xFF10, 0, 0x4511);
            }
        }

        if ((flags & 0x10) == 0)
        {
            return;
        }

        if (index == 2)
        {
            var volume = Math.Max((_state[at + 0x1C] & 0xF0) - _state[7], 0);
            var level = ((0x40 - ((volume & 0xC0) >> 2)) & 0x30) << 1;
            Emit(0xFF1C, level, 0x46E9);
        }
        else
        {
            var value = (flags & 0x24) == 0x24
                ? Math.Max(((_state[at + 0x1C] & 15) << 4) - _state[7], 0) | _state[at + 0x1E]
                : Math.Max((_state[at + 0x1C] & 0xF0) - _state[7], 0) | 8;
            var register = index switch { 0 => 0xFF12, 1 => 0xFF17, _ => 0xFF21 };
            Emit(register, value, 0x46B3);
            Emit(register + 2, _state[at + 0x1B] | 0x80, 0x46B3);
        }
    }

    private bool Preset(int at, int index)
    {
        var attenuation = 0xF0 - Math.Max(((_state[at + 0x1C] & 15) << 4) - _state[7], 0);
        Put(0x15, attenuation);
        var selector = _state[at + 0x15];
        var strideOffset = (RotateLeft(selector, 2) + selector * (index == 0 ? 2 : 1)) & 255;
        var source = (index == 0 ? 0x4C10 : 0x4C22) + _delta + strideOffset;
        var register = index == 0 ? 0xFF10 : 0xFF20;
        var handler = index == 0 ? 0x457D : 0x4563;
        if (index == 0)
        {
            Emit(register++, Rom(source++), handler);
        }

        Emit(register++, Rom(source++), handler);
        var envelope = Rom(source++);
        var volume = (envelope & 0xF0) - attenuation <= 0 ? 8 : envelope - attenuation;
        Emit(register++, volume, handler);
        Emit(register++, Rom(source++), handler);
        var control = Rom(source++);
        Emit(register, volume == 8 ? 0x80 : control, handler);
        // The preset routing byte is combined in A only; native45C8 does not
        // overwrite the channel's stored routing byte before jumping to45F4.
        Routing((_state[at + 0xB] & 0xF0) | Rom(source));
        return _state[7] != 0xF0;
    }

    private void Routing(int value)
    {
        if (_state[7] == 0xF0)
        {
            return;
        }

        var bits = Rom(0x4A3C + _delta + (value & 3));
        var mask = 0xEE;
        for (var i = 0; i < (value & 0x30) >> 4; i++)
        {
            mask = RotateLeft(mask, 1);
            bits = (byte)RotateLeft(bits, 1);
        }

        Put(0x14, (_state[0x14] & mask) | bits);
    }
}
