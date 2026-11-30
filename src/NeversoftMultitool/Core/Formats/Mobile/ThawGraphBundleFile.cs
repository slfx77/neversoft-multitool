using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Source-profile-gated THAW resource graph table resolution.</summary>
public sealed class ThawGraphBundleFile
{
    private ThawGraphBundleFile(string profile, string loaderSha256, int languageCode,
        IReadOnlyList<int?> resourceKeys, IReadOnlyList<ThawGraphFile> graphs)
    {
        Profile = profile;
        LoaderSha256 = loaderSha256;
        LanguageCode = languageCode;
        ResourceKeys = resourceKeys;
        Graphs = graphs;
    }

    public string Profile { get; }
    public string LoaderSha256 { get; }
    public int LanguageCode { get; }
    public IReadOnlyList<int?> ResourceKeys { get; }
    public IReadOnlyList<ThawGraphFile> Graphs { get; }

    public static ThawGraphBundleFile Parse(byte[] joined, byte[] loaderClass, int languageCode = 7,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(joined);
        ArgumentNullException.ThrowIfNull(loaderClass);
        token.ThrowIfCancellationRequested();
        if (joined.Length > 64 * 1024 * 1024 || loaderClass.Length > 1024 * 1024)
        {
            throw Invalid("Bundle or loader class exceeds its input bound");
        }

        var loader = IdentifyLoader(loaderClass);
        if (languageCode is < 3 or > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(languageCode));
        }

        return ParseMembers(loader, JamdatArchive.GetFileList(joined),
            entry => joined.AsSpan(checked((int)entry.Offset), checked((int)entry.Size)).ToArray(),
            languageCode, token);
    }

    internal static ThawGraphBundleFile Parse(IArchiveFileSystem bundle, byte[] loaderClass, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bundle.Type != ArchiveAssetType.Jamdat)
        {
            throw Invalid("THAW graph resolution requires original JAMDAT member coordinates");
        }

        return ParseMembers(IdentifyLoader(loaderClass), bundle.Entries, bundle.ReadEntry, 7, token);
    }

    internal static (string Profile, string LoaderSha, int MemberCount) IdentifyLoader(byte[] loaderClass)
    {
        if (loaderClass.Length > 1024 * 1024)
        {
            throw Invalid("Loader class exceeds its input bound");
        }

        var sha = Convert.ToHexStringLower(SHA256.HashData(loaderClass));
        return sha switch
        {
            "01bde93501fb395c1a2278bcbc06240e409703350754be6bbd12b5d4550b632b" => ("1.2.67", sha, 42),
            "6fefd9d5c277118924b124f732bf14b484e2e6c6ed66f5e66d0ad520cd6d35ca" => ("1.0.83", sha, 41),
            _ => throw new NotSupportedException(
                "THAW graph resolution requires one of the two audited i.class SHA-256 profiles.")
        };
    }

    private static ThawGraphBundleFile ParseMembers((string Profile, string LoaderSha, int MemberCount) loader,
        IReadOnlyList<ArchiveEntry> entries, Func<ArchiveEntry, byte[]> readEntry, int languageCode, CancellationToken token)
    {
        if (entries.Count != loader.MemberCount)
        {
            throw Invalid("Graph count disagrees with the audited loader profile");
        }

        var (keys, dependencies) = ResourceMap(loader.MemberCount == 42, languageCode);
        var graphs = new ThawGraphFile?[entries.Count];
        var visiting = new HashSet<int>();
        long pixels = 0, pngBytes = 0, integers = 0, nodes = 0, references = 0, fields = 0;
        for (var index = 0; index < entries.Count; index++)
        {
            Load(index);
        }

        return new ThawGraphBundleFile(loader.Profile, loader.LoaderSha, languageCode, keys,
            graphs.Select(graph => graph!).ToArray());

        ThawGraphFile Load(int index)
        {
            token.ThrowIfCancellationRequested();
            if (graphs[index] is { } existing)
            {
                return existing;
            }

            if (!visiting.Add(index))
            {
                throw Invalid("External dependency cycle");
            }

            var tables = new List<ThawGraphExternalTable>();
            foreach (var member in dependencies.GetValueOrDefault(index, []))
            {
                tables.Add(new ThawGraphExternalTable(member, Load(member).RootObjects));
            }

            var data = readEntry(entries[index]);
            var graph = ThawGraphFile.ParseResolved(data, index, tables,
                Math.Max(1, checked(16 * 1024 * 1024 - (int)pixels)),
                Math.Max(1, checked(64 * 1024 * 1024 - (int)pngBytes)),
                Math.Max(1, checked(ThawGraphFile.MaximumIntegerElements - (int)integers)));
            if (!graph.Complete)
            {
                throw Invalid($"Member {index} did not close under the audited profile: {graph.UnsupportedReason}");
            }

            pixels += graph.Nodes.Sum(node => (long)node.Width * node.Height);
            pngBytes += graph.Nodes.Sum(node => (long)(node.Png?.Length ?? 0));
            integers += graph.Nodes.Sum(node => (long)(node.IntegerValues?.Length ?? 0));
            nodes += graph.Nodes.Count;
            references += graph.References.Count;
            fields += graph.Nodes.Sum(node => (long)node.NativeFields.Count);
            if (pixels > 16 * 1024 * 1024 || pngBytes > 64 * 1024 * 1024 ||
                integers > ThawGraphFile.MaximumIntegerElements ||
                nodes > ThawGraphFile.MaximumNodes || references > ThawGraphFile.MaximumNodes ||
                fields > ThawGraphFile.MaximumNodes)
            {
                throw Invalid("Resolved bundle exceeds the aggregate object/image/table budgets");
            }

            visiting.Remove(index);
            graphs[index] = graph;
            return graph;
        }
    }

    // i.a(byte,bool,l), with i.a(int,l)/i.b(int,l) caller tables. The native
    // selector is preserved without assigning guessed language names.
    private static (int?[] Keys, Dictionary<int, int[]> Dependencies) ResourceMap(bool newer, int language)
    {
        var ui = language switch
        {
            7 => 10,
            4 => newer ? 35 : 34,
            5 => newer ? 36 : 35,
            8 => newer ? 37 : 36,
            _ => newer ? 34 : 33
        };
        var game = language switch
        {
            7 => 11,
            4 => newer ? 39 : 38,
            5 => newer ? 40 : 39,
            8 => newer ? 41 : 40,
            _ => newer ? 38 : 37
        };
        var keys = new List<int?> { game, ui, 8, 4 };
        if (newer)
        {
            keys.Add(33);
        }

        keys.AddRange([
            9, 1, 2, 3, 22, null, 15, 16, 14, 17, 19, 18, 7, 12, 13,
            24, 25, 26, 27, 28, 29, 20, 21, 32, 23, 5, 6, 31, 0, 30
        ]);
        var dependencies = new Dictionary<int, int[]>
        {
            [2] = [3, 4],
            [9] = newer ? [ui, 33] : [ui],
            [22] = [3, 8, game],
            [16] = [3, 4, 9],
            [25] = [19],
            [27] = [19],
            [29] = [19],
            [30] = newer ? [3, 4, 8, 33] : [3, 4, 8]
        };
        foreach (var index in new[] { 7, 12, 13, 14, 15, 17, 20, 21, 31, 32 })
        {
            dependencies[index] = [3, 4, 8, 9, game];
        }

        return (keys.ToArray(), dependencies);
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("THAW graph resolution: " + message + ".");
    }
}
