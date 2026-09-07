namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Source-bound millisecond key tables and numbered seven-part skater bindings.</summary>
public sealed class ThawAnimationFile
{
    public IReadOnlyList<ThawAnimationTable> Tables { get; }
    public IReadOnlyList<ThawAnimationAction> Actions { get; }
    public IReadOnlyList<ThawSkaterSequence> SkaterSequences { get; }
    public IReadOnlyList<ThawSkaterPart> SkaterParts { get; }
    public IReadOnlyList<int> SkaterCreationOrder { get; } = new[] { 0, 1, 2, 3, 5, 4, 6 };
    public ThawGraphNodeBinding SkaterRoot { get; }
    public ThawSceneRectangle SkaterViewport { get; }
    internal ThawSpriteFile Sprites { get; }
    internal ThawAssetGraph Graph { get; }

    private ThawAnimationFile(ThawAssetGraph graph, ThawSpriteFile sprites, IReadOnlyList<ThawAnimationTable> tables,
        IReadOnlyList<ThawAnimationAction> actions, IReadOnlyList<ThawSkaterSequence> sequences,
        IReadOnlyList<ThawSkaterPart> parts, ThawGraphNodeBinding root, ThawSceneRectangle viewport)
    {
        Graph = graph; Sprites = sprites; Tables = tables; Actions = actions; SkaterSequences = sequences;
        SkaterParts = parts; SkaterRoot = root; SkaterViewport = viewport;
    }

    public static ThawAnimationFile Parse(ThawGraphBundleFile bundle, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(bundle); token.ThrowIfCancellationRequested();
        var graph = new ThawAssetGraph(bundle.Graphs);
        var sprites = ThawSpriteFile.Parse(bundle, token);
        var skater = bundle.Graphs[18];
        if (skater.Roots.Count != 48) throw Invalid("Skater member requires its exact 48 source-bound roots");
        var tables = new Dictionary<ThawGraphNodeBinding, ThawAnimationTable>();
        var actions = new List<ThawAnimationAction>();
        var sequences = new List<ThawSkaterSequence>();
        long keys = 0, values = 0;
        for (var index = 0; index < 32; index++)
        {
            var binding = Root(16 + index); var table = ReadTable(binding);
            if (table.TrackCount != 7 || table.Components != 1) throw Invalid("Skater tables require seven scalar tracks");
            sequences.Add(new(index, binding));
        }
        for (var member = 0; member < bundle.Graphs.Count; member++)
        {
            foreach (var node in bundle.Graphs[member].Nodes)
            {
                token.ThrowIfCancellationRequested();
                if (node.Type != 20) continue;
                if (actions.Count >= 10_000) throw Invalid("Action count exceeds its aggregate bound");
                var binding = new ThawGraphNodeBinding(member, node.Index);
                var tableBinding = graph.Reference(binding, "a.h") ?? throw Invalid("Animation action has no key table");
                var table = ReadTable(tableBinding);
                var track = graph.Value(binding, "a.e");
                if ((uint)track >= table.TrackCount) throw Invalid("Animation action track is outside its table");
                var target = graph.Reference(binding, "e.b");
                actions.Add(new(binding, target, target == null ? null : graph.Node(target).Type,
                    graph.Value(binding, "e.f"), graph.Value(binding, "e.enabled"), track, tableBinding));
            }
        }
        int[] bankRoots = [2, 4, 6, 5, 3, 6, 7];
        var parts = new List<ThawSkaterPart>();
        for (var part = 0; part < 7; part++)
        {
            var bankBinding = Root(bankRoots[part]); var actionBinding = Root(9 + part);
            var bank = sprites.Banks.FirstOrDefault(item => item.Binding == bankBinding)
                ?? throw Invalid("Skater part root does not bind a decoded sprite bank");
            var action = actions.FirstOrDefault(item => item.Binding == actionBinding)
                ?? throw Invalid("Skater part root does not bind an animation action");
            if (action.PropertyId != 7 || action.Target != null || bank.Frames.Count == 0 || action.TrackIndex is < 0 or >= 7)
                throw Invalid("Skater runtime binding differs from the source constructor");
            parts.Add(new(part, bankBinding, bank.Table, bank.Image, actionBinding, action.TrackIndex, bank.Frames.Count / 2));
        }
        var root = Root(0);
        if (graph.Node(root).Type != 4) throw Invalid("Skater root is not its authored container");
        var viewport = new ThawSceneRectangle(graph.Value(root, "m.ab"), graph.Value(root, "m.bI"), graph.Value(root, "m.bB"), graph.Value(root, "m.aQ"));
        if (viewport.Width is <= 0 or > short.MaxValue || viewport.Height is <= 0 or > short.MaxValue ||
            (long)viewport.Width * viewport.Height > 16 * 1024 * 1024)
            throw Invalid("Skater viewport exceeds its allocation bound");
        return new(graph, sprites, tables.Values.ToArray(), actions, sequences, parts, root, viewport);

        ThawGraphNodeBinding Root(int index) => new(skater.RootMemberIndices[index] ?? 18,
            skater.Roots[index] ?? throw Invalid("Skater source root is null"));
        ThawAnimationTable ReadTable(ThawGraphNodeBinding binding)
        {
            token.ThrowIfCancellationRequested();
            if (tables.TryGetValue(binding, out var existing)) return existing;
            if (tables.Count >= 1000) throw Invalid("Key table count exceeds its aggregate bound");
            var node = graph.Node(binding);
            if (node.Type != 21 || node.IntegerValues == null) throw Invalid("Animation table requires a type-21 short array");
            // Lower remaining limits are checked before decoded channel arrays
            // are allocated; repeated references are counted only once.
            var parsed = ThawAnimationTable.Parse(binding, node.IntegerValues,
                checked(40_000 - (int)keys), checked(100_000 - (int)values), token);
            keys += parsed.KeyMilliseconds.Count;
            values += (long)parsed.KeyMilliseconds.Count * parsed.TrackCount * parsed.Components;
            tables.Add(binding, parsed); return parsed;
        }
    }

