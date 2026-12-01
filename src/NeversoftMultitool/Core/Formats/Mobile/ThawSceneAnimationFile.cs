namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Authored scene clocks and absolute sprite-frame actions, without gameplay mutations.</summary>
public sealed class ThawSceneAnimationFile
{
    private readonly IReadOnlyList<ThawGraphFile> _graphs;
    private readonly ThawSpriteFile _sprites;

    private ThawSceneAnimationFile(IReadOnlyList<ThawGraphFile> graphs, ThawSpriteFile sprites,
        IReadOnlyList<ThawSceneClock> clocks, IReadOnlyList<ThawAnimationTable> tables)
    {
        _graphs = graphs;
        _sprites = sprites;
        Clocks = clocks;
        Tables = tables;
    }

    public IReadOnlyList<ThawSceneClock> Clocks { get; }
    public IReadOnlyList<ThawAnimationTable> Tables { get; }

    public static ThawSceneAnimationFile Parse(ThawGraphBundleFile bundle, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return Parse(bundle.Graphs, [25, 27, 29], token: token);
    }

    internal static ThawSceneAnimationFile Parse(IReadOnlyList<ThawGraphFile> graphs, IReadOnlyList<int> members, int maximumActions = 10_000,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(graphs);
        ArgumentNullException.ThrowIfNull(members);
        token.ThrowIfCancellationRequested();
        if (members.Count is < 1 or > 3 || members.Distinct().Count() != members.Count ||
            maximumActions is < 0 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(members));
        }

        var graph = new ThawAssetGraph(graphs);
        var sprites = ThawSpriteFile.Parse(graphs, 40_000, 16 * 1024 * 1024, token);
        var tables = new Dictionary<ThawGraphNodeBinding, ThawAnimationTable>();
        var clocks = new List<ThawSceneClock>();
        var remainingKeys = 40_000;
        var remainingValues = 100_000;
        var actionCount = 0;
        foreach (var member in members)
        {
            token.ThrowIfCancellationRequested();
            if ((uint)member >= graphs.Count)
            {
                throw Invalid("Scene member is absent");
            }

            var file = graphs[member];
            if (file.Roots.Count is < 1 or > 2)
            {
                throw Invalid("Scene requires its authored container and optional clock roots");
            }

            var root = Root(0);
            var widgets = new HashSet<ThawGraphNodeBinding>();
            Visit(root, 0);
            if (file.Roots.Count == 1)
            {
                clocks.Add(new ThawSceneClock(member, root, null, null, null, null, []));
                continue;
            }

            var clock = Root(1);
            if (graph.Node(clock).Type != 19)
            {
                throw Invalid("Scene clock root requires the native type-19 clock");
            }

            var initial = graph.Value(clock, "k.e");
            var paused = graph.Value(clock, "k.d");
            var speed = graph.Value(clock, "k.f");
            if (initial != 0 || paused != 0 || speed != 65536)
            {
                throw new NotSupportedException(
                    "THAW scene timing currently requires the audited zero-origin, unpaused, normal-speed clocks.");
            }

            var count = graph.Value(clock, "k.count");
            if (count < 0 || count > maximumActions - actionCount)
            {
                throw Invalid("Scene actions exceed the aggregate budget");
            }

            actionCount += count;
            var actions = new List<ThawSceneFrameAction>();
            for (var index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                var binding = graph.Reference(clock, $"k.c[{index}]") ?? throw Invalid("Clock child is null");
                if (graph.Node(binding).Type != 20)
                {
                    throw new NotSupportedException("THAW scene clock child is not a verified key-table action.");
                }

                var target = graph.Reference(binding, "e.b") ?? throw Invalid("Scene frame action has no target");
                if (!widgets.Contains(target) || graph.Node(target).Type != 14)
                {
                    throw Invalid("Scene action target is outside its authored sprite placements");
                }

                var property = graph.Value(binding, "e.f");
                var absolute = graph.Value(binding, "e.enabled");
                // The legacy graph field spelling is retained. i.a(c,e) and
                // i.a(bool,e) prove this byte selects absolute/relative mode.
                if (property != 7 || absolute == 0)
                {
                    throw new NotSupportedException("THAW scene timing supports absolute sprite-frame actions only.");
                }

                var tableBinding = graph.Reference(binding, "a.h") ?? throw Invalid("Scene action key table is absent");
                if (!tables.TryGetValue(tableBinding, out var table))
                {
                    if (tables.Count >= 1000)
                    {
                        throw Invalid("Scene key table count exceeds its aggregate bound");
                    }

                    var node = graph.Node(tableBinding);
                    if (node.Type != 21 || node.IntegerValues == null)
                    {
                        throw Invalid("Scene key table is not a type-21 short array");
                    }

                    table = ThawAnimationTable.Parse(tableBinding, node.IntegerValues, remainingKeys, remainingValues,
                        token);
                    remainingKeys -= table.KeyMilliseconds.Count;
                    remainingValues -= checked(table.KeyMilliseconds.Count * table.TrackCount * table.Components);
                    tables.Add(tableBinding, table);
                }

                var track = graph.Value(binding, "a.e");
                if (table.Components != 1 || (uint)track >= table.TrackCount)
                {
                    throw Invalid("Frame action requires a valid scalar channel");
                }

                var bankBinding = graph.Reference(target, "h.aU") ??
                                  throw Invalid("Scene frame target has no sprite bank");
                var bank = sprites.Banks.FirstOrDefault(item => item.Binding == bankBinding) ??
                           throw Invalid("Scene target bank is absent");
                if (bank.Frames.Count == 0)
                {
                    throw Invalid("Scene target bank is empty");
                }

                var initialFrame = graph.Value(target, "h.d") % bank.Frames.Count;
                if (initialFrame < 0)
                {
                    throw Invalid("Initial scene frame has a negative native remainder");
                }

                actions.Add(new ThawSceneFrameAction(index, binding, target, property, absolute, track, tableBinding,
                    bank.Binding, bank.Table, bank.Image, initialFrame));
            }

            clocks.Add(new ThawSceneClock(member, root, clock, initial, paused, speed, actions));

            ThawGraphNodeBinding Root(int index)
            {
                return new ThawGraphNodeBinding(file.RootMemberIndices[index] ?? member,
                    file.Roots[index] ?? throw Invalid("Scene root is null"));
            }

            void Visit(ThawGraphNodeBinding binding, int depth)
            {
                token.ThrowIfCancellationRequested();
                if (depth >= 128 || widgets.Count >= 100_000 || !widgets.Add(binding))
                {
                    throw Invalid("Scene placement tree is repeated, cyclic or too large");
                }

                var node = graph.Node(binding);
                if (depth == 0 && node.Type != 4)
                {
                    throw Invalid("Scene root is not an authored container");
                }

                if (node.Type != 4)
                {
                    return;
                }

                var children = graph.Value(binding, "h.childCount");
                if (children is < 0 or > 100_000)
                {
                    throw Invalid("Scene child count exceeds its bound");
                }

                for (var child = 0; child < children; child++)
                {
                    Visit(graph.Reference(binding, $"h.children[{child}]") ?? throw Invalid("Scene child is null"),
                        depth + 1);
                }
            }
        }

