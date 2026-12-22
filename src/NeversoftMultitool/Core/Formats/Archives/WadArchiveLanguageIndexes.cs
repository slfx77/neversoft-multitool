using System.Text;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Preserves WAD companion discovery and the authored localized stream-index union.</summary>
internal static class WadArchiveLanguageIndexes
{
    private static readonly string[] StreamIndexSuffixes = ["e", "f", "g", "i", "s"];

    /// <summary>
    ///     Resolves actual same-directory index spellings. A same-stem HED always wins;
    ///     otherwise only streamsn.wad's proven e/f/g/i/s selector indexes are eligible.
    ///     Missing selectors are allowed; no recursive search or default language is inferred.
    ///     This resolves names only. GetFileList validates the alternative tables and ranges.
    /// </summary>
    internal static IReadOnlyList<string> GetHedPaths(
        string wadPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(wadPath);
        var directory = Path.GetDirectoryName(fullPath)!;
        var stem = Path.GetFileNameWithoutExtension(fullPath);
        var sameStemName = stem + ".hed";
        var candidates = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [sameStemName] = []
        };
        var localized = Path.GetFileName(fullPath).Equals("streamsn.wad", StringComparison.OrdinalIgnoreCase);
        if (localized)
        {
            foreach (var suffix in StreamIndexSuffixes)
            {
                candidates.Add("streamsn" + suffix + ".hed", []);
            }
        }

