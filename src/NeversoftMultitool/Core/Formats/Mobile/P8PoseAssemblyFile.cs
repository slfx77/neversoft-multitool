using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Source-registered P8 poses and body assets for one selected-phase render.</summary>
public sealed class P8PoseAssemblyFile
{
    private const int MaximumCanvasBytes = 2 * 1024 * 1024;

    private P8PoseAssemblyFile(P8PoseData poses, P8BodyData body, P8PoseProfile poseProfile,
        P8PoseAssemblyProfile profile, IReadOnlyList<P8AssemblyResource> resources, string[] sourcePaths)
    {
        Poses = poses;
        Body = body;
        PoseProfile = poseProfile;
        Profile = profile;
        Resources = resources;
        SourcePaths = sourcePaths;
    }

    public P8PoseData Poses { get; }
    public P8BodyData Body { get; }
    public P8PoseProfile PoseProfile { get; }
    public P8PoseAssemblyProfile Profile { get; }
    public IReadOnlyList<P8AssemblyResource> Resources { get; }
    internal IReadOnlyList<string> SourcePaths { get; }

    public static P8PoseAssemblyFile Read(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var jar = ArchiveFileSystem.TryOpen(path);
        if (jar?.Type != ArchiveAssetType.Jar)
        {
            throw Invalid("Expected an original P8 JAR");
        }

        var backend = ArchiveAssetBackend.TryBorrowLegacy(jar)!;
        var profiles = ReadProfiles(FindCanvas(backend), token);
        return ReadResources(GetBundles(backend), profiles.Pose, profiles.Assembly, path, token);
    }

    internal static bool IsOriginal(AssetSource package, CancellationToken token) =>
        WithInputs(package, (canvas, _) => TryReadProfiles(canvas, token).HasValue, token);

    internal static P8PoseAssemblyFile? TryRead(AssetSource package, CancellationToken token) =>
        WithInputs<P8PoseAssemblyFile?>(package, (canvas, bundles) =>
        {
            if (TryReadProfiles(canvas, token) is not { } profiles)
            {
                return null;
            }

            var path = package is ArchiveAssetSource entry ? entry.Backend.ArchivePath : package.FileSystemPath!;
            return ReadResources(bundles, profiles.Pose, profiles.Assembly, path, token);
        }, token);

    private static T WithInputs<T>(AssetSource package, Func<AssetSource?, IEnumerable<AssetSource>, T> read,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (package is FileSystemAssetSource { FileSystemPath: { } path } && package.EntryName == "a.class")
        {
            return read(package, LooseBundles(path));
        }

        using var jar = OpenArchive(package, token);
        if (jar?.Type != ArchiveAssetType.Jar || ArchiveAssetBackend.TryBorrowLegacy(jar) is not { } backend)
        {
            return read(null, []);
        }

        return read(FindCanvas(backend), GetBundles(backend));
    }