    public ThawAnimationTable Table(ThawGraphNodeBinding binding) => Tables.FirstOrDefault(item => item.Binding == binding)
        ?? throw Invalid("Unknown animation table binding");

    private static InvalidDataException Invalid(string message) => new("THAW animation: " + message + ".");
}

public sealed class ThawAnimationTable
{
    public ThawGraphNodeBinding Binding { get; }
    public int TrackCount { get; }
    public int Components { get; }
    public int StorageBytes { get; }
    public int FractionalBits { get; }
    public int Interpolation { get; }
    public int PeriodMilliseconds { get; }
    public IReadOnlyList<int> KeyMilliseconds { get; }
    public IReadOnlyList<ThawAnimationChannel> Channels { get; }
    public int? UnusedPackedTailByte { get; }

    private ThawAnimationTable(ThawGraphNodeBinding binding, int tracks, int components, int storage,
        int fraction, int interpolation, int period, IReadOnlyList<int> times,
        IReadOnlyList<ThawAnimationChannel> channels, int? tail)
    {
        Binding = binding; TrackCount = tracks; Components = components; StorageBytes = storage;
        FractionalBits = fraction; Interpolation = interpolation; PeriodMilliseconds = period;
        KeyMilliseconds = times; Channels = channels; UnusedPackedTailByte = tail;
    }

