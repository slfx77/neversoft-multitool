namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps3Bank3DAudioSequencer
{
    private int Order(int at, int pointer)
    {
        _state[at + 4] = Read(pointer);
        var index = Read(pointer + 1);
        PutWord(at + 5, pointer + 2);
        return ReadWord(0x4A1A + 2 * index);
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
        var special = channel == 2 && !shadow ? value == 255 : value is 253 or 254 or 255;
        byte? instrument = special ? null : Read(pointer + 2);
        PutWord(destination + 2, pointer + (special ? 2 : 3));
        return new SequenceEvent(value, instrument, effect);
    }

    private void Instrument(int channel, int index)
    {
        var at = ChannelBases[channel];
        var pointer = ReadWord((channel == 3 ? 0x4AE0 : 0x4A6A) + 2 * index);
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
        else
        {
            Emit(0x44B0, 0x20, Read(pointer));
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
        var period = kind == 0 ? 0 : ReadWord(0x47C0 + 2 * ((_state[at + baseNote] + offset) & 255));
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
                Emit(channel == 0 ? 0x406E : 0x4234, register + 2, _state[at + 8]);
                Emit(channel == 0 ? 0x4076 : 0x423C, register + 4, 128);
            }
            else if (command.Value == 253)
            {
                _state[at + 9] = 1;
                Emit(channel == 0 ? 0x4087 : 0x424D, register + 2, _state[at + 7]);
            }
        }

        if (_state[at + 9] != 0)
        {
            _state[at + 9] = 0;
            Emit(channel == 0 ? 0x40F6 : 0x42C7, register + 2, _state[at + 7]);
            Emit(channel == 0 ? 0x40FA : 0x42CB, register + 4, 128);
        }

        Emit(channel == 0 ? 0x40FE : 0x42CF, register + 1, _state[at + 10]);
        var period = Pitch(at, 0xB, 0x10, 0x13, 0xE, 0x16);
        Emit(channel == 0 ? 0x418C : 0x435D, register + 4, period >> 8);
        Emit(channel == 0 ? 0x418F : 0x4360, register + 3, period);
    }

    private void Wave()
    {
        var pending = Event(2);
        if (pending is { Instrument: { } stream } command)
        {
            Put(0x45, command.Value + _state[0x32]);
            RequestStream(stream);
        }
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
                Emit(0x4471, 0x21, _state[0x4E]);
                Emit(0x4475, 0x23, 128);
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
            Emit(0x44EA, 0x21, _state[0x4D]);
            Emit(0x44EE, 0x23, 128);
        }

        Emit(0x44F0, 0x20, trigger ? 128 : 0);
        Emit(0x4512, 0x22, Parameter(0x50, 1));
        Emit(0x4532, 0x23, Parameter(0x53, 1));
    }

    private void Shadow()
    {
        if (_state[0x5F] != 255)
        {
            var underlying = Word(0x5F);
            if (underlying == 0)
            {
                // Original 4541 DEC [0000] reads E1 and writes E0 to cartridge
                // control. The nonzero result skips the decoder, then joins the
                // common C461 tail. The verified ROM remains immutable.
                EmitCartridgeControl(unchecked((byte)(Read(0) - 1)));
            }
            else
            {
                if (underlying is not (0xC417 or 0xC446))
                {
                    throw Invalid("Unknown explicit underlying channel address");
                }
                var pending = Event(_state[0x5F] == 0x17 ? 1 : 3, true);
                if (pending is { Instrument: { } instrument })
                {
                    _ = ReadWord(0x4A6A + 2 * instrument);
                }
            }
        }

        if (_state[0x61] == 255)
        {
            _state[0x5F] = 255; // Preserve the high pointer byte and stop marker.
        }
    }

    private void Update()
    {
        Pulse(0);
        Pulse(1);
        Wave();
        Noise();
        Shadow();
    }

    private readonly record struct SequenceEvent(byte Value, byte? Instrument, bool Secondary);
}
