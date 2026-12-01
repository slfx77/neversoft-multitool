// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Keeps each physical JAR and any distinct extracted level inputs found alongside it.</summary>
internal sealed class P8J2MeFolderLevels
{
    private readonly P8J2MeLevelCatalog _catalog = new();
    private readonly Dictionary<string, IReadOnlyList<HandsetLevel2DSource>> _extracted =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal IEnumerable<HandsetLevel2DSource> UnmatchedExtracted => _extracted.Values.SelectMany(rows => rows);

    internal void AddExtracted(string canvas, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(canvas))!;
        var levels = _catalog.ReadFolder(directory, token);
        if (levels.Count > 0)
        {
            _extracted.Add(directory, levels);
        }
    }

    internal static bool HasSceneInputs(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var entries = JarArchive.GetFileList(path);
            token.ThrowIfCancellationRequested();
            return entries.Any(entry => entry.FullName == "a.class") &&
                   entries.Any(entry => P8ScenePackage.IsBundle(entry.Name));
        }
        catch (Exception error) when (Unrecognized(error))
        {
            return false;
        }
    }

    internal IReadOnlyList<HandsetLevel2DSource> ReadPacked(ArchiveAssetBackend archive, CancellationToken token)
    {
        var levels = _catalog.ReadArchive(archive, token);
        if (levels.Count > 0 && _extracted.Count > 0)
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(archive.ArchivePath))!;
            foreach (var directory in new[] { parent, Path.Combine(parent, "Contents") })
            {
                if (_extracted.ContainsKey(directory) && MatchesExtracted(archive, directory, token))
                {
                    _extracted.Remove(directory);
                }
            }
        }
        return levels;
    }

    private static bool MatchesExtracted(ArchiveAssetBackend archive, string directory, CancellationToken token)
    {
        try
        {
            var files = Directory.EnumerateFiles(directory)
                .Where(path => IsSceneInput(Path.GetFileName(path)))
                .ToDictionary(path => Path.GetFileName(path), StringComparer.Ordinal);
            var members = archive.Entries.Where(entry => IsSceneInput(entry.Name)).ToArray();
            if (files.Count != members.Length)
            {
                return false;
            }
            var looseBytes = new byte[16384];
            var packedBytes = new byte[looseBytes.Length];
            foreach (var member in members)
            {
                token.ThrowIfCancellationRequested();
                if (!files.TryGetValue(member.FullName, out var path) || new FileInfo(path).Length != member.Size)
                {
                    return false;
                }
                using var loose = File.OpenRead(path);
                using var packed = archive.FileSystem.OpenRead(member, token);
                if (loose.Length != member.Size || packed.Length != member.Size)
                {
                    return false;
                }
                for (long remaining = member.Size; remaining > 0; remaining -= looseBytes.Length)
                {
                    token.ThrowIfCancellationRequested();
                    var count = (int)Math.Min(remaining, looseBytes.Length);
                    loose.ReadExactly(looseBytes.AsSpan(0, count));
                    packed.ReadExactly(packedBytes.AsSpan(0, count));
                    if (!looseBytes.AsSpan(0, count).SequenceEqual(packedBytes.AsSpan(0, count)))
                    {
                        return false;
                    }
                }
            }
            return true;
        }
        catch (Exception error) when (Unrecognized(error))
        {
            return false;
        }
    }

    private static bool IsSceneInput(string name) => name == "a.class" || P8ScenePackage.IsBundle(name);

    private static bool Unrecognized(Exception error) =>
        (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException) &&
        ArchiveFileSystem.IsUnmarkedInputFailure(error);
}
