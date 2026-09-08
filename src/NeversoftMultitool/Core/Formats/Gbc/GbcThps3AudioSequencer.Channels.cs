namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps3AudioSequencer
{
    private int Order(int at, int pointer)
    {
        _state[at + 4] = Read(pointer);
        var index = Read(pointer + 1);
        PutWord(at + 5, pointer + 2);
        return ReadWord(0x4A69 + 2 * index);
    }

    private SequenceEvent? Event(int channel, bool shadow = false)
    {
        var at = ChannelBases[channel];
        var effect = !shadow && channel is 1 or 3 && _state[0x5F] == at;
        var active = effect ? 0x56 : at;
        if (!Decrement(active))
        {
            return null;
        }

        _state[active] = effect ? (byte)1 : _state[0x62 + channel];
        if (!Decrement(active + 1))
        {
            return null;
        }

        var pointer = Word(active + 2);
        var duration = Read(pointer);
        var destination = active;
        if (duration == 255)
        {
            if (channel == 0 && !shadow)
            {
                _state[0x6C] = 255;
            }

            pointer = Order(active, ReadWord(pointer + 1));
            // The native redirect tail writes the fixed underlying channel
            // even for an explicitly restored secondary FF order event.
            destination = at;
            duration = Read(pointer);
        }
        else if (duration == 0)
        {
            if (effect)
            {
                var high = Read(pointer + 2);
                if (high == 0)
                {
                    _state[0x61] = 255;
                    _state[at + 7] = _state[at + 8] = 1;
                    return null;
                }

                pointer = Read(pointer + 1) | (high << 8);
                PutWord(active + 2, pointer);
                duration = Read(pointer);
            }
            else
            {
                pointer = Order(at, Word(at + 5));
                duration = Read(pointer);
            }
        }

        _state[destination + 1] = duration;
        var value = Read(pointer + 1);
        var special = channel == 2 && !shadow ? value is 254 or 255 : value is 253 or 254 or 255;
        byte? instrument = special ? null : Read(pointer + 2);
        PutWord(destination + 2, pointer + (special ? 2 : 3));
        return new SequenceEvent(value, instrument, effect);
    }

    private void Instrument(int channel, int index)
    {
        var at = ChannelBases[channel];
        var pointer = ReadWord((channel == 3 ? 0x4B8D : 0x4B11) + 2 * index);
        if (channel is 0 or 1)
        {
            _state[at + 10] = Read(pointer);
            _state[at + 7] = Read(pointer + 1);
            _state[at + 8] = Read(pointer + 2);
            PutWord(at + 0xE, 0);
            _state[at + 9] = 1;
            InstallParameter(at + 0x10, pointer + 3);
            InstallParameter(at + 0xB, pointer + 5);
            InstallParameter(at + 0x13, pointer + 7);
        }
        else if (channel == 2)
        {
            PutWord(at + 10, ReadWord(pointer + 2)); // Alternate level pointer, activated by FE.
            PutWord(at + 0xF, 0);
            InstallParameter(at + 7, pointer);
            InstallParameter(at + 0x11, pointer + 4);
            InstallParameter(at + 0xC, pointer + 6);
            InstallParameter(at + 0x14, pointer + 8);
        }
        else
        {
            Emit(0x45D6, 0x20, Read(pointer));
            _state[at + 7] = Read(pointer + 1);
            _state[at + 8] = Read(pointer + 2);
            _state[at + 9] = 1;
            InstallParameter(at + 0xA, pointer + 3);
            InstallParameter(at + 0xD, pointer + 5);
        }
    }

    private void InstallParameter(int counter, int source)
    {
        _state[counter] = 1;
        PutWord(counter + 1, ReadWord(source));
    }

    private int Pitch(int at, int delta, int note, int mode, int accumulator, int baseNote)
    {
        PutWord(at + accumulator, Word(at + accumulator) + Parameter(at + delta, 2));
        var offset = Parameter(at + note, 1);
        var kind = Parameter(at + mode, 1);
        var period = kind == 0 ? 0 : ReadWord(0x48F7 + 2 * ((_state[at + baseNote] + offset) & 255));
        if (kind is 0 or 2)
        {
            period += Word(at + accumulator);
        }

        return period & 2047;
    }

    private void Pulse(int channel)
    {
        var at = ChannelBases[channel];
        var register = 0x10 + 5 * channel;
        var pending = Event(channel);
        if (pending is { } command)
        {
            if (command.Instrument is { } instrument)
            {
                Put(at + 0x16, command.Value + (command.Secondary ? 0 : _state[at + 4]));
                Instrument(channel, instrument);
                return;
            }

            if (command.Value == 254)
            {
                Emit(channel == 0 ? 0x406B : 0x4231, register + 2, _state[at + 8]);
                Emit(channel == 0 ? 0x4073 : 0x4239, register + 4, 128);
            }
            else if (command.Value == 253)
            {
                _state[at + 9] = 1;
                Emit(channel == 0 ? 0x4084 : 0x424A, register + 2, _state[at + 7]);
            }
        }

        if (_state[at + 9] != 0)
        {
            _state[at + 9] = 0;
            Emit(channel == 0 ? 0x40F3 : 0x42C4, register + 2, _state[at + 7]);
            Emit(channel == 0 ? 0x40F7 : 0x42C8, register + 4, 128);
        }

        Emit(channel == 0 ? 0x40FB : 0x42CC, register + 1, _state[at + 10]);
        var period = Pitch(at, 0xB, 0x10, 0x13, 0xE, 0x16);
        Emit(channel == 0 ? 0x4189 : 0x435A, register + 4, period >> 8);
        Emit(channel == 0 ? 0x418C : 0x435D, register + 3, period);
    }

    private void Wave()
    {
        var pending = Event(2);
        if (pending is { } command)
        {
            if (command.Instrument is { } instrument)
            {
                Put(0x45, command.Value + _state[0x32]);
                Instrument(2, instrument);
                return;
            }

            if (command.Value == 254)
            {
                _state[0x35] = 1;
                PutWord(0x36, Word(0x38));
            }
        }

        Emit(0x4456, 0x1C, Parameter(0x35, 1));
        var period = Pitch(0x2E, 0xC, 0x11, 0x14, 0xF, 0x17);
        Emit(0x44E7, 0x1E, period >> 8);
        _state[0x6B] = (byte)(period >> 8);
        Emit(0x44ED, 0x1D, period);
        _state[0x6A] = (byte)(period & 255);
        Emit(0x44F4, 0x1B, 16);
    }

    private void Noise()
    {
        var pending = Event(3);
        if (pending is { } command)
        {
            if (command.Instrument is { } instrument)
            {
                Instrument(3, instrument);
                return;
            }

            if (command.Value == 254)
            {
                Emit(0x4597, 0x21, _state[0x4E]);
                Emit(0x459B, 0x23, 128);
                return;
            }

            if (command.Value == 253)
            {
                _state[0x4F] = 1;
                return;
            }
        }

        var trigger = _state[0x4F] != 0;
        if (trigger)
        {
            _state[0x4F] = 0;
            Emit(0x4610, 0x21, _state[0x4D]);
            Emit(0x4614, 0x23, 128);
        }

        Emit(0x4616, 0x20, trigger ? 128 : 0);
        Emit(0x4638, 0x22, Parameter(0x50, 1));
        Emit(0x4658, 0x23, Parameter(0x53, 1));
    }

    private void Shadow()
    {
        if (_state[0x5F] != 255)
        {
            if (Word(0x5F) is not (0xC417 or 0xC446))
            {
                throw Invalid("Unknown explicit underlying channel address");
            }

            var pending = Event(_state[0x5F] == 0x17 ? 1 : 3, true);
            if (pending is { Instrument: { } instrument })
            {
                _ = ReadWord(0x4B11 + 2 * instrument);
            }
        }

        if (_state[0x61] == 255)
        {
            _state[0x5F] = 255; // Preserve the high pointer byte and stop marker.
        }
    }

    private void WaveMemory()
    {
        if (!Decrement(0x67))
        {
            return;
        }

        var pointer = (Word(0x68) + 2) & 65535;
        var duration = Read(pointer++);
        if (duration == 0)
        {
            pointer = ReadWord(pointer);
            duration = Read(pointer++);
        }

        _state[0x67] = duration;
        var register = Read(pointer);
        var value = Read(pointer + 1);
        PutWord(0x68, pointer);
        Emit(0x473F, 0x1A, 0);
        Emit(0x4742, register, value);
        Emit(0x4745, 0x1A, 128);
        Emit(0x474C, 0x1E, _state[0x6B] ^ 128);
        Emit(0x4751, 0x1D, _state[0x6A]);
    }

    private void Update()
    {
        Pulse(0);
        Pulse(1);
        Wave();
        Noise();
        Shadow();
        WaveMemory();
    }

    private readonly record struct SequenceEvent(byte Value, byte? Instrument, bool Secondary);
}
