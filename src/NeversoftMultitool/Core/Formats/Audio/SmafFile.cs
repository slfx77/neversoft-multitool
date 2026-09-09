using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Strict MA-2 HandyPhone SMAF data with original bytes, authored voices and metric events.</summary>
public sealed class SmafFile
{
    public const int MaximumBytes = 1024 * 1024;
    public const int MaximumEvents = 100000;
    public const int MaximumMilliseconds = 600000;

    private SmafFile(string hash, int length, ushort checksum, IReadOnlyList<Chunk> chunks,
        IReadOnlyList<SmafTrack> tracks, IReadOnlyList<Voice> voices)
    {
        Sha256 = hash;
        ByteCount = length;
        Checksum = checksum;
        Chunks = chunks;
        Tracks = tracks;
        Voices = voices;
        DurationMilliseconds = tracks.Max(t => t.Events[^1].Milliseconds);
    }

    public string Sha256 { get; }
    public int ByteCount { get; }
    public ushort Checksum { get; }
    public IReadOnlyList<Chunk> Chunks { get; }
    public IReadOnlyList<SmafTrack> Tracks { get; }
    public IReadOnlyList<Voice> Voices { get; }
    public int DurationMilliseconds { get; }

    public static bool HasMagic(ReadOnlySpan<byte> data)
    {
        return data.StartsWith("MMMD"u8);
    }

    public static SmafFile Parse(ReadOnlySpan<byte> data, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length is < 18 or > MaximumBytes || !HasMagic(data) ||
            BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != data.Length - 8)
        {
            throw Invalid("Invalid file header or length");
        }

        var checksum = BinaryPrimitives.ReadUInt16BigEndian(data[^2..]);
        if (Crc(data[..^2], token) != checksum)
        {
            throw Invalid("Checksum does not match original bytes");
        }

        var chunks = ReadChunks(data, 8, data.Length - 2, token);
        var tracks = new List<SmafTrack>();
        var voices = new List<Voice>();
        var eventCount = 0;
        if (chunks.Count(c => c.IdHex == "434e5449") != 1)
        {
            throw Invalid("Expected one contents chunk");
        }

        foreach (var chunk in chunks)
        {
            token.ThrowIfCancellationRequested();
            if (chunk.IdHex == "434e5449")
            {
                continue;
            }

            if (!chunk.IdHex.StartsWith("4d5452", StringComparison.Ordinal))
            {
                throw Invalid("Unsupported non-score chunk");
            }

            var number = Convert.ToByte(chunk.IdHex[6..], 16);
            if (number is < 1 or > 4 || tracks.Any(t => t.Number == number))
            {
                throw Invalid("Unsupported or duplicated MA-2 score track");
            }

            if (chunk.Length < 6)
            {
                throw Invalid("Truncated score header");
            }

            var start = chunk.Offset + 8;
            var header = data.Slice(start, 6);
            if (header[0] != 0 || header[1] != 0 || header[2] != 2 || header[3] != 2)
            {
                throw Invalid(
                    "Only HandyPhone stream sequences with four-millisecond duration/gate units are supported");
            }

            var children = ReadChunks(data, start + 6, start + chunk.Length, token);
            if (children.Select(c => c.IdHex).Distinct().Count() != children.Count ||
                children.Any(c => c.IdHex is not ("4d737049" or "4d747375" or "4d747371")))
            {
                throw Invalid("Unknown or duplicated score subchunk");
            }

            var sequence = children.SingleOrDefault(c => c.IdHex == "4d747371") ?? throw Invalid("Missing sequence");
            var seek = children.SingleOrDefault(c => c.IdHex == "4d737049") ??
                       throw Invalid("Missing authored seek range");
            var seekData = data.Slice(seek.Offset + 8, seek.Length);
            if (seekData.Length != 16 || !seekData[..3].SequenceEqual("st:"u8) ||
                !seekData.Slice(7, 4).SequenceEqual(",sp:"u8) || seekData[15] != ',')
            {
                throw Invalid("Unsupported seek metadata");
            }

            var seekStart = BinaryPrimitives.ReadUInt32BigEndian(seekData[3..]);
            var seekStop = BinaryPrimitives.ReadUInt32BigEndian(seekData[11..]);
            if (seekStart != 0 || sequence.Length < 4 || seekStop != sequence.Length - 4)
            {
                throw Invalid("Only complete authored sequence ranges are supported");
            }

            var setup = children.SingleOrDefault(c => c.IdHex == "4d747375");
            if (setup != null)
            {
                var at = setup.Offset + 8;
                var end = at + setup.Length;
                while (at < end)
                {
                    token.ThrowIfCancellationRequested();
                    if (end - at < 3 || data[at] != 255 || data[at + 1] != 240 || data[at + 2] > end - at - 3)
                    {
                        throw Invalid("Invalid setup exclusive framing");
                    }

                    var length = data[at + 2];
                    if (voices.Count == 16)
                    {
                        throw Invalid("Voice count exceeds the MA-2 limit");
                    }

                    voices.Add(ReadVoice(data.Slice(at + 3, length), number, at, voices.Count));
                    at += 3 + length;
                }
            }

            var events = ReadEvents(data.Slice(sequence.Offset + 8, sequence.Length), sequence.Offset + 8,
                ref eventCount, token);
            tracks.Add(new SmafTrack(number, header[0], header[1], header[2], header[3], Hex(header[4..]),
                (int)seekStart, (int)seekStop, children, events));
        }

