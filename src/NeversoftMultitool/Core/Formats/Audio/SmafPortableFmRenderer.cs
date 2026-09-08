using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>An explicit fixed-point portable FM audition; not an MA-series chip emulator.</summary>
public static class SmafPortableFmRenderer
{
    public const int SampleRate = 48000;
    public const string Model = "PortableSmafFm1";
    public const string ExpectedTableSha256 = "7b45e7970e1a347a48819046e18f3dd070f515901f94724fd6cdaf5c237cf18e";

    public const string Notice =
        "Synthesized portable FM audition using the authored SMAF voices and controls; handset timbre is not reproduced.";

    public const string Policy =
        "PortableSmafFm1: 48 kHz stereo PCM16, two operators in serial algorithm0, basic octave1. " +
        "4096-step sine-derived waveform lookup and Q32 phase; extended pitch preserves the source MA-2 to MA-3 integer compatibility conversion without semitone rounding. " +
        "Integer envelopes use the published model durations, TL in 0.75 dB units, SL in 3 dB units, and declared octave scaling. " +
        "Voice LFO rates are 2/4/6/8 Hz; vibrato depths are 2/4/8/16 cents, amplitude depths 1/2/4/8 dB. " +
        "Native channel modulation depths 0..4 add 0/4/8/16/24 cents. Pitch updates preserve phase/envelope. " +
        "Channel volume/expression and linear stereo pan retain their source values; sixteen-voice mix uses fixed 1/16 headroom. " +
        "Initial channel values match the source defaults: volume 100, expression 127, pan 64 and modulation 0. " +
        "At authored EOF any still-held voice releases; existing releases continue to zero. Release exceeding 120 seconds or work bounds fails, without tail truncation. " +
        "Curves, waveform quantization and mix are this portable model, not chip-exact behavior.";

    private const long EnvelopeOne = 1L << 30;
    private const long GainOne = 1L << 20;
    private const long RatioOne = 1L << 24;

    // Model constants: samples at48kHz before key-rate scaling, not hardware tables.
    private static readonly int[] AttackSamples =
        [16384, 11585, 8192, 5793, 4096, 2896, 2048, 1448, 1024, 724, 512, 362, 256, 181, 128, 91];

    private static readonly int[] DecaySamples =
        [0, 131072, 92682, 65536, 46341, 32768, 23170, 16384, 11585, 8192, 5793, 4096, 2896, 2048, 1448, 1024];

    private static readonly int[] ReleaseSamples =
        [262144, 185364, 131072, 92682, 65536, 46341, 32768, 23170, 16384, 11585, 8192, 5793, 4096, 2896, 2048, 1448];

    private static readonly short[][] Waves = CreateWaves();

    private static readonly int[] Attenuation =
        Enumerable.Range(0, 512).Select(i => (int)Round(GainOne * Math.Pow(10, -i / 80.0))).ToArray();

    private static readonly int[] PitchRatios =
        Enumerable.Range(-64, 129).Select(i => (int)Round(RatioOne * Math.Pow(2, i / 1200.0))).ToArray();

    private static readonly uint[] NoteSteps = Enumerable.Range(0, 128)
        .Select(i => (uint)Round(440 * Math.Pow(2, (i - 69) / 12.0) * 4294967296 / SampleRate)).ToArray();

    public static IReadOnlyList<int> AttackDurations { get; } = Array.AsReadOnly(AttackSamples);
    public static IReadOnlyList<int> DecayDurations { get; } = Array.AsReadOnly(DecaySamples);
    public static IReadOnlyList<int> ReleaseDurations { get; } = Array.AsReadOnly(ReleaseSamples);
    public static string TableSha256 { get; } = HashTables();

