using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Bounded Standard MIDI Files with original event data and exact relative timing.</summary>
public sealed class StandardMidiFile
{
    public const int MaximumBytes = 4 * 1024 * 1024;
    public const int MaximumEvents = 262144;
    public const int MaximumTracks = 256;
    public const int MaximumTimelineSeconds = 86400;

    private StandardMidiFile(int format, int division, byte[] headerExtension,
        IReadOnlyList<MidiTrack> tracks, IReadOnlyList<OtherChunk> otherChunks, CancellationToken token)
    {
        Format = format;
        Division = division;
        HeaderExtension = headerExtension;
        Tracks = tracks;
        OtherChunks = otherChunks;
        HasNonConductorTempo = format == 1 && tracks.Skip(1).Any(track => track.Events.Any(e => e.MetaType == 0x51));
        // Format 2 stores independent patterns. Equal-tick ordering for formats
        // 0/1 is original track then original event order, including tempo changes.
        var sequences = format == 2
            ? tracks.Select(track => track.Events.ToArray()).ToArray()
            :
            [
                tracks.SelectMany(track => track.Events).OrderBy(e => e.Tick)
                    .ThenBy(e => e.Track).ThenBy(e => e.Order).ToArray()
            ];
        var timelines = new List<Timeline>();
        for (var sequence = 0; sequence < sequences.Length; sequence++)
        {
            token.ThrowIfCancellationRequested();
            var events = sequences[sequence];
            long previousTick = 0, numerator = 0;
            var tempo = 500000;
            var smpte = (division & 0x8000) != 0;
            var fps = smpte ? -(sbyte)(division >> 8) : 0;
            var framesPerSecondNumerator = fps == 29 ? 30000L : fps;
            var smpteTickMultiplier = fps == 29 ? 1001 : 1;
            var denominator = smpte
                ? framesPerSecondNumerator * (division & 255)
                : division * 1000000L;
            foreach (var item in events)
            {
                token.ThrowIfCancellationRequested();
                var multiplier = smpte ? smpteTickMultiplier : tempo;
                var increment = checked((item.Tick - previousTick) * multiplier);
                numerator = checked(numerator + increment);
                if (numerator > denominator * MaximumTimelineSeconds)
                {
                    throw new InvalidDataException("MIDI timeline exceeds the 24-hour parsing limit.");
                }

                item.Seconds = Time.Reduce(numerator, denominator);
                previousTick = item.Tick;
                if (item.MetaType == 0x51)
                {
                    tempo = (item.Payload[0] << 16) | (item.Payload[1] << 8) | item.Payload[2];
                }
            }

            timelines.Add(new Timeline(sequence, events, Time.Reduce(numerator, denominator)));
        }

        Timelines = timelines;
    }

    public int Format { get; }
    public int Division { get; }
    public byte[] HeaderExtension { get; }
    public IReadOnlyList<MidiTrack> Tracks { get; }
    public IReadOnlyList<OtherChunk> OtherChunks { get; }
    public IReadOnlyList<Timeline> Timelines { get; }
    public bool HasNonConductorTempo { get; }

    public static bool HasMagic(ReadOnlySpan<byte> data)
    {
        return data.StartsWith("MThd"u8);
    }

    public static StandardMidiFile Parse(ReadOnlySpan<byte> data, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length is < 14 or > MaximumBytes)
        {
            throw new InvalidDataException("MIDI file length is outside the supported range.");
        }