        if (Directory.Exists(directory))
        {
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (candidates.TryGetValue(Path.GetFileName(path), out var matches))
                {
                    matches.Add(path);
                }
            }
        }

        var sameStem = candidates[sameStemName];
        if (sameStem.Count > 1)
        {
            throw new InvalidDataException($"Ambiguous companion HED spelling: {sameStemName}");
        }

        if (sameStem.Count == 1)
        {
            return [sameStem[0]];
        }

        if (WadCountedIndex.Find(fullPath) is { } counted)
        {
            return [counted];
        }

        var result = new List<string>();
        if (localized)
        {
            foreach (var suffix in StreamIndexSuffixes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = "streamsn" + suffix + ".hed";
                var matches = candidates[name];
                if (matches.Count > 1)
                {
                    throw new InvalidDataException($"Ambiguous companion HED spelling: {name}");
                }

                if (matches.Count == 1)
                {
                    result.Add(matches[0]);
                }
            }
        }

        if (result.Count == 0)
        {
            throw new FileNotFoundException($"Companion HED file not found: {WadArchive.GetHedPath(wadPath)}");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Companion availability only, not a complete archive/content validation.</summary>
    internal static bool HasCompanionIndex(string wadPath)
    {
        try
        {
            return GetHedPaths(wadPath).Count > 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Retains legacy path listing: open the WAD for range checks and each selected index in order.</summary>
    /// <param name="wadPath">The original carrier whose length validates localized entry ranges.</param>
    /// <param name="hedPaths">The exact discovery result, preserving selector order and actual spellings.</param>
    /// <param name="cancellationToken">Cancels before and during the existing localized grammar.</param>
    /// <returns>The validated range-ordered union with all original selector provenance.</returns>
    internal static List<ArchiveEntry> ReadLanguageIndexUnion(
        string wadPath, IReadOnlyList<string> hedPaths, CancellationToken cancellationToken)
    {
        using var wad = File.OpenRead(wadPath);
        return ReadLanguageIndexUnion(wad, OpenIndexes(hedPaths, cancellationToken), cancellationToken);
    }

    /// <summary>Reads the complete localized union from original borrowed cursors without reopening any path.</summary>
    /// <param name="wad">The retained WAD supplying the same original range checks.</param>
    /// <param name="indexes">The exact captured discovery selection in e/f/g/i/s order with original naming paths.</param>
    /// <param name="cancellationToken">Cancels the existing per-record, per-name and union validation work.</param>
    /// <returns>The same range-ordered entries and selector provenance as path-based listing.</returns>
    internal static List<ArchiveEntry> ReadLanguageIndexUnion(Stream wad,
        IEnumerable<(string Path, Stream Source)> indexes, CancellationToken cancellationToken)
    {
        // The index dialect and sector unit are explicit for this carrier family, not
        // inferred from the first pair of offsets. Even a single-entry index uses sectors.
        var byPath = new Dictionary<string, IndexedStream>(StringComparer.OrdinalIgnoreCase);
        var byRange = new Dictionary<(long Offset, long Size), string>();
        foreach (var (hedPath, stream) in indexes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var indexName = Path.GetFileName(hedPath);
            stream.Position = 0;
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            var localNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var localRanges = new HashSet<(long Offset, long Size)>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RequireIndexBytes(stream, sizeof(uint), indexName);
                var sector = reader.ReadUInt32();
                if (sector == uint.MaxValue)
                {
                    if (stream.Position != stream.Length || localNames.Count == 0)
                    {
                        throw InvalidLanguageIndex(indexName, "empty table or data after terminator");
                    }

                    break;
                }

                RequireIndexBytes(stream, sizeof(uint), indexName);
                var size = reader.ReadUInt32();
                if ((sector & 0xFF000000) != 0 || (size & 0x80000000) != 0 || size == 0)
                {
                    throw InvalidLanguageIndex(indexName, "foreign region, external entry, or empty range");
                }

                var offset = sector * 2048L;
                if (offset > wad.Length || size > wad.Length - offset)
                {
                    throw InvalidLanguageIndex(indexName, "entry range lies outside the WAD");
                }

                var name = ReadLanguageIndexName(reader, indexName, cancellationToken);
                while ((stream.Position & 3) != 0)
                {
                    RequireIndexBytes(stream, 1, indexName);
                    if (reader.ReadByte() != 0)
                    {
                        throw InvalidLanguageIndex(indexName, "nonzero name alignment padding");
                    }
                }

                var range = (offset, (long)size);
                if (!localNames.Add(name) || !localRanges.Add(range))
                {
                    throw InvalidLanguageIndex(indexName, "duplicate name or range inside one selector");
                }

                if (byPath.TryGetValue(name, out var existing))
                {
                    if (existing.Offset != offset || existing.Size != size)
                    {
                        throw InvalidLanguageIndex(indexName, $"conflicting ranges for '{name}'");
                    }

                    existing.IndexNames.Add(indexName);
                }
                else
                {
                    if (byRange.ContainsKey(range))
                    {
                        throw InvalidLanguageIndex(indexName, "one range has different authored names");
                    }

                    byPath.Add(name, new IndexedStream(name, offset, size, indexName));
                    byRange.Add(range, name);
                }
            }
        }

        var ordered = byPath.Values.OrderBy(static entry => entry.Offset).ToArray();
        var result = new List<ArchiveEntry>(ordered.Length);
        long previousEnd = 0;
        foreach (var entry in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Offset < previousEnd)
            {
                throw new InvalidDataException("Language-indexed WAD entries partially overlap");
            }

            previousEnd = entry.Offset + entry.Size;
            var separator = entry.Name.LastIndexOf('/');
            result.Add(new ArchiveEntry
            {
                Directory = entry.Name[..separator],
                Name = entry.Name[(separator + 1)..],
                Offset = entry.Offset,
                Size = entry.Size,
                WadIndexNames = entry.IndexNames.ToArray()
            });
        }

        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Opens one selected legacy index at a time and closes it when enumeration advances or stops.</summary>
    /// <param name="hedPaths">The already resolved original companion paths.</param>
    /// <param name="cancellationToken">Preserves cancellation before each companion is opened.</param>
    /// <returns>Borrowed tuples valid only until the enumerator advances.</returns>
    private static IEnumerable<(string Path, Stream Source)> OpenIndexes(IReadOnlyList<string> hedPaths,
        CancellationToken cancellationToken)
    {
        foreach (var path in hedPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var source = File.OpenRead(path);
            yield return (path, source);
        }
    }

    private static string ReadLanguageIndexName(
        BinaryReader reader, string indexName, CancellationToken cancellationToken)
    {
        // Bound malformed unterminated strings independently of the index/carrier size.
        const int maximumNameBytes = 4096;
        var bytes = new List<byte>();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequireIndexBytes(reader.BaseStream, 1, indexName);
            var value = reader.ReadByte();
            if (value == 0)
            {
                break;
            }

            if (value is < 0x20 or > 0x7E || bytes.Count == maximumNameBytes)
            {
                throw InvalidLanguageIndex(indexName, "non-ASCII or overlong entry name");
            }

            bytes.Add(value);
        }

        var normalized = Encoding.ASCII.GetString(bytes.ToArray()).Replace('\\', '/');
        if (!normalized.StartsWith("/streams/", StringComparison.OrdinalIgnoreCase))
        {
            throw InvalidLanguageIndex(indexName, "entry is not an authored /streams/ path");
        }

        normalized = normalized[1..];
        foreach (var component in normalized.Split('/'))
        {
            if (component.Length == 0 || component is "." or ".." ||
                component.EndsWith('.') || component.EndsWith(' ') ||
                component.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0 ||
                IsReservedStreamPathComponent(component))
            {
                throw InvalidLanguageIndex(indexName, "unsafe or ambiguous entry path");
            }
        }

        if (Path.GetExtension(normalized).Length != 0)
        {
            throw InvalidLanguageIndex(indexName, "entry is not an extensionless stream");
        }

        return normalized;
    }

    private static bool IsReservedStreamPathComponent(string component)
    {
        var device = component.Split('.')[0];
        return device.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
               device.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
               device.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
               device.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
               device.Equals("CLOCK$", StringComparison.OrdinalIgnoreCase) ||
               device.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) ||
               device.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
               (device is [_, _, _, >= '1' and <= '9'] &&
                (device.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                 device.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)));
    }

    private static void RequireIndexBytes(Stream stream, int count, string indexName)
    {
        if (count > stream.Length - stream.Position)
        {
            throw InvalidLanguageIndex(indexName, "truncated record or missing terminator");
        }
    }

    private static InvalidDataException InvalidLanguageIndex(string indexName, string reason)
    {
        return new InvalidDataException($"Invalid language HED '{indexName}': {reason}");
    }

    private sealed class IndexedStream(string name, long offset, long size, string indexName)
    {
        public string Name { get; } = name;
        public long Offset { get; } = offset;
        public long Size { get; } = size;
        public List<string> IndexNames { get; } = [indexName];
    }
}
