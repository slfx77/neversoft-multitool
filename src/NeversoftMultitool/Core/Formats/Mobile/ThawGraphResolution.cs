namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed partial class ThawGraphFile
{
    internal static ThawGraphFile ParseResolved(byte[] data, int memberIndex,
        IReadOnlyList<ThawGraphExternalTable> tables, int pixels, int pngBytes, int integerElements)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length > MaximumBytes)
        {
            throw Invalid("Graph exceeds sixteen MiB");
        }

        if (pixels is <= 0 or > 16 * 1024 * 1024 || pngBytes is <= 0 or > 64 * 1024 * 1024 ||
            integerElements is <= 0 or > MaximumIntegerElements)
        {
            throw new ArgumentOutOfRangeException(nameof(pixels),
                "Resolution budgets cannot exceed standalone bounds.");
        }

        var context = new ExternalContext(memberIndex, tables);
        return new GraphReader(data, pixels, pngBytes, integerElements).ReadResolved(context);
    }

    private sealed class ExternalContext
    {
        public ExternalContext(int memberIndex, IReadOnlyList<ThawGraphExternalTable> tables)
        {
            if (memberIndex < 0 || tables.Count > MaximumNodes)
            {
                throw Invalid("Invalid external table context");
            }

            MemberIndex = memberIndex;
            Tables = tables;
            if (tables.Sum(table => (long)table.Roots.Count) > MaximumNodes)
            {
                throw Invalid("External root budget exceeded");
            }

            FlatRoots = tables.SelectMany(table => table.Roots).ToArray();
        }

        public int MemberIndex { get; }
        public IReadOnlyList<ThawGraphExternalTable> Tables { get; }
        public IReadOnlyList<ThawGraphResolvedRoot> FlatRoots { get; }
    }

    private sealed partial class GraphReader
    {
        private ExternalContext? _externalContext;

        public ThawGraphFile ReadResolved(ExternalContext context)
        {
            _externalContext = context;
            return Read();
        }

        private void ConfigureExternalTables()
        {
            if (_externalContext == null)
            {
                return;
            }

            if (_externalContext.Tables.Count != _graph.DependencyMetadata.Count)
            {
                throw Invalid("Serialized dependency count disagrees with the audited caller's table count");
            }

            var start = 0;
            _graph.ExternalTables = _externalContext.Tables.Select(table =>
            {
                var result = new ThawGraphExternalTableInfo(table.MemberIndex, start,
                    table.Roots.Select(root =>
                            root.Node == null ? null : new ThawGraphNodeBinding(root.MemberIndex, root.Node.Index))
                        .ToArray());
                start += table.Roots.Count;
                return result;
            }).ToArray();
        }

        private ThawGraphResolvedRoot ResolveHandle(int handle)
        {
            return handle >= 0
                ? new ThawGraphResolvedRoot(_externalContext?.MemberIndex ?? -1, _nodes[handle])
                : _externalContext!.FlatRoots[-1 - handle];
        }

        private int? HandleNodeIndex(int? handle)
        {
            return handle.HasValue ? ResolveHandle(handle.Value).Node!.Index : null;
        }

        private int? HandleMemberIndex(int? handle)
        {
            return handle is < 0 ? ResolveHandle(handle.Value).MemberIndex : null;
        }
    }
}
