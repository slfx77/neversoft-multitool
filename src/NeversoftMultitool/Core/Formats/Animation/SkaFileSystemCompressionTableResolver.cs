namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Finds the build-level Q48/T48 pair for a filesystem asset or an outer
///     archive path. Every lookup revalidates and reloads the tiny 4 KiB pair;
///     absent, ambiguous, malformed, transient-I/O, and same-metadata replacement
///     results therefore cannot poison the process lifetime. Archive callers put
///     one successful result behind their per-backend immutable snapshot.
/// </summary>
internal static class SkaFileSystemCompressionTableResolver
{
    private static readonly (string Q, string T)[] TableNames =
    [
        ("standardkeyQ.bin", "standardkeyT.bin"),
        ("standardkeyQ.bin.ps3", "standardkeyT.bin.ps3"),
        ("standardkeyQ.bin.xen", "standardkeyT.bin.xen")
    ];

    private static readonly string[] TableDirectories =
    [
        "BIN", "bin", "anims", "Bits/anims", "bits/anims", "pre/anims", "pre/Bits/anims",
        "pre/bits/anims", "data/anims", "DATA/ANIMS"
    ];

    internal static SkaCompressTable? TryResolve(string assetOrContainerPath)
    {
        var fullPath = Path.GetFullPath(assetOrContainerPath);
        string? startDirectory;
        try
        {
            startDirectory = (File.GetAttributes(fullPath) & FileAttributes.Directory) != 0
                ? fullPath
                : Path.GetDirectoryName(fullPath);
        }
        catch (Exception exception) when (exception is DirectoryNotFoundException
                                              or FileNotFoundException)
        {
            // A caller commonly supplies a prospective archive/asset path. Its
            // containing build can still own the tables before that file exists.
            startDirectory = Path.GetDirectoryName(fullPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Do not turn an inaccessible exact starting point into an ancestor
            // lookup that could silently borrow another build's pair.
            return null;
        }

        if (string.IsNullOrEmpty(startDirectory))
        {
            return null;
        }

        var resolution = ResolveCore(startDirectory);
        return resolution.Kind == SkaCompressionTableResolutionKind.Found
            ? resolution.Table
            : null;
    }

    private static SkaCompressionTableResolution ResolveCore(string startDirectory)
    {
        for (var directory = startDirectory;
             !string.IsNullOrEmpty(directory);
             directory = Path.GetDirectoryName(directory))
        {
            foreach (var relativeDirectory in TableDirectories)
            {
                var candidateDirectory = Path.Combine(directory, relativeDirectory);
                var resolution = ResolveExactDirectory(candidateDirectory);
                if (resolution.Kind != SkaCompressionTableResolutionKind.Absent)
                {
                    return resolution;
                }
            }
        }

        return SkaCompressionTableResolution.Absent;
    }

    private static SkaCompressionTableResolution ResolveExactDirectory(string directory)
    {
        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.Directory) == 0)
            {
                return SkaCompressionTableResolution.Absent;
            }
        }
        catch (Exception exception) when (exception is DirectoryNotFoundException
                                              or FileNotFoundException)
        {
            return SkaCompressionTableResolution.Absent;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Directory.Exists intentionally hides access failures as false.
            // Preserve the distinction so an inaccessible nearer owner cannot
            // be mistaken for absence and fall through to an ancestor table.
            return SkaCompressionTableResolution.InvalidOrAmbiguous;
        }

        Dictionary<string, List<string>> pathsByName;
        try
        {
            pathsByName = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                .GroupBy(static path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    static group => group.Key,
                    static group => group.ToList(),
                    StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The directory exists and therefore owns this search position. An
            // unreadable owner must stop ancestor fallback rather than silently
            // borrowing a potentially unrelated table from farther up the tree.
            return SkaCompressionTableResolution.InvalidOrAmbiguous;
        }

        (string Q, string T)? selected = null;
        var sawTableArtifact = false;
        foreach (var (qName, tName) in TableNames)
        {
            pathsByName.TryGetValue(qName, out var qMatches);
            pathsByName.TryGetValue(tName, out var tMatches);
            var qCount = qMatches?.Count ?? 0;
            var tCount = tMatches?.Count ?? 0;
            if (qCount == 0 && tCount == 0)
            {
                continue;
            }

            sawTableArtifact = true;
            if (qCount != 1 || tCount != 1 || selected is not null)
            {
                return SkaCompressionTableResolution.InvalidOrAmbiguous;
            }

            selected = (qMatches![0], tMatches![0]);
        }

        if (selected is not { } pair)
        {
            return sawTableArtifact
                ? SkaCompressionTableResolution.InvalidOrAmbiguous
                : SkaCompressionTableResolution.Absent;
        }

        try
        {
            var identity = TableFileIdentity.Capture(pair.Q, pair.T);
            var table = LoadUnchangedPair(identity);
            return table == null
                ? SkaCompressionTableResolution.InvalidOrAmbiguous
                : SkaCompressionTableResolution.Found(table);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return SkaCompressionTableResolution.InvalidOrAmbiguous;
        }
    }

    private static SkaCompressTable? LoadUnchangedPair(TableFileIdentity identity)
    {
        try
        {
            var table = SkaCompressTable.TryLoad(identity.QPath, identity.TranslationPath);
            return table != null && identity.MatchesCurrentFiles() ? table : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private readonly record struct TableFileIdentity(
        string QPath,
        long QLength,
        long QLastWriteUtcTicks,
        string TranslationPath,
        long TranslationLength,
        long TranslationLastWriteUtcTicks)
    {
        internal static TableFileIdentity Capture(string qPath, string tPath)
        {
            var q = Snapshot(qPath);
            var t = Snapshot(tPath);
            return new TableFileIdentity(
                q.Path, q.Length, q.LastWriteUtcTicks,
                t.Path, t.Length, t.LastWriteUtcTicks);
        }

        internal bool MatchesCurrentFiles()
        {
            var q = Snapshot(QPath);
            var t = Snapshot(TranslationPath);
            return q.Length == QLength
                   && q.LastWriteUtcTicks == QLastWriteUtcTicks
                   && t.Length == TranslationLength
                   && t.LastWriteUtcTicks == TranslationLastWriteUtcTicks;
        }

        private static FileSnapshot Snapshot(string path)
        {
            var fullPath = Path.GetFullPath(path);
            var info = new FileInfo(fullPath);
            info.Refresh();
            if (!info.Exists)
            {
                throw new IOException($"Compression table '{fullPath}' no longer exists.");
            }

            return new FileSnapshot(fullPath, info.Length, info.LastWriteTimeUtc.Ticks);
        }
    }

    private readonly record struct FileSnapshot(
        string Path,
        long Length,
        long LastWriteUtcTicks);
}