        if (tracks.Count == 0 || voices.Count == 0)
        {
            throw Invalid("Missing score or authored voices");
        }
        // The source loads setup definitions in track-number order.
        voices = voices.OrderBy(v => v.Track).ThenBy(v => v.Offset).Select((v, index) => v with { Index = index })
            .ToList();
        if (voices.Select(v => (v.Bank, v.Program)).Distinct().Count() != voices.Count)
        {
            throw Invalid("Duplicate authored bank/program binding");
        }

        return new SmafFile(Convert.ToHexStringLower(SHA256.HashData(data)), data.Length, checksum, chunks,
            tracks.OrderBy(t => t.Number).ToArray(), voices);
    }

    private static Voice ReadVoice(ReadOnlySpan<byte> data, int track, int offset, int index)
    {
        if (data.Length < 8 || data[0] != 0x43 || data[1] != 3 || data[^1] != 247)
        {
            throw Invalid("Unsupported setup voice exclusive");
        }

        var p = data[2..^1];
        var algorithm = p[3] & 7;
        var count = algorithm < 2 ? 2 : 4;
        if (p[0] >= 16 || p.Length != 5 + count * 5)
        {
            throw Invalid("Invalid MA-2 voice header/operator count");
        }

        var operators = new List<FmOperator>(count);
        for (var i = 0; i < count; i++)
        {
            var raw = p.Slice(5 + i * 5, 5);
            operators.Add(new FmOperator(i, Hex(raw), raw[0] >> 4, (raw[0] >> 3) & 1, (raw[0] >> 2) & 1,
                (raw[0] >> 1) & 1, raw[0] & 1, raw[1] >> 4, raw[1] & 15, raw[2] >> 4, raw[2] & 15,
                raw[3] >> 2, raw[3] & 3, raw[4] >> 6, (raw[4] >> 4) & 3, (raw[4] >> 3) & 1, raw[4] & 7));
        }

        return new Voice(index, track, offset, Hex(data), p[0], p[1], p[2] & 127, p[2], p[3] >> 6,
            (p[3] >> 3) & 7, algorithm, p[4] & 3, p[4], operators);
    }

    private static List<SmafEvent> ReadEvents(ReadOnlySpan<byte> data, int offset, ref int total,
        CancellationToken token)
    {
        var reader = new EventReader(data, offset);
        var events = new List<SmafEvent>();
        var milliseconds = 0;
        while (!reader.AtEnd)
        {
            token.ThrowIfCancellationRequested();
            if (++total > MaximumEvents)
            {
                throw Invalid("Event count exceeds the aggregate budget");
            }

            var start = reader.Position;
            if (reader.Remaining == 4 && reader.RemainingData.SequenceEqual(new byte[4]))
            {
                events.Add(new SmafEvent(events.Count, offset + start, milliseconds, 0, "end", Hex(reader.RemainingData)));
                return events;
            }

            var delta = reader.Duration();
            milliseconds = checked(milliseconds + delta * 4);
            if (milliseconds > MaximumMilliseconds)
            {
                throw Invalid("Timeline exceeds ten minutes");
            }

            var code = reader.Byte();
            var channel = -1;
            var value = 0;
            var note = 0;
            var octave = 0;
            var gate = 0;
            string kind;
            string? exclusive = null;
            if (code == 255)
            {
                var subcode = reader.Byte();
                if (subcode == 0)
                {
                    kind = "nop";
                }
                else if (subcode == 240)
                {
                    var length = reader.Byte();
                    var payload = reader.Bytes(length);
                    if (length != 6 || !payload[..3].SequenceEqual(new byte[] { 0x43, 3, 0x90 }) || payload[5] != 247 ||
                        (payload[3] & 0xf0) is not (0xb0 or 0xc0) || ((payload[3] & 0xf0) == 0xc0 && payload[4] >= 64))
                    {
                        throw Invalid("Unsupported timed exclusive");
                    }

                    kind = "exclusive";
                    exclusive = Hex(payload);
                }
                else
                {
                    throw Invalid("Unsupported sequence system event");
                }
            }
            else if (code == 0)
            {
                var control = reader.Byte();
                channel = control >> 6;
                value = control & 15;
                var family = (control >> 4) & 3;
                if (family == 3)
                {
                    kind = value switch
                    {
                        0 => "program",
                        1 => "bank",
                        2 => "octave_shift",
                        3 => "modulation",
                        7 => "volume",
                        10 => "pan",
                        11 => "expression",
                        _ => throw Invalid("Unsupported long controller")
                    };
                    value = reader.Byte();
                    if (kind is not ("bank" or "octave_shift") && value >= 128)
                    {
                        throw Invalid("Controller exceeds its native seven-bit domain");
                    }

                    if (kind == "octave_shift" && value is not (<= 4 or >= 129 and <= 132))
                    {
                        throw Invalid("Unsupported octave shift");
                    }
                }
                else
                {
                    if (value is < 1 or > 14)
                    {
                        throw Invalid("Reserved short controller");
                    }

                    kind = family switch
                    {
                        0 => "expression_short",
                        2 => "modulation_short",
                        _ => throw Invalid("Unsupported short pitch bend")
                    };
                }
            }
            else
            {
                note = code & 15;
                octave = (code >> 4) & 3;
                channel = code >> 6;
                gate = reader.Duration();
                if (note is < 1 or > 12 || gate == 0 || milliseconds + gate * 4 > MaximumMilliseconds)
                {
                    throw Invalid("Invalid note/gate or excessive duration");
                }

                kind = "note";
            }

            events.Add(new SmafEvent(events.Count, offset + start, milliseconds, delta, kind,
                Hex(data.Slice(start, reader.Position - start)), channel, value, note, octave, gate, exclusive));
        }

        throw Invalid("Missing end-of-sequence marker");
    }

    private static List<Chunk> ReadChunks(ReadOnlySpan<byte> data, int at, int end, CancellationToken token)
    {
        var chunks = new List<Chunk>();
        while (at < end)
        {
            token.ThrowIfCancellationRequested();
            if (end - at < 8 || chunks.Count == 16)
            {
                throw Invalid("Truncated or excessive chunk inventory");
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 4)..]);
            if (length > end - at - 8)
            {
                throw Invalid("Chunk extends beyond its container");
            }

            chunks.Add(new Chunk(Hex(data.Slice(at, 4)), at, (int)length, Hex(data.Slice(at + 8, (int)length))));
            at += 8 + (int)length;
        }

        return chunks;
    }

    private static ushort Crc(ReadOnlySpan<byte> data, CancellationToken token)
    {
        var crc = 65535;
        for (var i = 0; i < data.Length; i++)
        {
            if ((i & 4095) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            crc ^= data[i] << 8;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = ((crc << 1) ^ ((crc & 32768) != 0 ? 0x1021 : 0)) & 65535;
            }
        }

        return (ushort)(crc ^ 65535);
    }

    internal static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("SMAF: " + message + ".");
    }

    private static string Hex(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(data);
    }

    public sealed record Chunk(string IdHex, int Offset, int Length, string PayloadHex);

    public sealed record FmOperator(
        int Index,
        string SourceHex,
        int Multiplier,
        int Vibrato,
        int EnvelopeType,
        int Sustain,
        int KeyScaleRate,
        int ReleaseRate,
        int DecayRate,
        int AttackRate,
        int SustainLevel,
        int TotalLevel,
        int KeyScaleLevel,
        int VibratoDepth,
        int AmplitudeDepth,
        int AmplitudeModulation,
        int Waveform);

    public sealed record Voice(
        int Index,
        int Track,
        int Offset,
        string SourceHex,
        int AuthoredVoiceId,
        int Bank,
        int Program,
        int RawProgram,
        int Lfo,
        int Feedback,
        int Algorithm,
        int BasicOctave,
        int RawOctave,
        IReadOnlyList<FmOperator> Operators);

    public sealed record SmafEvent(
        int Order,
        int Offset,
        int Milliseconds,
        int Delta,
        string Kind,
        string SourceHex,
        int Channel = -1,
        int Value = 0,
        int Note = 0,
        int Octave = 0,
        int Gate = 0,
        string? ExclusiveHex = null);

    public sealed record SmafTrack(
        int Number,
        int Format,
        int SequenceType,
        int DurationTimebase,
        int GateTimebase,
        string ChannelStatus,
        int StartOffset,
        int StopOffset,
        IReadOnlyList<Chunk> Chunks,
        IReadOnlyList<SmafEvent> Events);

    private ref struct EventReader(ReadOnlySpan<byte> source, int sourceOffset)
    {
        private readonly ReadOnlySpan<byte> _data = source;

        public int Position { get; private set; }
        public readonly int Remaining => _data.Length - Position;
        public readonly bool AtEnd => Position == _data.Length;
        public readonly ReadOnlySpan<byte> RemainingData => _data[Position..];

        public int Byte()
        {
            if (AtEnd)
            {
                throw Invalid($"Truncated sequence at {sourceOffset + Position}");
            }

            return _data[Position++];
        }

        public ReadOnlySpan<byte> Bytes(int count)
        {
            if (count < 0 || count > Remaining)
            {
                throw Invalid("Truncated sequence payload");
            }

            var result = _data.Slice(Position, count);
            Position += count;
            return result;
        }

        public int Duration()
        {
            var first = Byte();
            if (first < 128)
            {
                return first;
            }

            var second = Byte();
            if (second >= 128)
            {
                throw Invalid("Invalid HandyPhone variable duration");
            }

            return (((first & 127) << 7) | second) + 128;
        }
    }
}
