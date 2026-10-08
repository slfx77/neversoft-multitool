using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.CLI;

public static partial class GbcTerrainCommand
{
    private static SegmentExport BuildThps2Segments(GbcThps2SegmentCatalog catalog, ExportPlan plan,
        int? selected, CancellationToken token)
    {
        var owners = new Dictionary<GbcThps2SegmentCatalog.CountedList, int>(ReferenceEqualityComparer.Instance);
        var lists = new List<SegmentList>();
        var levels = new List<SegmentLevel>();
        var names = catalog.Families.ToDictionary(value => value.Kind, value => value.Name);
        foreach (var level in catalog.Levels.Where(value => selected is null || value.GlobalLevel == selected))
        {
            token.ThrowIfCancellationRequested();
            var bindings = new List<SegmentListBinding>();
            foreach (var binding in level.Lists)
            {
                token.ThrowIfCancellationRequested();
                var owner = binding.Data;
                if (!owners.TryGetValue(owner, out var index))
                {
                    index = lists.Count;
                    owners.Add(owner, index);
                    lists.Add(new SegmentList(index, Source(owner.Source), Source(owner.CountSource), owner.Count,
                        owner.RecordBytes,
                        owner.Pairs.Select(value => new SegmentPair(value.Index, Source(value.Source),
                            value.FirstWord, value.SecondWord)).ToArray(),
                        owner.Triples.Select(value => new SegmentTriple(value.Index, Source(value.Source),
                            value.FirstWord, value.SecondWord, value.ThirdWord)).ToArray()));
                }
                bindings.Add(new SegmentListBinding(names[binding.Family], binding.Slot, Source(binding.Pointer), index));
            }
            levels.Add(new SegmentLevel(level.GlobalLevel, level.Selector, Source(level.Selection), bindings.AsReadOnly()));
        }

        SegmentPath? path = null;
        if (selected is null || selected == catalog.IndexedPath.GlobalLevel)
        {
            var data = catalog.IndexedPath;
            path = new SegmentPath(data.GlobalLevel, data.Selector, Source(data.Source), data.RecordCount,
                data.RecordBytes, data.ExtentPolicy,
                [Bind("consumer", data.Consumer), Bind("gate", data.Gate), Bind("anchors", data.Anchors),
                    Bind("caller", data.Caller), Bind("exitGate", data.ExitGate)],
                data.Records.Select(value => new SegmentPathRecord(value.Index, Source(value.Source),
                    value.SelectorByte, value.FirstWord, value.SecondWord)).ToArray());
        }

        return new SegmentExport(GbcThps2SegmentCatalog.CoordinatePolicy, GbcThps2SegmentCatalog.PathExtentPolicy,
            [Bind("consumer", catalog.Consumer), Bind("mapper", catalog.Mapper), Bind("selectionTable", catalog.SelectionTable)],
            catalog.Families.Select(value => new SegmentFamily(value.Name, Source(value.Root), value.SlotsPerLevel,
                value.RecordBytes, value.ConsumerEntries)).ToArray(), levels.AsReadOnly(), lists.AsReadOnly(), path);

        SourceRecord Source(GbcThps2SegmentCatalog.Source source) =>
            plan.Source(source.Bank, source.Address, source.Bytes, source.Sha256);
        Binding Bind(string role, GbcThps2SegmentCatalog.Source source) => new(role, Source(source));
    }

    internal sealed record SegmentExport(string CoordinatePolicy, string PathExtentPolicy, IReadOnlyList<Binding> Bindings,
        IReadOnlyList<SegmentFamily> Families, IReadOnlyList<SegmentLevel> Levels,
        IReadOnlyList<SegmentList> CountedLists, SegmentPath? IndexedPath);
    internal sealed record SegmentFamily(string Name, SourceRecord Root, int SlotsPerLevel, int RecordBytes,
        IReadOnlyList<ushort> ConsumerEntries);
    internal sealed record SegmentLevel(int GlobalLevel, int Selector, SourceRecord Selection, IReadOnlyList<SegmentListBinding> Lists);
    internal sealed record SegmentListBinding(string Family, int Slot, SourceRecord Pointer, int CountedListIndex);
    internal sealed record SegmentList(int Index, SourceRecord Source, SourceRecord CountSource, int Count, int RecordBytes,
        IReadOnlyList<SegmentPair> Pairs, IReadOnlyList<SegmentTriple> Triples);
    internal sealed record SegmentPair(int Index, SourceRecord Source, ushort FirstWord, ushort SecondWord);
    internal sealed record SegmentTriple(int Index, SourceRecord Source, ushort FirstWord, ushort SecondWord, ushort ThirdWord);
    internal sealed record SegmentPath(int GlobalLevel, int Selector, SourceRecord Source, int RecordCount, int RecordBytes,
        string ExtentPolicy, IReadOnlyList<Binding> Bindings, IReadOnlyList<SegmentPathRecord> Records);
    internal sealed record SegmentPathRecord(int Index, SourceRecord Source, byte SelectorByte, ushort FirstWord, ushort SecondWord);
}
