namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Source-bound millisecond key tables and numbered seven-part skater bindings.</summary>
public sealed class ThawAnimationFile
{
    private ThawAnimationFile(ThawAssetGraph graph, ThawSpriteFile sprites, IReadOnlyList<ThawAnimationTable> tables,
        IReadOnlyList<ThawAnimationAction> actions, IReadOnlyList<ThawSkaterSequence> sequences,
        IReadOnlyList<ThawSkaterPart> parts, ThawGraphNodeBinding root, ThawSceneRectangle viewport)
    {
        Graph = graph;
        Sprites = sprites;
        Tables = tables;
        Actions = actions;
        SkaterSequences = sequences;
        SkaterParts = parts;
        SkaterRoot = root;
        SkaterViewport = viewport;
    }

    public IReadOnlyList<ThawAnimationTable> Tables { get; }
    public IReadOnlyList<ThawAnimationAction> Actions { get; }
    public IReadOnlyList<ThawSkaterSequence> SkaterSequences { get; }
    public IReadOnlyList<ThawSkaterPart> SkaterParts { get; }
    public IReadOnlyList<int> SkaterCreationOrder { get; } = new[] { 0, 1, 2, 3, 5, 4, 6 };
    public ThawGraphNodeBinding SkaterRoot { get; }
    public ThawSceneRectangle SkaterViewport { get; }
    internal ThawSpriteFile Sprites { get; }
    internal ThawAssetGraph Graph { get; }

    public static ThawAnimationFile Parse(ThawGraphBundleFile bundle, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        token.ThrowIfCancellationRequested();
        var graph = new ThawAssetGraph(bundle.Graphs);
        var sprites = ThawSpriteFile.Parse(bundle, token);
        var skater = bundle.Graphs[18];
        if (skater.Roots.Count != 48)
        {
            throw Invalid("Skater member requires its exact 48 source-bound roots");
        }

        var tables = new Dictionary<ThawGraphNodeBinding, ThawAnimationTable>();
        var actions = new List<ThawAnimationAction>();
        var sequences = new List<ThawSkaterSequence>();
        long keys = 0, values = 0;
        for (var index = 0; index < 32; index++)
        {
            var binding = Root(16 + index);
            var table = ReadTable(binding);
            if (table.TrackCount != 7 || table.Components != 1)
            {
                throw Invalid("Skater tables require seven scalar tracks");
            }

            sequences.Add(new ThawSkaterSequence(index, binding));
        }

        for (var member = 0; member < bundle.Graphs.Count; member++)
        {
            foreach (var node in bundle.Graphs[member].Nodes)
            {
                token.ThrowIfCancellationRequested();
                if (node.Type != 20)
                {
                    continue;
                }

                if (actions.Count >= 10_000)
                {
                    throw Invalid("Action count exceeds its aggregate bound");
                }

                var binding = new ThawGraphNodeBinding(member, node.Index);
                var tableBinding = graph.Reference(binding, "a.h") ??
                                   throw Invalid("Animation action has no key table");
                var table = ReadTable(tableBinding);
                var track = graph.Value(binding, "a.e");
                if ((uint)track >= table.TrackCount)
                {
                    throw Invalid("Animation action track is outside its table");
                }

                var target = graph.Reference(binding, "e.b");
                actions.Add(new ThawAnimationAction(binding, target, target == null ? null : graph.Node(target).Type,
                    graph.Value(binding, "e.f"), graph.Value(binding, "e.enabled"), track, tableBinding));
            }
        }

        int[] bankRoots = [2, 4, 6, 5, 3, 6, 7];
        var parts = new List<ThawSkaterPart>();
        for (var part = 0; part < 7; part++)
        {
            var bankBinding = Root(bankRoots[part]);
            var actionBinding = Root(9 + part);
            var bank = sprites.Banks.FirstOrDefault(item => item.Binding == bankBinding)
                       ?? throw Invalid("Skater part root does not bind a decoded sprite bank");
            var action = actions.FirstOrDefault(item => item.Binding == actionBinding)
                         ?? throw Invalid("Skater part root does not bind an animation action");
            if (action.PropertyId != 7 || action.Target != null || bank.Frames.Count == 0 ||
                action.TrackIndex is < 0 or >= 7)
            {
                throw Invalid("Skater runtime binding differs from the source constructor");
            }

            parts.Add(new ThawSkaterPart(part, bankBinding, bank.Table, bank.Image, actionBinding, action.TrackIndex,
                bank.Frames.Count / 2));
        }

        var root = Root(0);
        if (graph.Node(root).Type != 4)
        {
            throw Invalid("Skater root is not its authored container");
        }

        var viewport = new ThawSceneRectangle(graph.Value(root, "m.ab"), graph.Value(root, "m.bI"),
            graph.Value(root, "m.bB"), graph.Value(root, "m.aQ"));
        if (viewport.Width is <= 0 or > short.MaxValue || viewport.Height is <= 0 or > short.MaxValue ||
            (long)viewport.Width * viewport.Height > 16 * 1024 * 1024)
        {
            throw Invalid("Skater viewport exceeds its allocation bound");
        }

        return new ThawAnimationFile(graph, sprites, tables.Values.ToArray(), actions, sequences, parts, root,
            viewport);

        ThawGraphNodeBinding Root(int index)
        {
            return new ThawGraphNodeBinding(skater.RootMemberIndices[index] ?? 18,
                skater.Roots[index] ?? throw Invalid("Skater source root is null"));
        }

        ThawAnimationTable ReadTable(ThawGraphNodeBinding binding)
        {
            token.ThrowIfCancellationRequested();
            if (tables.TryGetValue(binding, out var existing))
            {
                return existing;
            }

            if (tables.Count >= 1000)
            {
                throw Invalid("Key table count exceeds its aggregate bound");
            }

            var node = graph.Node(binding);
            if (node.Type != 21 || node.IntegerValues == null)
            {
                throw Invalid("Animation table requires a type-21 short array");
            }
            // Lower remaining limits are checked before decoded channel arrays
            // are allocated; repeated references are counted only once.
            var parsed = ThawAnimationTable.Parse(binding, node.IntegerValues,
                checked(40_000 - (int)keys), checked(100_000 - (int)values), token);
            keys += parsed.KeyMilliseconds.Count;
            values += (long)parsed.KeyMilliseconds.Count * parsed.TrackCount * parsed.Components;
            tables.Add(binding, parsed);
            return parsed;
        }
    }

    public ThawAnimationTable Table(ThawGraphNodeBinding binding)
    {
        return Tables.FirstOrDefault(item => item.Binding == binding)
               ?? throw Invalid("Unknown animation table binding");
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("THAW animation: " + message + ".");
    }
}
