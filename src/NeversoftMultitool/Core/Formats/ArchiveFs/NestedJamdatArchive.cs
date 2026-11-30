using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>Builds THAW's joined member coordinates from sibling occurrences in one JAR directory.</summary>
internal static class NestedJamdatArchive
{
    internal static CapturedArchiveFileSystem Open(JarArchiveFileSystem parent, ZipArchive jar, ArchiveEntry primary,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Probe a bounded original game.0 before committing any space for companions.
        if (!JamdatArchive.IsFirstChunk(primary.Name) || primary.Size is < 9 or > 16384 || !parent.Entries.Contains(primary))
            throw new InvalidDataException("Invalid primary JAMDAT chunk.");
        var first = JarArchive.ReadEntry(jar, primary, token);
        var (stride, length) = JamdatArchive.ReadHeader(first);
        var chunks = new ArchiveEntry[(length + stride - 1) / stride];
        var found = 0;
        foreach (var entry in parent.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!string.Equals(entry.Directory, primary.Directory, StringComparison.Ordinal))
                continue;
            var index = JamdatArchive.GetChunkIndex(entry.Name, chunks.Length);
            if (index < 0) continue;
            if (chunks[index] is not null || entry.Size != Math.Min(stride, length - index * stride))
                throw new InvalidDataException($"Duplicate or incorrectly sized JAMDAT companion {entry.FullName}.");
            chunks[index] = entry;
            found++;
        }
        if (found != chunks.Length || !ReferenceEquals(primary, chunks[0]))
            throw new InvalidDataException("Missing JAMDAT companion in the selected JAR directory.");

        // One private seekable file survives retirement of the parent. Every compressed occurrence is
        // validated as it is copied; managed staging is bounded independently of the joined length.
        var snapshot = SeekableInputSnapshot.CreateGenerated((output, copyToken) =>
        {
            output.Write(first);
            for (var i = 1; i < chunks.Length; i++)
                JarArchive.CopyEntry(jar, chunks[i], output, copyToken);
        }, length, token);
        var owner = new MediaInputOwner(new ExploreArchiveOwner(snapshot));
        try
        {
            var entries = JamdatArchive.GetFileList(snapshot.Stream, token);
            token.ThrowIfCancellationRequested();
            return new CapturedArchiveFileSystem(parent, primary, ArchiveAssetType.Jamdat, entries, snapshot.Stream, owner);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [owner], "NestedJamdatArchive.Input");
            throw;
        }
    }
}