    private static IEnumerable<AssetSource> LooseBundles(string canvas)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(canvas))!;
        foreach (var file in Directory.EnumerateFiles(root, "*.raw"))
        {
            if (P8ScenePackage.IsBundle(Path.GetFileName(file)))
            {
                yield return new FileSystemAssetSource(file);
            }
        }
    }

    private static IArchiveFileSystem? OpenArchive(AssetSource source, CancellationToken token) => source switch
    {
        ArchiveAssetSource member => member.Backend.FileSystem.TryOpenNested(member.Entry, token),
        { FileSystemPath: { } path } => ArchiveFileSystem.TryOpen(path),
        _ => null
    };

    private static AssetSource? FindCanvas(ArchiveAssetBackend archive)
    {
        var canvases = archive.Entries.Where(entry => entry.FullName == "a.class").Take(2).ToArray();
        return canvases is [var canvas] ? new ArchiveAssetSource(archive, canvas) : null;
    }

    private static IEnumerable<AssetSource> GetBundles(ArchiveAssetBackend archive) =>
        archive.Entries.Where(entry => P8ScenePackage.IsBundle(entry.Name))
            .Select(entry => new ArchiveAssetSource(archive, entry));

    private static (P8PoseProfile Pose, P8PoseAssemblyProfile Assembly)? TryReadProfiles(AssetSource? canvas,
        CancellationToken token)
    {
        try
        {
            return canvas is null ? null : ReadProfiles(canvas, token);
        }
        catch (Exception failure) when ((failure is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException) &&
                                        ArchiveFileSystem.IsUnmarkedInputFailure(failure))
        {
            // Other handset titles can have the same canvas filename.
            return null;
        }
    }

    private static (P8PoseProfile Pose, P8PoseAssemblyProfile Assembly) ReadProfiles(AssetSource? canvas,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (canvas is null or ArchiveAssetSource { Entry.Size: > MaximumCanvasBytes })
        {
            throw Invalid("Canvas is absent, duplicated or too large");
        }

        string hash;
        if (canvas is ArchiveAssetSource packed)
        {
            hash = Convert.ToHexStringLower(SHA256.HashData(packed.ReadBytes()));
        }
        else
        {
            using var stream = canvas.OpenRead(token);
            if (stream.Length > MaximumCanvasBytes)
            {
                throw Invalid("Canvas is absent, duplicated or too large");
            }
            hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        token.ThrowIfCancellationRequested();
        return (P8PoseSourceProfile.Find(hash), P8PoseAssemblySourceProfile.Find(hash));
    }

    private static P8PoseAssemblyFile ReadResources(IEnumerable<AssetSource> bundles, P8PoseProfile poseProfile,
        P8PoseAssemblyProfile profile, string path, CancellationToken token)
    {
        if (profile.ResourceBase != poseProfile.ResourceBase)
        {
            throw Invalid("Source resource profiles disagree");
        }

        int[] deltas = [-8, -7, -6, -5, -4, -3, -2, -1, 0, 1, 2, 3, 4];
        string[] kinds =
        [
            "hierarchy", "maximum-lengths", "body-lookup", "body-metrics", "poses", "clip-offsets", "clips",
            "body-atlases",
            "level-0-paths", "level-1-paths", "level-2-paths", "level-3-paths", "level-4-paths"
        ];
        var resources = new Dictionary<int, byte[]>();
        var provenance = new Dictionary<int, P8AssemblyResource>();
        var ids = new HashSet<int>();
        var sourcePaths = new List<string> { Path.GetFullPath(path) };
        long archiveBytes = 0, retainedBytes = 0;
        foreach (var bundle in bundles)
        {
            token.ThrowIfCancellationRequested();
            var size = bundle is ArchiveAssetSource member ? member.Entry.Size : new FileInfo(bundle.FileSystemPath!).Length;
            if (size > 16 * 1024 * 1024 || (archiveBytes += size) > 16 * 1024 * 1024)
            {
                throw Invalid("Resource archives exceed the byte budget");
            }

            if (bundle.FileSystemPath is { } loosePath)
            {
                sourcePaths.Add(Path.GetFullPath(loosePath));
            }
            var bundleName = bundle is ArchiveAssetSource entry ? entry.Entry.FullName : bundle.EntryName;
            using var archive = OpenArchive(bundle, token);
            if (archive?.Type != ArchiveAssetType.J2meResource)
            {
                throw Invalid("Malformed resource archive");
            }

            foreach (var resource in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (resource.Name.Length < 12 || !int.TryParse(resource.Name.AsSpan(9, 3), out var id) ||
                    id is < 0 or > 255 || !ids.Add(id))
                {
                    throw Invalid("Resource IDs are invalid or duplicated");
                }

                var index = Array.IndexOf(deltas, id - profile.ResourceBase);
                if (index == -1)
                {
                    continue;
                }

                var maximum = deltas[index] is -6 or -5 or -1 ? 2 * 1024 * 1024 : 262144;
                if (resource.Size > maximum || (retainedBytes += resource.Size) > 8 * 1024 * 1024)
                {
                    throw Invalid("Selected resources exceed the byte budget");
                }

                var bytes = archive.ReadEntry(resource);
                resources.Add(id, bytes);
                provenance.Add(id, new P8AssemblyResource(id, kinds[index], bundleName, resource.Offset,
                    bytes.Length,
                    Convert.ToHexStringLower(SHA256.HashData(bytes))));
            }
        }

        byte[] Required(int delta)
        {
            return resources.TryGetValue(profile.ResourceBase + delta, out var bytes)
                ? bytes
                : throw Invalid($"Resource {profile.ResourceBase + delta} is missing");
        }

        foreach (var delta in deltas)
        {
            _ = Required(delta);
        }

        var poses = P8PoseFile.Parse(resources, profile.ResourceBase, poseProfile.AngleBitWidth, poseProfile.FrameBytes,
            token).Data;
        poses = poses with
        {
            Resources = poses.Resources.Select(resource => resource with
            {
                Archive = provenance[resource.Id].Archive,
                ArchiveOffset = provenance[resource.Id].ArchiveOffset
            }).ToArray()
        };
        var body = P8BodyFile.Parse(Required(-6), Required(-5), Required(-1), profile.ResourceBase, profile.CacheMode,
            token).Data;
        return new P8PoseAssemblyFile(poses, body, poseProfile, profile,
            deltas.Select(delta => provenance[profile.ResourceBase + delta]).ToArray(), sourcePaths.ToArray());
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("P8 pose assembly: " + message + ".");
    }
}