    internal static ThawAnimationTable Parse(ThawGraphNodeBinding binding, IReadOnlyList<int> source,
        int maximumKeys = 40_000, int maximumValues = 100_000, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source); token.ThrowIfCancellationRequested();
        if (maximumKeys is < 0 or > 40_000 || maximumValues is < 0 or > 100_000)
            throw new ArgumentOutOfRangeException(nameof(maximumKeys));
        if (source.Count < 7) throw Invalid("Truncated key table header");
        var keyCount = source[0]; var tracks = source[1]; var components = source[2]; var storage = source[3];
        var fraction = source[4]; var interpolation = source[5]; var period = source[6];
        if (keyCount <= 0 || tracks <= 0 || components is < 1 or > 4 || storage is not (1 or 2) || fraction is < 0 or > 16 || period < 0)
            throw Invalid("Invalid key table dimensions, storage, fixed-point precision or period");
        if (interpolation is not (0 or 1)) throw new NotSupportedException("THAW animation interpolation selector is not verified.");
        var elements = (long)keyCount * tracks * components;
        var bytes = elements * storage;
        if (keyCount > maximumKeys || elements > maximumValues) throw Invalid("Key table exceeds the remaining aggregate key/value budget");
        if (source.Count != 7L + keyCount + (bytes + 1) / 2) throw Invalid("Key table does not close at its exact packed boundary");
        if (source.Any(value => value is < short.MinValue or > short.MaxValue)) throw Invalid("Key table contains a value outside signed-short storage");
        var times = source.Skip(7).Take(keyCount).ToArray();
        if (times[0] < 0 || times.Zip(times.Skip(1), (first, second) => first >= second).Any(value => value) ||
            period != 0 && period <= times[^1]) throw Invalid("Key times are not strictly ordered inside their optional period");
        var channels = new List<ThawAnimationChannel>();
        for (var track = 0; track < tracks; track++)
        {
            var frames = new List<IReadOnlyList<int>>();
            for (var key = 0; key < keyCount; key++)
            {
                token.ThrowIfCancellationRequested();
                var values = new int[components];
                for (var component = 0; component < components; component++)
                {
                    var position = (track * keyCount + key) * components + component;
                    values[component] = storage == 2 ? source[7 + keyCount + position] :
                        unchecked((sbyte)(source[7 + keyCount + (position >> 1)] >> (((~position) & 1) << 3)));
                }
                frames.Add(values);
            }
            channels.Add(new(track, frames));
        }
        return new(binding, tracks, components, storage, fraction, interpolation, period, times, channels,
            bytes % 2 != 0 ? source[^1] & 255 : null);
    }

    public ThawAnimationSample Sample(int trackIndex, int milliseconds, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if ((uint)trackIndex >= TrackCount) throw new ArgumentOutOfRangeException(nameof(trackIndex));
        var time = milliseconds;
        if (PeriodMilliseconds != 0)
        {
            time %= PeriodMilliseconds;
            if (time < 0) time += PeriodMilliseconds;
        }
        // Equivalent to the native search for the last key <= time, including
        // its before-first-key sentinel and period-wrap selection.
        var low = 0; var high = KeyMilliseconds.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (KeyMilliseconds[middle] <= time) low = middle + 1; else high = middle;
        }
        var selected = low - 1;
        if (selected < 0 && PeriodMilliseconds != 0) selected = KeyMilliseconds.Count - 1;
        var first = Bound(selected); var next = Bound(selected + 1);
        var values = Channels[trackIndex].KeyValues[first].ToArray();
        var effectiveTime = time; var firstTime = KeyMilliseconds[first]; var nextTime = KeyMilliseconds[next];
        if (Interpolation == 1)
        {
            if (first > next)
            {
                if (effectiveTime < nextTime) effectiveTime += PeriodMilliseconds;
                nextTime += PeriodMilliseconds;
            }
            var distance = nextTime - firstTime;
            if (distance != 0)
            {
                var half = Math.Abs(distance >> 1);
                for (var component = 0; component < Components; component++)
                {
                    token.ThrowIfCancellationRequested();
                    var numerator = unchecked((nextTime - effectiveTime) * values[component] +
                        (effectiveTime - firstTime) * Channels[trackIndex].KeyValues[next][component]);
                    values[component] = unchecked(numerator + (numerator < 0 ? -half : half)) / distance;
                }
            }
        }
        var fixedValues = values.Select(value => unchecked(value << (16 - FractionalBits))).ToArray();
        return new(milliseconds, time, first, Interpolation == 1 ? next : first, values, fixedValues);

        int Bound(int index) => index < 0 ? (PeriodMilliseconds != 0 ? KeyMilliseconds.Count - 1 : 0) :
            index >= KeyMilliseconds.Count ? (PeriodMilliseconds != 0 ? 0 : KeyMilliseconds.Count - 1) : index;
    }

    private static InvalidDataException Invalid(string message) => new("THAW key table: " + message + ".");
}

public sealed record ThawAnimationChannel(int Index, IReadOnlyList<IReadOnlyList<int>> KeyValues);
public sealed record ThawAnimationSample(int RequestedMilliseconds, int PeriodMillisecondsPosition, int KeyIndex,
    int NextKeyIndex, IReadOnlyList<int> Values, IReadOnlyList<int> FixedPointValues);
/// <summary>RawEnabled retains the historical graph field spelling; the native byte selects absolute (nonzero) or relative (zero) property mode.</summary>
public sealed record ThawAnimationAction(ThawGraphNodeBinding Binding, ThawGraphNodeBinding? Target, short? TargetType,
    int PropertyId, int RawEnabled, int TrackIndex, ThawGraphNodeBinding Table);
public sealed record ThawSkaterSequence(int Index, ThawGraphNodeBinding Table);
public sealed record ThawSkaterPart(int Index, ThawGraphNodeBinding Bank, ThawGraphNodeBinding FrameTable,
    ThawGraphNodeBinding Image, ThawGraphNodeBinding Action, int TrackIndex, int PositiveDirectionFrameOffset);
