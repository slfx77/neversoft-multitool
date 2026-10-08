using System.Globalization;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats;

/// <summary>Retains original archive-table occurrences independently of filtered rows and mutable list ordering.</summary>
/// <remarks>The index borrows entry objects, not payload ownership. Hosts retain the Explore source lease and do not mutate entry metadata while reading.</remarks>
internal sealed class ExploreArchiveEntryIndex
{
    private const string OccurrencePrefix = "nmt-archive-entry-v1:";
    private readonly string _sourceId;
    private readonly ArchiveEntry[] _entries;
    private readonly string[] _originalNames;
    private readonly Lazy<Dictionary<ArchiveEntry, int>> _ordinals;

    /// <summary>Captures entry references and original names before the source exposes its borrowed archive table.</summary>
    /// <param name="sourceId">The exact owning Explore source identity.</param>
    /// <param name="entries">The original unfiltered table in parser order.</param>
    internal ExploreArchiveEntryIndex(string sourceId, IReadOnlyList<ArchiveEntry> entries)
    {
        _sourceId = sourceId;
        _entries = entries.ToArray();
        _originalNames = new string[_entries.Length];
        for (var index = 0; index < _entries.Length; index++)
        {
            _originalNames[index] = _entries[index].FullName;
        }
        _ordinals = new Lazy<Dictionary<ArchiveEntry, int>>(CreateOrdinals);
    }

    /// <summary>Gets the number of original table slots, including duplicate logical paths.</summary>
    internal int Count => _entries.Length;

    /// <summary>Checks original object membership without equating matching entry metadata.</summary>
    /// <param name="entry">The object supplied by the application archive adapter.</param>
    /// <returns>True when this exact object occurred in the captured original table.</returns>
    internal bool Contains(ArchiveEntry entry) => _ordinals.Value.ContainsKey(entry);

    /// <summary>Resolves a unique original entry object without scanning the table on each request.</summary>
    /// <param name="entry">The actual original entry object.</param>
    /// <returns>The original unfiltered table ordinal.</returns>
    /// <exception cref="ArgumentException">The entry is foreign or appears in more than one original slot.</exception>
    internal int GetOrdinal(ArchiveEntry entry)
    {
        if (!_ordinals.Value.TryGetValue(entry, out var ordinal) || ordinal < 0)
        {
            throw new ArgumentException("The entry does not identify one original archive occurrence.", nameof(entry));
        }
        return ordinal;
    }

    /// <summary>Retains logical path spelling and adds the stable original-table occurrence token.</summary>
    /// <param name="ordinal">A valid original table slot.</param>
    /// <returns>The source-qualified reference without a filename or generation suffix.</returns>
    /// <exception cref="InvalidOperationException">The original entry name has changed since capture.</exception>
    internal AssetReference GetReference(int ordinal)
    {
        _ = GetEntry(ordinal);
        return new AssetReference(_sourceId, _originalNames[ordinal], CreateOccurrenceId(ordinal));
    }

    /// <summary>Returns the original object while refusing a name mutation that could rebind a captured logical path.</summary>
    /// <param name="ordinal">A valid original table slot.</param>
    /// <returns>The borrowed original entry, whose payload metadata remains application-owned.</returns>
    /// <exception cref="InvalidOperationException">The original entry name has changed since capture.</exception>
    internal ArchiveEntry GetEntry(int ordinal)
    {
        var entry = _entries[ordinal];
        if (!string.Equals(entry.FullName, _originalNames[ordinal], StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The archive entry name changed after its source snapshot was opened.");
        }
        return entry;
    }

    /// <summary>Validates a canonical occurrence and its logical path before returning the exact original object.</summary>
    /// <param name="reference">A source-validated reference carrying an occurrence token.</param>
    /// <param name="pathComparer">The owning source's existing logical path comparison policy.</param>
    /// <returns>The exact original entry; no path-only fallback is attempted.</returns>
    /// <exception cref="FileNotFoundException">The token is malformed, noncanonical or outside the original table.</exception>
    /// <exception cref="ArgumentException">The path does not belong to the specified occurrence.</exception>
    /// <exception cref="InvalidOperationException">The original entry name has changed since capture.</exception>
    internal ArchiveEntry Resolve(AssetReference reference, StringComparer pathComparer)
    {
        var occurrence = reference.OccurrenceId;
        if (occurrence is null || occurrence.Length != OccurrencePrefix.Length + 8 ||
            !occurrence.StartsWith(OccurrencePrefix, StringComparison.Ordinal) ||
            !int.TryParse(occurrence.AsSpan(OccurrencePrefix.Length), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out var ordinal) || (uint)ordinal >= (uint)_entries.Length ||
            !string.Equals(occurrence, CreateOccurrenceId(ordinal), StringComparison.Ordinal))
        {
            throw new FileNotFoundException("The archive occurrence does not exist.", reference.Path);
        }
        var expected = GetReference(ordinal);
        if (!pathComparer.Equals(reference.Path, expected.Path))
        {
            throw new ArgumentException("The asset path does not match its archive occurrence.", nameof(reference));
        }
        return _entries[ordinal];
    }

    /// <summary>Builds one reference-identity lookup, marking repeated object references as ambiguous.</summary>
    /// <returns>The original ordinal per entry, or negative one when no unique slot can be inferred.</returns>
    private Dictionary<ArchiveEntry, int> CreateOrdinals()
    {
        var ordinals = new Dictionary<ArchiveEntry, int>(_entries.Length, ReferenceEqualityComparer.Instance);
        for (var index = 0; index < _entries.Length; index++)
        {
            if (!ordinals.TryAdd(_entries[index], index))
            {
                ordinals[_entries[index]] = -1;
            }
        }
        return ordinals;
    }

    /// <summary>Formats one opaque, versioned occurrence using an invariant fixed-width table ordinal.</summary>
    /// <param name="ordinal">A nonnegative original table ordinal.</param>
    /// <returns>The canonical lowercase token, stable across reopening the same table.</returns>
    private static string CreateOccurrenceId(int ordinal)
        => OccurrencePrefix + ordinal.ToString("x8", CultureInfo.InvariantCulture);
}