    public static Result Render(SmafFile file, Stream output, Limits? limits = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(output);
        token.ThrowIfCancellationRequested();
        if (TableSha256 != ExpectedTableSha256)
        {
            throw new NotSupportedException("This runtime does not reproduce the declared portable FM lookup tables.");
        }

        limits ??= new Limits();
        if (limits.MaximumOperatorSteps is < 1 or > 256000000 ||
            limits.MaximumReleaseFrames is < 0 or > SampleRate * 120 ||
            limits.MaximumOutputFrames is < 1 or > (long)SampleRate * 720)
        {
            throw Invalid("Only lower rendering limits may be requested");
        }

        if (!output.CanWrite)
        {
            throw new ArgumentException("PCM destination must be writable.", nameof(output));
        }

        var timeline = Validate(file, token);
        var sourceFrames = (long)timeline.DurationMilliseconds * 48;
        if (sourceFrames > limits.MaximumOutputFrames)
        {
            throw Invalid("Source timeline exceeds the output budget");
        }

        var channels = Enumerable.Range(0, 16).Select(_ => new Channel()).ToArray();
        var voices = new Voice?[16];
        var buffer = new byte[4096 * 4];
        var used = 0;
        long frames = 0, steps = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        void Flush()
        {
            if (used == 0)
            {
                return;
            }

            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer.AsSpan(0, used));
            output.Write(buffer, 0, used);
            used = 0;
        }

        void Frame()
        {
            if ((frames & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            if (frames >= limits.MaximumOutputFrames)
            {
                throw Invalid("PCM frame budget exceeded");
            }

            long left = 0, right = 0;
            for (var ch = 0; ch < voices.Length; ch++)
            {
                if (voices[ch] is not { Active: true } voice)
                {
                    continue;
                }

                if (steps > limits.MaximumOperatorSteps - 2)
                {
                    throw Invalid("Operator work budget exceeded");
                }

                steps += 2;
                var sample = voice.Tick(channels[ch].Modulation);
                var scaled = (long)sample * channels[ch].Volume * channels[ch].Expression / (127 * 127);
                left += scaled * (127 - channels[ch].Pan) / 127;
                right += scaled * channels[ch].Pan / 127;
            }

            // Sixteen bounded voices make this division fit PCM16 without limiting.
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(used, 2), checked((short)(left / 16)));
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(used + 2, 2), checked((short)(right / 16)));
            used += 4;
            frames++;
            if (used == buffer.Length)
            {
                Flush();
            }
        }

        foreach (var command in timeline.Commands)
        {
            token.ThrowIfCancellationRequested();
            var target = (long)command.Milliseconds * 48;
            while (frames < target)
            {
                Frame();
            }

            var ch = command.Channel;
            switch (command.Kind)
            {
                case "volume": channels[ch].Volume = command.Value; break;
                case "expression": channels[ch].Expression = command.Value; break;
                case "pan": channels[ch].Pan = command.Value; break;
                case "modulation": channels[ch].Modulation = command.Value; break;
                case "note_on":
                case "direct_on":
                    var pitch = Step(command.Key);
                    if (command.Retrigger == true)
                    {
                        voices[ch] = new Voice(file.Voices[command.VoiceIndex], pitch);
                    }
                    else if (voices[ch] != null)
                    {
                        voices[ch]!.SetPitch(pitch);
                    }
                    else
                    {
                        throw Invalid("Continuous command has no initialized voice");
                    }

                    break;
                case "note_off": voices[ch]?.KeyOff(); break;
                case "direct_off":
                    voices[ch]?.KeyOff();
                    voices[ch]?.SetPitch(Step(command.Key));
                    break;
                case "bank":
                case "program":
                case "octave_shift":
                case "direct_off_queued":
                case "nop": break;
                default: throw Invalid("Unknown scheduled command");
            }
        }

        while (frames < sourceFrames)
        {
            Frame();
        }

        foreach (var voice in voices)
        {
            voice?.KeyOff();
        }

        while (voices.Any(v => v is { Active: true }))
        {
            if (frames - sourceFrames >= limits.MaximumReleaseFrames)
            {
                throw Invalid("Instrument release exceeds the requested bound");
            }

            Frame();
        }