        return new ThawSceneAnimationFile(graphs, sprites, clocks, tables.Values.ToArray());
    }

    public ThawSceneClockSample Sample(int memberIndex, int milliseconds, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var clock = Clocks.FirstOrDefault(item => item.MemberIndex == memberIndex) ??
                    throw new ArgumentOutOfRangeException(nameof(memberIndex));
        var actions = new List<ThawSceneFrameSample>();
        foreach (var action in clock.Actions)
        {
            token.ThrowIfCancellationRequested();
            var table = Tables.First(item => item.Binding == action.Table);
            var sample = table.Sample(action.TrackIndex, milliseconds, token);
            var bank = _sprites.Banks.First(item => item.Binding == action.Bank);
            var frame = (sample.FixedPointValues[0] >> 16) % bank.Frames.Count;
            if (frame < 0)
            {
                throw Invalid("Sampled scene frame has a negative native remainder");
            }

            actions.Add(new ThawSceneFrameSample(action.Order, action.Binding, action.Target, sample,
                bank.Frames[frame]));
        }

        return new ThawSceneClockSample(memberIndex, clock.Clock, milliseconds,
            clock.Clock == null ? null : milliseconds, actions);
    }

    public ThawTimedSceneView Render(int memberIndex, int milliseconds, CancellationToken token = default)
    {
        var sample = Sample(memberIndex, milliseconds, token);
        return new ThawTimedSceneView(sample, RenderSample(sample, token));
    }

    internal ThawSceneView RenderSample(ThawSceneClockSample sample, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var clock = Clocks.First(item => item.MemberIndex == sample.MemberIndex);
        var frames = new Dictionary<ThawGraphNodeBinding, int>();
        // Native k.a walks its ordered child vector. Later actions on the same
        // target replace earlier frame values; every sample remains explicit.
        foreach (var action in sample.Actions)
        {
            frames[action.Target] = action.Frame.Index;
        }

        return ThawSceneRenderer.Render(_graphs, clock.Root, token: token, frameOverrides: frames);
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("THAW scene animation: " + message + ".");
    }
}
