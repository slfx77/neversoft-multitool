// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Exact paths from one extracted PSP datap tree or one caller-retained WAD.</summary>
internal sealed class PspRemixParkSources
{
    private readonly string? _root;
    private readonly ArchiveAssetBackend? _wad;
    private readonly Dictionary<string, Scene?> _scenes = new(StringComparer.OrdinalIgnoreCase);

    internal PspRemixParkSources(string root) => _root = root;
    internal PspRemixParkSources(ArchiveAssetBackend wad) => _wad = wad;

    internal bool IsLoose => _root is not null;
    internal sealed record Scene(AssetSource Source, IReadOnlyList<ArchiveEntry> Occurrences);

    internal static bool IsDisc(ArchiveAssetBackend wad) => wad.Type == ArchiveAssetType.Wad &&
        wad.FileSystem.Parent is null && Path.GetFileName(wad.ArchivePath).Equals(PspRemixParkPaths.Disc, StringComparison.OrdinalIgnoreCase);

    internal AssetSource? FindFile(string relative)
    {
        if (_wad is null)
        {
            return FileSystemAssetSource.FindRelativeFile(_root!, relative) is { } path ? new FileSystemAssetSource(path) : null;
        }
        var entries = ExactMembers(relative);
        return entries switch
        {
            [] => null,
            [{ IsCompressed: false, Size: > 0 } member] => new ArchiveAssetSource(_wad, member),
            _ => throw new InvalidDataException($"Ambiguous or unavailable PSP WAD member {relative}.")
        };
    }

    internal Scene? FindScene(string name, bool network, CancellationToken token,
        PspLevelCompositionManifest.Game game = PspLevelCompositionManifest.Game.Thug2Remix, bool sky = false)
    {
        var directory = (game, sky) switch
        {
            (PspLevelCompositionManifest.Game.Thug2Remix, _) => "levels",
            (_, true) => "skies",
            _ => "worlds/worldzones"
        };
        var relative = $"{directory}/{name}/{name}{(network ? "_net" : string.Empty)}{PspLevelFile.Suffix}";
        if (_scenes.TryGetValue(relative, out var known))
        {
            return known;
        }
        var found = FindScene(relative, token);
        _scenes.Add(relative, found);
        return found;
    }

    private Scene? FindScene(string relative, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_wad is null)
        {
            return FindFile(relative) is { FileSystemPath: { } path } file && new FileInfo(path).Length > 0
                ? new(file, []) : null;
        }
        var members = ExactMembers(relative);
        if (members.Length == 0 || members.Any(entry => entry.IsCompressed || entry.Size <= 0 || entry.Size != members[0].Size))
        {
            return null;
        }
        // Each original GE container occurs twice in the retail HED. Keep both real entries.
        // Only a selected named park needs to compare their bytes.
        return new(new ArchiveAssetSource(_wad, members[0]), members);
    }

    internal static bool HasIdenticalCopies(AssetSource? first, IReadOnlyList<ArchiveEntry> occurrences,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (occurrences.Count < 2)
        {
            return true;
        }
        if (first is not ArchiveAssetSource source || !ReferenceEquals(source.Entry, occurrences[0]))
        {
            return false;
        }
        foreach (var entry in occurrences.Skip(1))
        {
            token.ThrowIfCancellationRequested();
            if (entry.Size != source.Entry.Size || entry.Offset != source.Entry.Offset &&
                !Thps3Ps2ParkContent.Matches(source, new ArchiveAssetSource(source.Backend, entry), token))
            {
                return false;
            }
        }
        return true;
    }

    private ArchiveEntry[] ExactMembers(string path)
    {
        var basename = path[(path.LastIndexOf('/') + 1)..];
        return _wad!.FileSystem.FindAllByName(basename)
            .Where(entry => entry.FullName.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    // Retail QBs are below 100 KiB and the sprite PRE is below 90 KiB. Avoid reading an
    // arbitrary substituted WAD entry as a script or an image package.
    internal static byte[] ReadSmall(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = source.OpenRead(token);
        if (stream.Length is <= 0 or > 4 * 1024 * 1024)
        {
            throw new InvalidDataException($"Invalid Remix metadata size for {source.EntryName}.");
        }
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        return bytes;
    }

    internal QbFile? ReadQb(string path, CancellationToken token)
    {
        if (FindFile(path) is not { } file)
        {
            return null;
        }
        var bytes = ReadSmall(file, token);
        if (bytes[^1] != (byte)QbTokenType.EndOfFile)
        {
            return null;
        }
        var qb = QbFile.ParseLegacyFastBranches(bytes, file.EntryName);
        token.ThrowIfCancellationRequested();
        return qb.Tokens.Count > 0 && qb.Tokens[^1].Type == QbTokenType.EndOfFile &&
            !qb.Tokens.Take(qb.Tokens.Count - 1).Any(t => t.Type == QbTokenType.EndOfFile) ? qb : null;
    }

    internal static bool OptionalFailure(Exception error) =>
        error is (IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or OverflowException or IndexOutOfRangeException or FormatException)
        && ArchiveFileSystem.IsUnmarkedInputFailure(error);
}