        Flush();
        return new Result(Model, SampleRate, 2, frames, timeline.DurationMilliseconds, frames - sourceFrames, steps,
            Convert.ToHexStringLower(hash.GetHashAndReset()), TableSha256, timeline,
            timeline.Commands.Where(c => c.Kind is "direct_on" or "direct_off")
                .Select(c => ConvertPitch(c.Key, c.Order)).ToArray());
    }

    /// <summary>Checks supported voices and the complete performance without synthesizing audio.</summary>
    public static SmafTimeline Validate(SmafFile file, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        token.ThrowIfCancellationRequested();
        ValidateVoices(file);
        return SmafTimeline.Create(file, token);
    }

    private static void ValidateVoices(SmafFile file)
    {
        if (file.Voices.Count is < 1 or > 16)
        {
            throw Invalid("Invalid authored voice count");
        }

        for (var i = 0; i < file.Voices.Count; i++)
        {
            var voice = file.Voices[i];
            if (voice.Index != i || voice.Algorithm != 0 || voice.BasicOctave != 1 || voice.RawOctave != 1 ||
                voice.Operators.Count != 2 ||
                voice.Feedback is < 0 or > 7 || voice.Lfo is < 0 or > 3)
            {
                throw Invalid("Portable model supports serial two-operator voices with basic octave1");
            }

            foreach (var op in voice.Operators)
            {
                if (op.Multiplier is < 0 or > 15 || op.Waveform is < 0 or > 7 || op.TotalLevel is < 0 or > 63 ||
                    op.KeyScaleLevel is < 0 or > 3 || op.KeyScaleRate is < 0 or > 1 || op.Vibrato is < 0 or > 1 ||
                    op.EnvelopeType is < 0 or > 1 || op.Sustain is < 0 or > 1 || op.AmplitudeModulation is < 0 or > 1 ||
                    op.AttackRate is < 0 or > 15 || op.DecayRate is < 0 or > 15 || op.ReleaseRate is < 0 or > 15 ||
                    op.SustainLevel is < 0 or > 15 || op.VibratoDepth is < 0 or > 3 || op.AmplitudeDepth is < 0 or > 3)
                {
                    throw Invalid("Invalid authored operator parameter");
                }
            }
        }
    }

    private static uint Step(uint key)
    {
        if ((key & 0x80000000u) == 0)
        {
            if (key > 127)
            {
                throw Invalid("Invalid note pitch");
            }

            return NoteSteps[key];
        }

        return ConvertPitch(key, -1).ModelPhaseStep;
    }

    private static ExtendedPitch ConvertPitch(uint key, int order)
    {
        if ((key & 0x80000000u) == 0 || (key & 0x7fffe000u) != 0)
        {
            throw Invalid("Invalid packed extended pitch");
        }

        var originalFnum = (int)(key & 1023);
        var originalBlock = (int)(key >> 10) & 7;
        // Source GetFmBlockFnumMa2, with no user transposition: preserve its
        // integer 49.7kHz->48kHz scaling and normalization, including truncation.
        var fnum = (originalFnum * 0x10911) >> 16;
        var block = originalBlock;
        while (fnum > 1023)
        {
            fnum >>= 1;
            if (block < 7)
            {
                block++;
            }
        }

        var register = ((fnum << 3) & 0x1c00) | (block << 7) | (fnum & 127);
        // At48kHz, the declared normalized-octave Q32 phase needs only this shift.
        var step = (uint)(fnum * (1 << block) * 4096);
        return new ExtendedPitch(order, key, originalBlock, originalFnum, block, fnum, register, step);
    }

    private static short[][] CreateWaves()
    {
        var waves = Enumerable.Range(0, 8).Select(_ => new short[4096]).ToArray();
        for (var i = 0; i < 4096; i++)
        {
            waves[0][i] = (short)Round(32767 * Math.Sin(2 * Math.PI * i / 4096));
        }

        for (var i = 0; i < 4096; i++)
        {
            var sine = waves[0][i];
            var doubled = waves[0][i * 2 % 4096];
            waves[1][i] = Math.Max((short)0, sine);
            waves[2][i] = Math.Abs(sine);
            waves[3][i] = i % 2048 < 1024 ? Math.Abs(sine) : (short)0;
            waves[4][i] = i < 2048 ? doubled : (short)0;
            waves[5][i] = i < 2048 ? Math.Abs(doubled) : (short)0;
            waves[6][i] = i < 2048 ? (short)32767 : (short)-32767;
            waves[7][i] = (short)((i < 2048 ? 1 : -1) * Round(32767 * Math.Pow(2, -8.0 * (i % 2048) / 2048)));
        }

        return waves;
    }

    private static string HashTables()
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        foreach (var row in Waves)
        {
            foreach (var value in row)
            {
                writer.Write(value);
            }
        }

        foreach (var row in new[] { Attenuation, PitchRatios, AttackSamples, DecaySamples, ReleaseSamples })
        {
            foreach (var value in row)
            {
                writer.Write(value);
            }
        }

        foreach (var value in NoteSteps)
        {
            writer.Write(value);
        }

        return Convert.ToHexStringLower(SHA256.HashData(data.GetBuffer().AsSpan(0, checked((int)data.Length))));
    }

    private static long Round(double value)
    {
        return Math.Sign(value) * (long)Math.Floor(Math.Abs(value) + 0.5);
    }

    private static InvalidDataException Invalid(string message)
    {
        return SmafFile.Invalid(message);
    }

    public sealed record Limits(
        long MaximumOperatorSteps = 256000000,
        int MaximumReleaseFrames = SampleRate * 120,
        long MaximumOutputFrames = (long)SampleRate * 720);

    public sealed record ExtendedPitch(
        int CommandOrder,
        uint OriginalPackedKey,
        int OriginalBlock,
        int OriginalFnum,
        int Ma3Block,
        int Ma3Fnum,
        int Ma3RegisterPitch,
        uint ModelPhaseStep);

    public sealed record Result(
        string Model,
        int Rate,
        int Channels,
        long Frames,
        int SourceMilliseconds,
        long ReleaseFrames,
        long OperatorSteps,
        string PcmSha256,
        string TableSha256,
        SmafTimeline Timeline,
        IReadOnlyList<ExtendedPitch> ExtendedPitches);

    private sealed class Channel
    {
        public int Volume = 100, Expression = 127, Pan = 64, Modulation;
    }

    private sealed class Voice
    {
        private readonly int feedback;
        private readonly uint lfoStep;
        private readonly Operator modulator, carrier;
        private uint lfoPhase;
        private int previous, prior;

        public Voice(SmafFile.Voice patch, uint pitch)
        {
            feedback = patch.Feedback;
            lfoStep = (uint)(((long)(patch.Lfo + 1) * 2 * 4294967296 + SampleRate / 2) / SampleRate);
            modulator = new Operator(patch.Operators[0], pitch);
            carrier = new Operator(patch.Operators[1], pitch);
        }

        public bool Active => carrier.Active;

        public void SetPitch(uint pitch)
        {
            modulator.SetPitch(pitch);
            carrier.SetPitch(pitch);
        }

        public void KeyOff()
        {
            modulator.KeyOff();
            carrier.KeyOff();
        }

        public int Tick(int modulation)
        {
            lfoPhase = unchecked(lfoPhase + lfoStep);
            var lfo = Waves[0][lfoPhase >> 20];
            var feedbackPhase = ((long)previous + prior) * feedback * 4294967296 / (2L * 32767 * 16);
            var mod = modulator.Tick(feedbackPhase, lfo, modulation);
            prior = previous;
            previous = mod;
            return carrier.Tick(mod * 2147483648 / 32767, lfo, modulation);
        }
    }

    private sealed class Operator
    {
        private readonly SmafFile.Operator patch;
        private long attackStep, decayStep, sustainStep, releaseStep, sustainLevel;
        private int gain;
        private long level;
        private uint phase, pitch;
        private int stage; // attack0, decay1, sustain2, release3, idle4

        public Operator(SmafFile.Operator parameters, uint step)
        {
            patch = parameters;
            SetPitch(step);
        }

        public bool Active => stage != 4;

        public void KeyOff()
        {
            if (stage != 4)
            {
                stage = 3;
            }
        }

        public void SetPitch(uint step)
        {
            pitch = step;
            long scaled = step;
            var octave = 0;
            while (scaled >= (long)NoteSteps[60] * 2 && octave < 8)
            {
                scaled /= 2;
                octave++;
            }

            while (scaled < NoteSteps[60] && octave > -8)
            {
                scaled *= 2;
                octave--;
            }

            var rateShift = patch.KeyScaleRate == 0 ? 0 : Math.Clamp(octave / 2, -2, 2);

            static long Rate(int duration, int shift)
            {
                return duration == 0
                    ? 0
                    : (EnvelopeOne + (shift >= 0 ? Math.Max(1, duration >> shift) : duration << -shift) - 1) /
                      (shift >= 0 ? Math.Max(1, duration >> shift) : duration << -shift);
            }

            attackStep = Rate(AttackSamples[patch.AttackRate], rateShift);
            decayStep = Rate(DecaySamples[patch.DecayRate], rateShift);
            sustainStep = patch.EnvelopeType != 0 || patch.ReleaseRate == 0
                ? 0
                : Rate(ReleaseSamples[patch.ReleaseRate], rateShift);
            releaseStep = Rate(ReleaseSamples[patch.Sustain != 0 ? 4 : patch.ReleaseRate], rateShift);
            sustainLevel = EnvelopeOne * Attenuation[patch.SustainLevel * 12] / GainOne;
            var scale = patch.KeyScaleLevel switch { 0 => 0, 1 => 6, 2 => 12, _ => 24 };
            gain = Attenuation[Math.Min(511, patch.TotalLevel * 3 + Math.Max(0, octave) * scale)];
        }

        public int Tick(long modulationPhase, int lfo, int modulation)
        {
            if (stage == 0)
            {
                level = Math.Min(EnvelopeOne, level + attackStep);
                if (level == EnvelopeOne)
                {
                    stage = 1;
                }
            }
            else if (stage == 1 && decayStep != 0)
            {
                level = Math.Max(sustainLevel, level - decayStep);
                if (level == sustainLevel)
                {
                    stage = 2;
                }
            }
            else if (stage == 2)
            {
                level = Math.Max(0, level - sustainStep);
                if (level == 0)
                {
                    stage = 4;
                }
            }
            else if (stage == 3)
            {
                level = Math.Max(0, level - releaseStep);
                if (level == 0)
                {
                    stage = 4;
                }
            }

            var channelDepth = modulation switch
            {
                0 => 0, 1 => 4, 2 => 8, 3 => 16, 4 => 24, _ => throw Invalid("Invalid channel modulation")
            };
            var voiceDepth = patch.Vibrato == 0 ? 0 : 2 << patch.VibratoDepth;
            var cents = lfo * (channelDepth + voiceDepth) / 32767;
            var step = pitch * PitchRatios[cents + 64] / RatioOne;
            step = patch.Multiplier == 0 ? step / 2 : step * patch.Multiplier;
            phase = unchecked(phase + (uint)step);
            var wave = Waves[patch.Waveform][unchecked(phase + (uint)modulationPhase) >> 20];
            var value = wave * level / EnvelopeOne * gain / GainOne;
            if (patch.AmplitudeModulation != 0)
            {
                var attenuation = (lfo + 32767) * (4 << patch.AmplitudeDepth) / 65534;
                value = value * Attenuation[attenuation] / GainOne;
            }

            return (int)value;
        }
    }
}
