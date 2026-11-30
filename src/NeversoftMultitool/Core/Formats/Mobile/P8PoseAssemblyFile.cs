using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Source-registered P8 poses and body assets for one selected-phase render.</summary>
public sealed class P8PoseAssemblyFile
{
    private P8PoseAssemblyFile(P8PoseData poses, P8BodyData body, P8PoseProfile poseProfile,
        P8PoseAssemblyProfile profile, IReadOnlyList<P8AssemblyResource> resources)
    {
        Poses = poses;
        Body = body;
        PoseProfile = poseProfile;
        Profile = profile;
        Resources = resources;
    }

    public P8PoseData Poses { get; }
    public P8BodyData Body { get; }
    public P8PoseProfile PoseProfile { get; }
    public P8PoseAssemblyProfile Profile { get; }
    public IReadOnlyList<P8AssemblyResource> Resources { get; }

    public static P8PoseAssemblyFile Read(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var jar = ArchiveFileSystem.TryOpen(path);
        if (jar?.Type != ArchiveAssetType.Jar)
        {
            throw Invalid("Expected an original P8 JAR");
        }

        var profiles = ReadProfiles(jar);
        return ReadResources(jar, profiles.Pose, profiles.Assembly, token);
    }

    internal static P8PoseAssemblyFile? TryRead(IArchiveFileSystem jar, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (jar.Type != ArchiveAssetType.Jar)
        {
            return null;
        }

        (P8PoseProfile Pose, P8PoseAssemblyProfile Assembly) profiles;
        try
        {
            profiles = ReadProfiles(jar);
        }
        catch (Exception failure) when ((failure is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException) &&
                                        ArchiveFileSystem.IsUnmarkedInputFailure(failure))
        {
            // Other handset titles can have the same canvas filename.
            return null;
        }

        return ReadResources(jar, profiles.Pose, profiles.Assembly, token);
    }

    private static (P8PoseProfile Pose, P8PoseAssemblyProfile Assembly) ReadProfiles(IArchiveFileSystem jar)
    {
        var canvases = jar.Entries.Where(entry => entry.FullName == "a.class").Take(2).ToArray();
        if (canvases.Length != 1 || canvases[0].Size > 2 * 1024 * 1024)
        {
            throw Invalid("Canvas is absent, duplicated or too large");
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(jar.ReadEntry(canvases[0])));
        return (P8PoseSourceProfile.Find(hash), P8PoseAssemblySourceProfile.Find(hash));
    }

    private static P8PoseAssemblyFile ReadResources(IArchiveFileSystem jar, P8PoseProfile poseProfile,
        P8PoseAssemblyProfile profile, CancellationToken token)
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
        long archiveBytes = 0, retainedBytes = 0;
        foreach (var entry in jar.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.Name.StartsWith("res", StringComparison.Ordinal) ||
                !entry.Name.EndsWith(".raw", StringComparison.Ordinal) ||
                entry.Name.Length < 7 ||
                entry.Name.AsSpan(3, entry.Name.Length - 7).ContainsAnyExceptInRange('0', '9'))
            {
                continue;
            }

            if (entry.Size > 16 * 1024 * 1024 || (archiveBytes += entry.Size) > 16 * 1024 * 1024)
            {
                throw Invalid("Resource archives exceed the byte budget");
            }

            using var archive = jar.TryOpenNested(entry, token);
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
                provenance.Add(id, new P8AssemblyResource(id, kinds[index], entry.FullName, resource.Offset,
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
            deltas.Select(delta => provenance[profile.ResourceBase + delta]).ToArray());
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("P8 pose assembly: " + message + ".");
    }
}
