using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Bounded original-class PG scene loading; raster authorization remains separate.</summary>
public sealed class PgSceneSource
{
    private const int MaximumPackageBytes = 16 * 1024 * 1024;

    private PgSceneSource(string packageSha256, PgSceneSourceProfile profile, PgSceneData data,
        IReadOnlyList<PgSceneSourceResource> resources)
    {
        PackageSha256 = packageSha256;
        Profile = profile;
        Data = data;
        Resources = resources;
    }

    public string PackageSha256 { get; }
    public PgSceneSourceProfile Profile { get; }
    public PgSceneData Data { get; }
    public IReadOnlyList<PgSceneSourceResource> Resources { get; }

    public bool IsKnownOriginalPackage =>
        Profile.OriginalPackageSha256s.Contains(PackageSha256, StringComparer.Ordinal);

    public static PgSceneSource Read(string path, CancellationToken token = default) =>
        Read(new FileSystemAssetSource(path), token);

    internal static PgSceneSource Read(AssetSource package, CancellationToken token)
    {
        var bytes = ReadPackage(package, token);
        var packageHash = Hash(bytes);
        using var jar = OpenPackage(package, bytes);
        if (jar.Entries.Count > 4096)
        {
            throw Invalid("Original JAR exceeds the entry budget");
        }

        var classes = new Dictionary<string, string>(StringComparer.Ordinal);
        long classBytes = 0;
        foreach (var entry in jar.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.FullName.EndsWith(".class", StringComparison.Ordinal))
            {
                continue;
            }

            if (classes.Count >= 64 || entry.Size > 2 * 1024 * 1024 || (classBytes += entry.Size) > 8 * 1024 * 1024)
            {
                throw Invalid("Class inventory exceeds supported count or byte bounds");
            }

            if (!classes.TryAdd(entry.FullName, Hash(jar.ReadEntry(entry))))
            {
                throw Invalid("Original class path is duplicated");
            }
        }

        var profile = PgSceneSourceProfiles.Find(classes);
        var resources = new Dictionary<int, byte[]>();
        var provenance = new Dictionary<int, PgSceneSourceResource>();
        long archiveBytes = 0, retainedBytes = 0;
        foreach (var entry in jar.Entries.Where(entry => IsResourceBundle(entry.Name)))
        {
            token.ThrowIfCancellationRequested();
            if (entry.Size > MaximumPackageBytes || (archiveBytes += entry.Size) > MaximumPackageBytes)
            {
                throw Invalid("Nested archives exceed the byte budget");
            }

            using var archive = jar.TryOpenNested(entry, token);
            if (archive?.Type != ArchiveAssetType.J2meResource)
            {
                throw Invalid("Malformed source resource archive");
            }

            foreach (var resource in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (!TryResourceId(resource, out var id) ||
                    id is < 0 or > 255 ||
                    resources.ContainsKey(id))
                {
                    throw Invalid("Resource IDs are invalid or duplicated");
                }

                if (resource.Size > 2 * 1024 * 1024 || (retainedBytes += resource.Size) > MaximumPackageBytes)
                {
                    throw Invalid("Resources exceed the retained byte budget");
                }

                var raw = archive.ReadEntry(resource);
                resources.Add(id, raw);
                provenance.Add(id,
                    new PgSceneSourceResource(id, entry.FullName, resource.Offset, raw.Length, Hash(raw)));
            }
        }

        var data = PgSceneData.Parse(resources, profile.Bindings, token);
        return new PgSceneSource(packageHash, profile, data,
            data.Resources.Select(resource => provenance[resource.ResourceId]).ToArray());
    }

    /// <summary>Identifies an audited original's area table without decoding its image banks.</summary>
    internal static (string PackageHash, int AreaCount)? ReadOriginalAreaIndex(AssetSource package,
        CancellationToken token)
    {
        var bytes = ReadPackage(package, token);
        var digest = Hash(bytes);
        if (PgSceneSourceProfiles.FindOriginal(digest) is not { } profile)
        {
            return null;
        }

        using var jar = OpenPackage(package, bytes);
        long resourceBytes = 0;
        foreach (var entry in jar.Entries.Where(entry => IsResourceBundle(entry.Name)))
        {
            token.ThrowIfCancellationRequested();
            if ((resourceBytes += entry.Size) > MaximumPackageBytes)
            {
                throw Invalid("Original resource archives exceed the byte budget");
            }

            var table = J2MeResourceArchive.GetFileList(jar.ReadEntry(entry));
            var matrix = table.FirstOrDefault(resource => TryResourceId(resource, out var id) &&
                id == profile.Bindings.MatrixResource);
            if (matrix is not null)
            {
                if (matrix.Size is not (9 * 24 or 12 * 24))
                {
                    throw Invalid("Area matrix must contain nine or twelve rows");
                }

                return (digest, (int)(matrix.Size / 24));
            }
        }

        throw Invalid("Original area matrix is missing");
    }

    internal static byte[] ReadPackage(AssetSource package, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(package);
        token.ThrowIfCancellationRequested();
        if (package is ArchiveAssetSource { Entry.Size: < 1 or > MaximumPackageBytes })
        {
            throw Invalid("Original JAR exceeds the 16 MiB byte budget");
        }

        // The digest and all parsed entries must come from the same bounded snapshot.
        using var file = package.OpenRead(token);
        if (file.Length is < 1 or > MaximumPackageBytes)
        {
            throw Invalid("Original JAR exceeds the 16 MiB byte budget");
        }

        var bytes = new byte[(int)file.Length];
        for (var cursor = 0; cursor < bytes.Length;)
        {
            token.ThrowIfCancellationRequested();
            var read = file.Read(bytes.AsSpan(cursor, Math.Min(65536, bytes.Length - cursor)));
            if (read == 0)
            {
                throw Invalid("Original JAR ended during its bounded read");
            }

            cursor += read;
        }

        token.ThrowIfCancellationRequested();
        if (file.ReadByte() != -1)
        {
            throw Invalid("Original JAR changed length during the bounded read");
        }
        return bytes;
    }

    internal static JarArchiveFileSystem OpenPackage(AssetSource package, byte[] bytes)
    {
        var container = package is ArchiveAssetSource member ? member.Backend.ArchivePath : package.DisplayName;
        return JarArchiveFileSystem.Open(bytes, package.DisplayName, container, 0, null);
    }

    private static bool IsResourceBundle(string name) =>
        name.Length >= 7 && name.StartsWith("res", StringComparison.Ordinal) &&
        name.EndsWith(".raw", StringComparison.Ordinal) &&
        !name.AsSpan(3, name.Length - 7).ContainsAnyExceptInRange('0', '9');

    private static bool TryResourceId(ArchiveEntry entry, out int id)
    {
        id = -1;
        return entry.Name.Length >= 12 && int.TryParse(entry.Name.AsSpan(9, 3), out id);
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("PG scene: " + message + ".");
    }
}
