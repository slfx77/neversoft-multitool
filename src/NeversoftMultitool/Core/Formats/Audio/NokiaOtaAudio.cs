using System.Numerics;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Nokia Smart Messaging basic-song instructions and a portable tone preview.</summary>
public static class NokiaOtaAudio
{
    public enum Op
    {
        Note = 1,
        Scale,
        Style,
        Tempo,
        Volume
    }

    public const int SampleRate = 22050;

    public const string SynthesisNotice =
        "Synthesized Nokia tone preview; handset waveform and speaker response are not encoded in OTA.";

    private const int MaxSeconds = 600;

    private static readonly int[] Tempos =
    [
        25, 28, 31, 35, 40, 45, 50, 56, 63, 70, 80, 90, 100, 112, 125, 140,
        160, 180, 200, 225, 250, 285, 320, 355, 400, 450, 500, 565, 635, 715, 800, 900
    ];

    public static bool HasMagic(ReadOnlySpan<byte> data)
    {
        return data.Length >= 3 && data[0] == 2 && data[1] == 0x4a && data[2] == 0x3a;
    }

    /// <summary>Reads the supplied Latin-1 basic-song carrier to exact EOF.</summary>
    public static Song Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length is < 7 or > 65536)
        {
            throw new InvalidDataException("OTA tone length is outside the supported range.");
        }

        var bits = new Bits(data);
        if (bits.Read(8) != 2 || bits.Read(7) != 0x25)
        {
            throw new InvalidDataException("Expected Nokia OTA ringing-tone programming command.");
        }

        bits.Align();
        if (bits.Read(7) != 0x1d || bits.Read(3) != 1)
        {
            throw new InvalidDataException("Only Nokia OTA Latin-1 basic songs are supported.");
        }

        var title = new char[bits.Read(4)];
        for (var i = 0; i < title.Length; i++)
        {
            title[i] = (char)bits.Read(8);
        }

        var patterns = new Pattern[bits.Read(8)];
        var defined = new bool[4];
        for (var p = 0; p < patterns.Length; p++)
        {
            if (bits.Read(3) != 0)
            {
                throw new InvalidDataException("Invalid OTA pattern header.");
            }

            var id = bits.Read(2);
            var repeats = bits.Read(4);
            var instructions = new Instruction[bits.Read(8)];
            if (instructions.Length == 0 && !defined[id])
            {
                throw new InvalidDataException("OTA pattern references an undefined pattern.");
            }

            for (var i = 0; i < instructions.Length; i++)
            {
                var op = (Op)bits.Read(3);
                if (op == Op.Note)
                {
                    var pitch = bits.Read(4);
                    var duration = bits.Read(3);
                    var modifier = bits.Read(2);
                    if (pitch > 12 || duration > 5)
                    {
                        throw new InvalidDataException("Reserved OTA note or duration.");
                    }

                    instructions[i] = new Instruction(op, pitch, duration, modifier);
                }
                else
                {
                    var width = op switch
                    {
                        Op.Scale or Op.Style => 2,
                        Op.Tempo => 5,
                        Op.Volume => 4,
                        _ => throw new InvalidDataException("Reserved OTA instruction.")
                    };
                    var value = bits.Read(width);
                    if (op == Op.Style && value == 3)
                    {
                        throw new InvalidDataException("Reserved OTA articulation style.");
                    }

                    instructions[i] = new Instruction(op, value);
                }
            }

            if (instructions.Length != 0)
            {
                defined[id] = true;
            }

            patterns[p] = new Pattern(id, repeats, instructions);
        }

        bits.Align();
        if (bits.Read(8) != 0 || !bits.AtEnd)
        {
            throw new InvalidDataException("OTA tone must end with its command terminator and no trailing data.");
        }

        return new Song(new string(title), patterns);
    }

    public static Timeline ReadTimeline(ReadOnlySpan<byte> data)
    {
        var song = Parse(data);
        var definitions = new Instruction[4][];
        var notes = new List<Note>();
        var scale = 1;
        var style = 0;
        var volume = 7;
        var tempo = 63;
        BigInteger frameNumerator = 0;
        BigInteger frameDenominator = 1;
        var start = 0;
        foreach (var pattern in song.Patterns)
        {
            if (pattern.Repeats == 15)
            {
                throw new InvalidDataException(
                    "Infinite OTA pattern repeats require a bounded playback selection; WAV export is unsupported.");
            }

            if (pattern.Instructions.Length != 0)
            {
                definitions[pattern.Id] = pattern.Instructions;
            }

            var instructions = definitions[pattern.Id];
            for (var repeat = 0; repeat <= pattern.Repeats; repeat++)
            {
                foreach (var instruction in instructions)
                {
                    switch (instruction.Operation)
                    {
                        case Op.Scale: scale = instruction.Value; break;
                        case Op.Style: style = instruction.Value; break;
                        case Op.Volume: volume = instruction.Value; break;
                        case Op.Tempo: tempo = Tempos[instruction.Value]; break;
                        case Op.Note:
                            var (modifierNumerator, modifierDenominator) = instruction.Modifier switch
                            {
                                1 => (3, 2),
                                2 => (7, 4),
                                3 => (2, 3),
                                _ => (1, 1)
                            };
                            var denominator = tempo * (1 << instruction.Duration) * modifierDenominator;
                            var gcd = BigInteger.GreatestCommonDivisor(frameDenominator, denominator);
                            var factor = denominator / gcd;
                            frameNumerator = frameNumerator * factor
                                             + 240L * SampleRate * modifierNumerator * (frameDenominator / gcd);
                            frameDenominator *= factor;
                            if (frameNumerator > MaxSeconds * SampleRate * frameDenominator || notes.Count >= 65536)
                            {
                                throw new InvalidDataException(
                                    "OTA playback exceeds the ten-minute or 65,536-note limit.");
                            }
                            // Exact rational accumulation preserves half-sample ties and avoids note-by-note drift.
                            var end = (int)((2 * frameNumerator + frameDenominator) / (2 * frameDenominator));
                            var count = end - start;
                            // OTA specifies style categories, not exact handset articulation envelopes.
                            var audible = (instruction.Value, volume, style) switch
                            {
                                (0, _, _) or (_, 0, _) => 0,
                                (_, _, 1) => count,
                                (_, _, 2) => count / 2,
                                _ => count * 7 / 8
                            };
                            notes.Add(new Note(instruction.Value, scale, tempo, volume, style, start, count, audible));
                            start = end;
                            break;
                    }
                }
            }
        }

        if (start == 0)
        {
            throw new InvalidDataException("OTA song has no timed notes or rests.");
        }

        return new Timeline(song, [.. notes], start);
    }

    public static Timeline? Probe(ReadOnlySpan<byte> data)
    {
        if (!HasMagic(data))
        {
            return null;
        }

        try
        {
            return ReadTimeline(data);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Generic sine-wave PCM16 at 22,050 Hz, with short attack/release ramps.</summary>
    /// <remarks>Notes apply in supplied order. Later audible writes replace earlier samples; silent tails do not.</remarks>
    public static short[] Synthesize(Timeline timeline)
    {
        ValidateFrameCount(timeline);
        var pcm = new short[timeline.FrameCount];
        foreach (var note in timeline.Notes)
        {
            ValidateNote(timeline, note);
            RenderNote(pcm.AsSpan(note.StartFrame, note.AudibleFrames), note, 0);
        }

        return pcm;
    }

    /// <summary>Retains the original complete-output extent admission before either rendering route.</summary>
    /// <param name="timeline">The caller's timeline with its original public argument identity.</param>
    private static void ValidateFrameCount(Timeline timeline)
    {
        if (timeline.FrameCount is < 1 or > MaxSeconds * SampleRate)
        {
            throw new ArgumentException("OTA timeline exceeds the output limit.", nameof(timeline));
        }
    }

    /// <summary>Retains the original note bounds and field diagnostics without requiring sorted notes.</summary>
    /// <param name="timeline">The complete output extent named in the original diagnostic.</param>
    /// <param name="note">The exact note about to render or pass conversion preflight.</param>
    private static void ValidateNote(Timeline timeline, Note note)
    {
        if (note.StartFrame < 0 || note.FrameCount < 0 || note.StartFrame > timeline.FrameCount - note.FrameCount
            || note.AudibleFrames < 0 || note.AudibleFrames > note.FrameCount
            || note.Pitch is < 0 or > 12 || note.Scale is < 0 or > 3 || note.Volume is < 0 or > 15)
        {
            throw new ArgumentException("Invalid OTA timeline note.", nameof(timeline));
        }
    }

    /// <summary>Renders a borrowed note range with the original phase, ramp and rounding calculation.</summary>
    /// <param name="destination">The audible sample range to overwrite, retained by its caller.</param>
    /// <param name="note">The admitted original note, including its full articulation extent.</param>
    /// <param name="firstNoteFrame">The original note-relative index of the first destination sample.</param>
    private static void RenderNote(Span<short> destination, Note note, int firstNoteFrame)
    {
        var ramp = Math.Min(SampleRate / 500, note.AudibleFrames / 2);
        var phaseStep = 2 * Math.PI * note.FrequencyHz / SampleRate;
        var gain = 12000 * note.Volume / 15.0;
        for (var offset = 0; offset < destination.Length; offset++)
        {
            var i = firstNoteFrame + offset;
            var envelope = ramp == 0 ? 1 : Math.Min(1.0, Math.Min(i, note.AudibleFrames - 1 - i) / (double)ramp);
            destination[offset] = (short)Math.Round(gain * envelope * Math.Sin(i * phaseStep));
        }
    }

    /// <summary>Enumerates a validated parser-produced timeline with one reusable PCM buffer.</summary>
    /// <param name="timeline">Only the ordered, contiguous notes returned by ReadTimeline.</param>
    /// <returns>Borrowed exact PCM blocks, valid until the next enumeration request.</returns>
    /// <remarks>Conversion validates every note before output admission. Arbitrary public note order stays in Synthesize.</remarks>
    private static IEnumerable<ReadOnlyMemory<short>> SynthesizeBlocks(Timeline timeline)
    {
        var buffer = new short[Math.Min(timeline.FrameCount, 32768)];
        var noteIndex = 0;
        for (var start = 0; start < timeline.FrameCount; start += buffer.Length)
        {
            var count = Math.Min(buffer.Length, timeline.FrameCount - start);
            var end = start + count;
            buffer.AsSpan(0, count).Clear();
            while (noteIndex < timeline.Notes.Length)
            {
                var note = timeline.Notes[noteIndex];
                if (note.StartFrame >= end)
                {
                    break;
                }
                var first = Math.Max(start, note.StartFrame);
                var last = Math.Min(end, note.StartFrame + note.AudibleFrames);
                if (first < last)
                {
                    RenderNote(buffer.AsSpan(first - start, last - first), note,
                        first - note.StartFrame);
                }
                if (note.StartFrame + note.FrameCount > end)
                {
                    break;
                }
                noteIndex++;
            }
            yield return buffer.AsMemory(0, count);
        }
    }

    /// <summary>Preflights the complete tone, then writes bounded exact PCM blocks through the existing private stage.</summary>
    public static AudioConvertResult ConvertToWav(byte[] data, string stem, string outputDirectory)
    {
        string? staging = null;
        try
        {
            var timeline = ReadTimeline(data);
            ValidateFrameCount(timeline);
            foreach (var note in timeline.Notes)
            {
                ValidateNote(timeline, note);
            }
            var output = MobileAudioFormatSupport.PrepareOutputPath(stem, outputDirectory);
            staging = Path.Combine(outputDirectory, $".{Guid.NewGuid():N}.wav");
            using (var destination = File.Create(staging))
            {
                WaveExporter.WritePcm16Blocks(destination, SampleRate, 1,
                    SynthesizeBlocks(timeline));
            }
            File.Move(staging, output, true);
            return new AudioConvertResult { Success = true, SamplesWritten = 1, Notice = SynthesisNotice };
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
        finally
        {
            MobileAudioFormatSupport.TryDelete(staging);
        }
    }

    public sealed record Instruction(Op Operation, int Value, int Duration = 0, int Modifier = 0);

    public sealed record Pattern(int Id, int Repeats, Instruction[] Instructions);

    public sealed record Song(string Title, Pattern[] Patterns);

    public sealed record Note(
        int Pitch,
        int Scale,
        int Tempo,
        int Volume,
        int Style,
        int StartFrame,
        int FrameCount,
        int AudibleFrames)
    {
        public double FrequencyHz => Pitch == 0 ? 0 : 440 * Math.Pow(2, Scale + (Pitch - 10) / 12.0);
    }

    public sealed record Timeline(Song Song, Note[] Notes, int FrameCount);

    private ref struct Bits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public bool AtEnd => _position == _data.Length * 8;

        public int Read(int count)
        {
            if (count > _data.Length * 8 - _position)
            {
                throw new InvalidDataException("Truncated OTA tone.");
            }

            var value = 0;
            for (var i = 0; i < count; i++, _position++)
            {
                value = (value << 1) | ((_data[_position / 8] >> (7 - _position % 8)) & 1);
            }

            return value;
        }

        public void Align()
        {
            while ((_position & 7) != 0)
            {
                if (Read(1) != 0)
                {
                    throw new InvalidDataException("Nonzero OTA command padding.");
                }
            }
        }
    }
}
