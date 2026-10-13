using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Exact class-gated PG graph and rider bindings from one original snapshot.</summary>
public sealed record PgAnimationFile(
    PgBodyFile Body,
    PgAnimationGraphData Graph,
    PgBodyResource Resource,
    PgAnimationSourceProfile Profile)
{
    public static PgAnimationFile Read(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is < 1 or > 16 * 1024 * 1024)
        {
            throw Invalid("Original JAR exceeds the byte budget.");
        }

        var snapshot = new byte[(int)input.Length];
        for (var cursor = 0; cursor < snapshot.Length;)
        {
            token.ThrowIfCancellationRequested();
            var count = input.Read(snapshot.AsSpan(cursor, Math.Min(65536, snapshot.Length - cursor)));
            if (count == 0)
            {
                throw Invalid("Original JAR ended during the bounded read.");
            }

            cursor += count;
        }

        token.ThrowIfCancellationRequested();
        if (input.ReadByte() != -1)
        {
            throw Invalid("Original JAR changed length during the bounded read.");
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(snapshot));
        var body = PgBodyFile.Read(path, token);
        if (body.Data.Package != hash || body.Profile == null)
        {
            throw Invalid("Graph and body source snapshots disagree.");
        }

        var profile = PgAnimationSourceProfiles.Find(body.Profile.SourceRevisionSha256);
        using var jar = JarArchiveFileSystem.Open(snapshot, path, path, 0, null);
        if (jar.Entries.Count > 4096)
        {
            throw Invalid("Original JAR entry count exceeds the budget.");
        }

        PgBodyResource? selected = null;
        var ids = new HashSet<int>();
        long archiveBytes = 0;
        foreach (var entry in jar.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!J2MeResourceArchive.IsResourceFileName(entry.Name))
            {
                continue;
            }

            if (entry.Size > 16 * 1024 * 1024 || (archiveBytes += entry.Size) > 16 * 1024 * 1024)
            {
                throw Invalid("Resource archives exceed their aggregate byte budget.");
            }

            using var archive = jar.TryOpenNested(entry, token);
            if (archive?.Type != ArchiveAssetType.J2meResource)
            {
                throw Invalid("Malformed resource archive.");
            }

            foreach (var resource in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (resource.Name.Length < 12 || !int.TryParse(resource.Name.AsSpan(9, 3), out var id) ||
                    id is < 0 or > 255 || !ids.Add(id))
                {
                    throw Invalid("Resource IDs are invalid or duplicated.");
                }

                if (id != profile.ResourceId)
                {
                    continue;
                }

                if (resource.Size is < 14 or > PgAnimationGraphFile.MaximumBytes)
                {
                    throw Invalid("Graph resource exceeds its byte budget.");
                }

                var raw = archive.ReadEntry(resource);
                selected = new PgBodyResource(id, entry.FullName, resource.Offset, raw.Length,
                    Convert.ToHexStringLower(SHA256.HashData(raw)), raw);
            }
        }

        if (selected == null)
        {
            throw Invalid("The source-selected graph resource is missing.");
        }

        var graph = PgAnimationGraphFile.Parse(selected.Bytes, body.Data, token);
        if (graph.Areas.Any(area => area.Scene >= profile.SceneCount))
        {
            throw Invalid("Graph area scene is outside the source-selected scene inventory.");
        }

        return new PgAnimationFile(body, graph, selected, profile);
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("PG graph: " + message);
    }
}
