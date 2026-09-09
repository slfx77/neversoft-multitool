namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Source metric scheduling and exact extended pitch commands, before portable synthesis.</summary>
public sealed class SmafTimeline
{
    public const int MaximumCommands = 200000;

    private SmafTimeline(IReadOnlyList<Command> commands, IReadOnlyList<ReplacedGate> replaced,
        int duration, int maximumPending, int maximumCount, int[] finalCounts)
    {
        Commands = commands;
        ReplacedGates = replaced;
        DurationMilliseconds = duration;
        MaximumPendingOffs = maximumPending;
        MaximumNativeNoteCounter = maximumCount;
        FinalNativeNoteCounters = finalCounts;
    }

    public IReadOnlyList<Command> Commands { get; }
    public IReadOnlyList<ReplacedGate> ReplacedGates { get; }
    public int DurationMilliseconds { get; }
    public int MaximumPendingOffs { get; }
    public int MaximumNativeNoteCounter { get; }
    public int[] FinalNativeNoteCounters { get; }

    public static SmafTimeline Create(SmafFile file, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        token.ThrowIfCancellationRequested();
        if (file.Tracks.Count is < 1 or > 4 || file.Voices.Count is < 1 or > 16 ||
            file.Tracks.Sum(t => (long)t.Events.Count) > SmafFile.MaximumEvents)
        {
            throw Invalid("Invalid source inventory");
        }

        var tracks = file.Tracks.OrderBy(t => t.Number).ToArray();
        var positions = new int[tracks.Length];
        var octave = Enumerable.Repeat(4, 16).ToArray();
        var banks = new int[16];
        var selectedVoices = Enumerable.Repeat(-1, 16).ToArray();
        var low = new int[16];
        var high = new int[16];
        var counters = new int[16];
        var pending = new List<Queued>();
        var offs = new List<Queued>();
        var commands = new List<Command>();
        var replaced = new List<ReplacedGate>();
        long insertion = 0;
        var preparedCount = 0;
        var maximumPending = 0;
        var maximumCount = 0;
        var voiceMap = file.Voices.ToDictionary(v => (v.Bank, v.Program), v => v.Index);

        void Enqueue(List<Queued> queue, Command command, int? trackIndex)
        {
            token.ThrowIfCancellationRequested();
            if (++preparedCount > MaximumCommands || command.Milliseconds is < 0 or > SmafFile.MaximumMilliseconds)
            {
                throw Invalid("Prepared commands exceed their count or time budget");
            }

            queue.Add(new Queued(command, insertion++, trackIndex));
            queue.Sort((a, b) => a.Command.Milliseconds != b.Command.Milliseconds
                ? a.Command.Milliseconds.CompareTo(b.Command.Milliseconds)
                : a.Insertion.CompareTo(b.Insertion));
            if (offs.Count > 64)
            {
                throw Invalid("Pending gates exceed their bounded inventory");
            }

            maximumPending = Math.Max(maximumPending, offs.Count);
        }

        void Prepare(int index)
        {
            token.ThrowIfCancellationRequested();
            var track = tracks[index];
            var position = positions[index];
            if (position >= track.Events.Count)
            {
                return;
            }

            var source = track.Events[position];
            positions[index]++;
            if (source.Kind == "end")
            {
                return;
            }

            var channel = source.Channel < 0 ? -1 : source.Channel + (track.Number - 1) * 4;
            if (channel is < -1 or > 15)
            {
                throw Invalid("Invalid source channel");
            }

            var command = new Command(-1, track.Number, [source.Order], [source.Offset], source.Milliseconds,
                source.Kind, channel, source.Value, 0, -1, 0);
            switch (source.Kind)
            {
                case "bank": banks[channel] = source.Value; break;
                case "program":
                    if (!voiceMap.TryGetValue((banks[channel], source.Value), out var voice))
                    {
                        throw Invalid("Program change does not resolve to an authored voice");
                    }

                    selectedVoices[channel] = voice;
                    command = command with { VoiceIndex = voice };
                    break;
                case "octave_shift":
                    if (source.Value <= 4)
                    {
                        octave[channel] = source.Value + 4;
                    }
                    else if (source.Value is >= 129 and <= 132)
                    {
                        octave[channel] = 132 - source.Value;
                    }
                    else
                    {
                        throw Invalid("Invalid octave shift");
                    }

                    break;
                case "expression_short":
                    command = command with
                    {
                        Kind = "expression",
                        Value = source.Value == 1 ? 0 : source.Value * 8 + 15
                    }; break;
                case "modulation_short":
                case "modulation":
                    var value = source.Value;
                    if (source.Kind == "modulation_short")
                    {
                        value = value <= 11
                            ? (value - 1) * 8
                            : value switch
                            {
                                12 => 96,
                                13 => 112,
                                14 => 127,
                                _ => throw Invalid("Invalid shortened modulation")
                            };
                    }

                    var depth = value switch
                    {
                        0 => 0,
                        <= 16 => 1,
                        <= 48 => 2,
                        <= 80 => 3,
                        _ => 4
                    };
                    command = command with { Kind = "modulation", Value = depth };
                    break;
                case "note":
                    if (selectedVoices[channel] < 0)
                    {
                        throw Invalid("Note precedes its authored voice binding");
                    }

                    var key = ((source.Octave + octave[channel]) * 12 + source.Note) & 255;
                    key = key switch
                    {
                        < 12 => 0,
                        > 139 => 127,
                        _ => key - 12
                    };
                    command = command with
                    {
                        Kind = "note_on",
                        Value = 127,
                        Key = (uint)key,
                        VoiceIndex = selectedVoices[channel],
                        GateMilliseconds = source.Gate * 4
                    };
                    var old = offs.FirstOrDefault(row =>
                        row.Command.Channel == channel && row.Command.Milliseconds > source.Milliseconds);
                    if (old != null)
                    {
                        offs.Remove(old);
                        replaced.Add(new ReplacedGate(old.Command.Track, old.Command.SourceOrders,
                            old.Command.Milliseconds, track.Number, source.Order));
                    }

                    // The initial supported complete-score profile has no gates past EOF.
                    if (source.Milliseconds + command.GateMilliseconds > file.DurationMilliseconds)
                    {
                        throw Invalid("Authored note gate exceeds the complete score timeline");
                    }

                    Enqueue(offs, command with
                    {
                        Kind = "note_off",
                        Value = 0,
                        Milliseconds = source.Milliseconds + command.GateMilliseconds
                    }, null);
                    break;
                case "exclusive":
                    var payload =
                        Convert.FromHexString(source.ExclusiveHex ?? throw Invalid("Missing timed-exclusive bytes"));
                    var fields = Extended(payload);
                    channel = fields.Channel;
                    if (channel / 4 != track.Number - 1)
                    {
                        throw Invalid("Cross-track direct control is outside the verified profile");
                    }

                    (fields.Register == 11 ? low : high)[channel] = fields.Value;
                    var nextPosition = positions[index];
                    if (nextPosition < track.Events.Count)
                    {
                        var next = track.Events[nextPosition];
                        var stop = track.Events[^1].Offset;
                        if (stop - next.Offset > 10 && next is { Kind: "exclusive", Delta: 0 })
                        {
                            var nextFields = Extended(Convert.FromHexString(next.ExclusiveHex!));
                            if (nextFields.Channel == channel && nextFields.Register != fields.Register)
                            {
                                if (next.SourceHex.Length != 20 ||
                                    !next.SourceHex.StartsWith("00fff006", StringComparison.Ordinal))
                                {
                                    throw Invalid("Invalid paired exclusive framing");
                                }

                                (nextFields.Register == 11 ? low : high)[channel] = nextFields.Value;
                                positions[index]++;
                                command = command with
                                {
                                    SourceOrders = [source.Order, next.Order],
                                    SourceOffsets = [source.Offset, next.Offset]
                                };
                            }
                        }
                    }

                    if (selectedVoices[channel] < 0)
                    {
                        throw Invalid("Direct note precedes its authored voice binding");
                    }

                    var on = (high[channel] & 32) != 0;
                    command = command with
                    {
                        Channel = channel,
                        Key = 0x80000000u | (uint)(((high[channel] & 31) << 8) | low[channel]),
                        VoiceIndex = selectedVoices[channel],
                        Value = on ? 127 : 0,
                        Kind = on ? "direct_on" : "direct_off_queued"
                    };
                    if (!on)
                    {
                        Enqueue(offs, command with { Kind = "direct_off" }, null);
                    }

                    break;
                case "volume":
                case "pan":
                case "expression":
                case "nop": break;
                default: throw Invalid("Unsupported source event");
            }

            Enqueue(pending, command, index);
        }

        for (var i = 0; i < tracks.Length; i++)
        {
            Prepare(i);
        }

        while (pending.Count != 0 || offs.Count != 0)
        {
            token.ThrowIfCancellationRequested();
            var queue = offs.Count != 0 &&
                        (pending.Count == 0 || offs[0].Command.Milliseconds <= pending[0].Command.Milliseconds)
                ? offs
                : pending;
            var queued = queue[0];
            queue.RemoveAt(0);
            var command = queued.Command;
            var channel = command.Channel;
            if (command.Kind is "note_on" or "direct_on")
            {
                counters[channel] = (counters[channel] + 1) & 255;
                maximumCount = Math.Max(maximumCount, counters[channel]);
                command = command with { Retrigger = counters[channel] == 1 };
            }
            else if (command.Kind is "note_off" or "direct_off")
            {
                counters[channel] = 0;
            }

            commands.Add(command with { Order = commands.Count, NoteCounter = channel >= 0 ? counters[channel] : 0 });
            if (queued.TrackIndex is { } next)
            {
                Prepare(next);
            }
        }

        return new SmafTimeline(commands, replaced, file.DurationMilliseconds, maximumPending, maximumCount, counters);
    }

    private static (int Channel, int Register, int Value) Extended(byte[] data)
    {
        if (data.Length != 6 || data[0] != 0x43 || data[1] != 3 || data[2] != 0x90 || data[5] != 247 ||
            data[3] >> 4 is not (11 or 12) || (data[3] >> 4 == 12 && data[4] > 63))
        {
            throw Invalid("Invalid extended pitch command");
        }

        return (data[3] & 15, data[3] >> 4, data[4]);
    }

    private static InvalidDataException Invalid(string message)
    {
        return SmafFile.Invalid(message);
    }

    public sealed record Command(
        int Order,
        int Track,
        int[] SourceOrders,
        int[] SourceOffsets,
        int Milliseconds,
        string Kind,
        int Channel,
        int Value,
        uint Key,
        int VoiceIndex,
        int GateMilliseconds,
        bool? Retrigger = null,
        int NoteCounter = 0);

    public sealed record ReplacedGate(
        int OldTrack,
        int[] OldSourceOrders,
        int OldOffMilliseconds,
        int ReplacementTrack,
        int ReplacementSourceOrder);

    private sealed record Queued(Command Command, long Insertion, int? TrackIndex);
}
