using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Checks mutable original-table boundaries that real parsers normally keep stable after opening.</summary>
public sealed class ExploreArchiveEntryIndexTests
{
    /// <summary>Captures original references before callers reorder or replace slots in the parser's exposed list.</summary>
    [Fact]
    public void TableMutationCannotRebindCapturedOrdinals()
    {
        var first = new ArchiveEntry { Name = "movie.sfd", Offset = 0, Size = 1 };
        var second = new ArchiveEntry { Name = "movie.sfd", Offset = 1, Size = 1 };
        var replacement = new ArchiveEntry { Name = "movie.sfd", Offset = 2, Size = 1 };
        var table = new List<ArchiveEntry> { first, second };
        var index = new ExploreArchiveEntryIndex("source", table);
        table.Reverse();
        table[0] = replacement;
        Assert.Equal(0, index.GetOrdinal(first));
        Assert.Equal(1, index.GetOrdinal(second));
        Assert.False(index.Contains(replacement));
        Assert.Same(first, index.Resolve(index.GetReference(0), StringComparer.OrdinalIgnoreCase));
        Assert.Same(second, index.Resolve(index.GetReference(1), StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Refuses to infer one ordinal when the same original object occurs in several slots.</summary>
    [Fact]
    public void RepeatedObjectRequiresAnExplicitOriginalSlot()
    {
        var entry = new ArchiveEntry { Name = "movie.sfd" };
        var index = new ExploreArchiveEntryIndex("source", new[] { entry, entry });
        Assert.True(index.Contains(entry));
        Assert.Throws<ArgumentException>(() => index.GetOrdinal(entry));
        var first = index.GetReference(0);
        var second = index.GetReference(1);
        Assert.NotEqual(first.OccurrenceId, second.OccurrenceId);
        Assert.Same(entry, index.Resolve(first, StringComparer.OrdinalIgnoreCase));
        Assert.Same(entry, index.Resolve(second, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Requires canonical lowercase hexadecimal even for an otherwise valid original ordinal.</summary>
    [Fact]
    public void NoncanonicalHexDoesNotSelectAValidOrdinal()
    {
        var entries = new List<ArchiveEntry>();
        for (var ordinal = 0; ordinal < 11; ordinal++)
        {
            entries.Add(new ArchiveEntry { Name = "movie.sfd" });
        }
        var index = new ExploreArchiveEntryIndex("source", entries);
        var valid = index.GetReference(10);
        Assert.Same(entries[10], index.Resolve(valid, StringComparer.OrdinalIgnoreCase));
        var uppercase = new AssetReference("source", "movie.sfd", "nmt-archive-entry-v1:0000000A");
        Assert.Throws<FileNotFoundException>(() => index.Resolve(uppercase, StringComparer.OrdinalIgnoreCase));
    }
}
