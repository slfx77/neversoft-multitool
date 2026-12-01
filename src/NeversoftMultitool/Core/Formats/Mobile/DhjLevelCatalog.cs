// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Owns a qualified Downhill Jam J2ME package and its named authored tracks.</summary>
/// <remarks>Use each catalog from one operation at a time. Read source inputs after building the selected track.</remarks>
internal sealed class DhjLevelCatalog : IDisposable
{
    private const string TrackDirectory = "data/3d";
    private const int MaximumTracks = 64;
    private const string ProfileMarker = "bi.class";

    private static readonly IReadOnlyDictionary<string, string> SourceProfile =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProfileMarker] = "0f37158b605c700276b24fc14acc64ef958b853d74a4f49887770f0e2b059d03",
            ["bu.class"] = "122cb4071cf21b5953c3ce155b559f89f0566cff4e40102e2348f14748583420",
            ["ct.class"] = "bdd966fcfeefe6e8ec754b87d89343c66d25d17146dfd1d0eef4a532b68a4074",
            ["am.class"] = "31ebbe5ab9c070ea3d106c4ebb76439a474b5994b66908590a5e248c708af628",
            ["f.class"] = "dd32b22713cc1fd593e873f9e78411fa9c754ae956926e01d947cf9b8e42fadf",
            ["bk.class"] = "f719d3ddf02f148c7e7272e94e508763aadb1bb9599eeae4c03c710a00c615cd",
            ["af.class"] = "6802336e6c22da8c2c03ae4bda54add8a4377838d07e63f0a2639d5cc0aaa8b5",
            ["da.class"] = "d72f985a07147f879fbc0366c3ae5241055942fbfcd14ee537e14f41061ad628"
        };

    private readonly string _sourcePath;
    private readonly Func<string, CancellationToken, byte[]?> _read;
    private readonly ZipArchive? _archive;
    private bool _disposed;

    private DhjLevelCatalog(string sourcePath, IReadOnlyList<string> tracks, IEnumerable<string> sourceInputs,
        Func<string, CancellationToken, byte[]?> read, ZipArchive? archive)
    {
        _sourcePath = sourcePath;
        _read = read;
        _archive = archive;
        Tracks = tracks;
        SourceInputs = sourceInputs;
    }

    internal IReadOnlyList<string> Tracks { get; }

    internal static bool MatchesTrack(string member, string selection) =>
        member.Equals(selection, StringComparison.OrdinalIgnoreCase) ||
        Path.GetFileName(member).Equals(selection, StringComparison.OrdinalIgnoreCase) ||
        Path.GetFileNameWithoutExtension(member).Equals(selection, StringComparison.OrdinalIgnoreCase);

    /// <summary>The original JAR or paths read from the extracted package, for export alias checks.</summary>
    internal IEnumerable<string> SourceInputs { get; }

    internal static DhjLevelCatalog? TryOpen(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        if (File.Exists(path) && Path.GetExtension(path).Equals(".jar", StringComparison.OrdinalIgnoreCase))
        {
            return TryOpenJar(path, token);
        }

        var root = File.Exists(Path.Combine(path, ProfileMarker)) ? path : Path.Combine(path, "Contents");
        var directory = Path.Combine(root, TrackDirectory);
        if (!File.Exists(Path.Combine(root, ProfileMarker)) || !Directory.Exists(directory))
        {
            return null;
        }

        var sources = new HashSet<string>(StringComparer.Ordinal);
        var members = Directory.EnumerateFiles(directory, "*.track")
            .Select(file => TrackDirectory + "/" + Path.GetFileName(file));
        return Qualify(root, members, sources, ReadFile, null, token);

        byte[]? ReadFile(string member, CancellationToken readToken)
        {
            readToken.ThrowIfCancellationRequested();
            var file = GetLoosePath(root, member);
            if (!File.Exists(file))
            {
                return null;
            }
            sources.Add(file);
            using var stream = File.OpenRead(file);
            return SourceFileRead.ReadToEndBytes(stream, DhjTrackFile.MaximumBytes, readToken);
        }
    }

    internal DhjSceneGeometryWriter.Result Build(string member, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        EnsureTrack(member);
        var data = _read(member, token) ?? throw new FileNotFoundException(member);
        var track = DhjTrackFile.Parse(data, token);
        return DhjSceneGeometryWriter.Build(track, Path.GetFileNameWithoutExtension(member),
            resource => _read(resource, token), token);
    }

    internal string GetPhysicalSourcePath(string member)
    {
        EnsureTrack(member);
        return _archive is null ? GetLoosePath(_sourcePath, member) : _sourcePath;
    }

    private void EnsureTrack(string member)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Tracks.Contains(member, StringComparer.Ordinal))
        {
            throw new FileNotFoundException("Missing selected track", member);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _archive?.Dispose();
        _disposed = true;
    }

    internal static Dictionary<string, string> ValidateSourceProfile(Func<string, byte[]?> read)
    {
        var classes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var profile in SourceProfile)
        {
            var bytes = read(profile.Key) ?? throw new FileNotFoundException("Missing source-profile class", profile.Key);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (hash != profile.Value)
            {
                throw new InvalidDataException($"Unsupported DHJ source revision: {profile.Key}");
            }
            classes.Add(profile.Key, hash);
        }
        return classes;
    }

    private static DhjLevelCatalog? TryOpenJar(string path, CancellationToken token)
    {
#pragma warning disable CA2000 // The returned catalog owns the archive. The finally block retires it on every other path.
        var archive = ZipFile.OpenRead(path);
#pragma warning restore CA2000
        DhjLevelCatalog? catalog = null;
        try
        {
            var members = JarArchive.GetFileList(archive).ToDictionary(entry => entry.FullName, StringComparer.Ordinal);
            token.ThrowIfCancellationRequested();
            if (!members.ContainsKey(ProfileMarker))
            {
                return null;
            }
            catalog = Qualify(path, members.Keys.Where(IsTrack), [path], ReadArchiveMember, archive, token);
            return catalog;

            byte[]? ReadArchiveMember(string member, CancellationToken readToken)
            {
                readToken.ThrowIfCancellationRequested();
                if (!members.TryGetValue(member, out var entry))
                {
                    return null;
                }
                if (entry.Size > DhjTrackFile.MaximumBytes)
                {
                    throw new InvalidDataException("DHJ scene member exceeds four MiB");
                }
                return JarArchive.ReadEntry(archive, entry, readToken);
            }
        }
        finally
        {
            if (catalog is null)
            {
                archive.Dispose();
            }
        }
    }

    private static bool IsTrack(string member) =>
        member.StartsWith(TrackDirectory + "/", StringComparison.Ordinal) &&
        member.IndexOf('/', TrackDirectory.Length + 1) < 0 &&
        member.EndsWith(".track", StringComparison.OrdinalIgnoreCase);

    private static string GetLoosePath(string root, string member) =>
        ArchiveExtractionPath.GetContainedPath(root, member, "DHJ scene source");

    private static DhjLevelCatalog? Qualify(string sourcePath, IEnumerable<string> members, IEnumerable<string> sources,
        Func<string, CancellationToken, byte[]?> readMember, ZipArchive? archive, CancellationToken token)
    {
        var menu = members.Take(MaximumTracks + 1).Order(StringComparer.Ordinal).ToArray();
        token.ThrowIfCancellationRequested();
        if (menu.Length == 0)
        {
            return null;
        }
        if (menu.Length > MaximumTracks)
        {
            throw new InvalidDataException("Expected at most 64 Downhill Jam tracks.");
        }
        ValidateSourceProfile(member => readMember(member, token));
        token.ThrowIfCancellationRequested();
        return new DhjLevelCatalog(sourcePath, menu, sources, readMember, archive);
    }
}