        try
        {
            var cursor = new Cursor(data);
            if (!cursor.Take(4).SequenceEqual("MThd"u8))
            {
                throw new InvalidDataException("Expected a Standard MIDI File header.");
            }

            var headerLength = cursor.Length();
            if (headerLength < 6)
            {
                throw new InvalidDataException("MIDI header is shorter than six bytes.");
            }

            var header = new Cursor(cursor.Take(headerLength));
            var format = header.U16();
            var count = header.U16();
            var division = header.U16();
            if (format > 2 || count is < 1 or > MaximumTracks || (format == 0 && count != 1))
            {
                throw new InvalidDataException("Invalid MIDI format or track count.");
            }

            if ((division & 0x8000) == 0)
            {
                if (division == 0)
                {
                    throw new InvalidDataException("MIDI PPQN cannot be zero.");
                }
            }
            else if ((sbyte)(division >> 8) is not (-24 or -25 or -29 or -30) || (division & 255) == 0)
            {
                throw new InvalidDataException("Invalid MIDI SMPTE division.");
            }

            var extension = header.Take(headerLength - 6).ToArray();
            var tracks = new List<MidiTrack>();
            var otherChunks = new List<OtherChunk>();
            var totalEvents = 0;
            var chunks = 0;
            while (!cursor.AtEnd)
            {
                token.ThrowIfCancellationRequested();
                if (++chunks > 4096)
                {
                    throw new InvalidDataException("MIDI chunk count exceeds the parsing limit.");
                }

                var offset = cursor.Position;
                var id = cursor.Take(4);
                var raw = cursor.Take(cursor.Length());
                if (id.SequenceEqual("MTrk"u8))
                {
                    if (tracks.Count >= count)
                    {
                        throw new InvalidDataException("MIDI contains more tracks than declared.");
                    }

                    var events = ReadTrack(raw, tracks.Count, ref totalEvents, token);
                    tracks.Add(new MidiTrack(tracks.Count, offset + 8, raw.Length, events));
                }
                else
                {
                    otherChunks.Add(new OtherChunk(id.ToArray(), offset, raw.ToArray()));
                }
            }

            if (tracks.Count != count)
            {
                throw new InvalidDataException("MIDI declared track count does not match its chunks.");
            }

            return new StandardMidiFile(format, division, extension, tracks, otherChunks, token);
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("MIDI length or timing exceeds the supported range.", ex);
        }
    }

    private static List<MidiEvent> ReadTrack(ReadOnlySpan<byte> raw, int track, ref int totalEvents,
        CancellationToken token)
    {
        var cursor = new Cursor(raw);
        var events = new List<MidiEvent>();
        byte running = 0;
        long tick = 0;
        var ended = false;
        while (!cursor.AtEnd)
        {
            token.ThrowIfCancellationRequested();
            if (++totalEvents > MaximumEvents)
            {
                throw new InvalidDataException("MIDI event count exceeds the parsing limit.");
            }

            var offset = cursor.Position;
            var delta = cursor.Vlq();
            tick = checked(tick + delta);
            var omitted = cursor.Peek() < 128;
            var status = omitted ? running : cursor.Byte();
            if (omitted && running == 0)
            {
                throw new InvalidDataException("MIDI running status has no preceding channel status.");
            }

            var meta = -1;
            byte[] payload;
            if (status is >= 0x80 and <= 0xef)
            {
                running = status;
                var length = status >> 4 is 12 or 13 ? 1 : 2;
                payload = cursor.Take(length).ToArray();
                if (payload.Any(value => value >= 128))
                {
                    throw new InvalidDataException("MIDI channel payload contains a status byte.");
                }
            }
            else if (status is 0xf0 or 0xf7 or 0xff)
            {
                running = 0; // Both meta and SysEx events cancel SMF running status.
                if (status == 0xff)
                {
                    meta = cursor.Byte();
                    if (meta >= 128)
                    {
                        throw new InvalidDataException("Invalid MIDI meta-event type.");
                    }
                }

                payload = cursor.Take(cursor.Vlq()).ToArray();
                if (meta == 0x2f)
                {
                    if (payload.Length != 0 || !cursor.AtEnd)
                    {
                        throw new InvalidDataException("MIDI end-of-track must be empty and last.");
                    }

                    ended = true;
                }

                if (meta == 0x51 && (payload.Length < 3 || (payload[0] | payload[1] | payload[2]) == 0))
                {
                    throw new InvalidDataException("MIDI tempo must contain a positive three-byte value.");
                }
            }
            else
            {
                throw new InvalidDataException("Unsupported status in MIDI track.");
            }

            events.Add(new MidiEvent(track, events.Count, offset, cursor.Position - offset, delta, tick,
                status, meta, omitted, payload));
        }

        if (!ended)
        {
            throw new InvalidDataException("MIDI track lacks an end-of-track event.");
        }

        return events;
    }

    public sealed record MidiEvent(
        int Track,
        int Order,
        int Offset,
        int EncodedLength,
        long Delta,
        long Tick,
        byte Status,
        int MetaType,
        bool RunningStatus,
        byte[] Payload)
    {
        public bool IsChannel => Status is >= 0x80 and <= 0xef;
        public int Channel => IsChannel ? Status & 15 : -1;
        public int Message => IsChannel ? Status >> 4 : -1;
        public Time Seconds { get; internal set; } = new(0, 1);
    }

    /// <summary>Reduced rational seconds from the sequence's tick-zero origin.</summary>
    public readonly record struct Time(long Numerator, long Denominator)
    {
        public double TotalSeconds => Numerator / (double)Denominator;

        public long FloorFrames(int sampleRate)
        {
            if (sampleRate is < 1 or > 192000)
            {
                throw new ArgumentOutOfRangeException(nameof(sampleRate));
            }
            // Split before multiplying: a valid 24-hour timeline need not have a
            // numerator small enough for direct numerator * sampleRate in Int64.
            return checked(Numerator / Denominator * sampleRate
                           + Numerator % Denominator * sampleRate / Denominator);
        }

        internal static Time Reduce(long numerator, long denominator)
        {
            var a = numerator;
            var b = denominator;
            while (b != 0)
            {
                (a, b) = (b, a % b);
            }

            return new Time(numerator / a, denominator / a);
        }
    }

    public sealed record MidiTrack(int Index, int Offset, int Length, IReadOnlyList<MidiEvent> Events);

    public sealed record OtherChunk(byte[] Id, int Offset, byte[] Payload);

    public sealed record Timeline(int Sequence, IReadOnlyList<MidiEvent> Events, Time Duration);

    private ref struct Cursor(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        public int Position { get; private set; }
        public bool AtEnd => Position == _data.Length;

        public byte Peek()
        {
            if (AtEnd)
            {
                throw new InvalidDataException("Truncated MIDI event.");
            }

            return _data[Position];
        }

        public byte Byte()
        {
            return Take(1)[0];
        }

        public int U16()
        {
            return BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        }

        public int Length()
        {
            return checked((int)BinaryPrimitives.ReadUInt32BigEndian(Take(4)));
        }

        public ReadOnlySpan<byte> Take(int length)
        {
            if (length < 0 || length > _data.Length - Position)
            {
                throw new InvalidDataException("Truncated MIDI field or payload.");
            }

            var span = _data.Slice(Position, length);
            Position += length;
            return span;
        }

        public int Vlq()
        {
            var value = 0;
            for (var i = 0; i < 4; i++)
            {
                var octet = Byte();
                value = value * 128 + (octet & 127);
                if (octet < 128)
                {
                    return value;
                }
            }

            throw new InvalidDataException("MIDI variable-length quantity exceeds four bytes.");
        }
    }
}
