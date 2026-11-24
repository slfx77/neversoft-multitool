// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>The authored startup node package for the Project 8 PSP Marseilles scene.</summary>
internal sealed record PspProject8LevelObjectsSource(
    AssetSource? ZonePackage, AssetSource SkyScene, AssetSource Manifest, string? ExpandedManifestPath, bool Network)
{
    private const string Zone = "z_ms";
    private const string DirectoryName = "worlds/worldzones/z_ms/";
    private const string Sky = "testlevel_sky";
    private const string ManifestMember = "scripts/game/levels.qb.psp";
    private const string NodesMember = DirectoryName + "z_ms.qb.psp";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    // The ordinary script package keys its full platform filename. The zone package
    // keys the platform-independent .qb path even though its stored type is .nqb.
    private static readonly uint ManifestAsset = Key.HashLower(@"scripts\game\levels.qb.psp");
    private static readonly uint NodesAsset = Key.HashLower(@"worlds\worldzones\z_ms\z_ms.qb");

    // Scene rows occur in both the expanded datap directory and the retail HED/WAD.
    // Discovery uses names only. Both QB payloads are read inside the caller's existing source lease.
    internal static PspProject8LevelObjectsSource? Locate(AssetSource level) =>
        LocateScene(level) is { ZonePackage: not null } objects ? objects : null;

    internal static PspProject8LevelObjectsSource? LocateScene(AssetSource level)
    {
        var network = Names.Equals(level.EntryName, Zone + "_net.psp_level");
        if (!network && !Names.Equals(level.EntryName, Zone + ".psp_level")) return null;
        try
        {
            if (level is FileSystemAssetSource file)
            {
                var path = Path.GetFullPath(file.FileSystemPath);
                var root = Directory.GetParent(path)?.Parent?.Parent?.Parent;
                if (root == null || !Names.Equals(root.Name, "datap")) return null;

                AssetSource? Find(string relative) =>
                    FileSystemAssetSource.FindRelativeFile(root.FullName, relative) is { } found
                        ? new FileSystemAssetSource(found) : null;

                if (!SameFile(Find(DirectoryName + level.EntryName)?.FileSystemPath, path)) return null;
                return LocatePackages(Find, network);
            }

            if (level is ArchiveAssetSource archived && archived.Backend.Type == ArchiveAssetType.Wad &&
                archived.Backend.FileSystem.Parent == null &&
                Names.Equals(Path.GetFileName(archived.Backend.ArchivePath), "datap.wad"))
            {
                AssetSource? Find(string relative)
                {
                    var matches = archived.Backend.FileSystem.FindAllByName(Path.GetFileName(relative))
                        .Where(entry => Names.Equals(entry.FullName.Replace('\\', '/'), relative)).Take(2).ToArray();
                    return matches is [{ IsCompressed: false, Size: > 0 } entry]
                        ? new ArchiveAssetSource(archived.Backend, entry) : null;
                }

                if (Find(DirectoryName + level.EntryName) is ArchiveAssetSource selected &&
                    ReferenceEquals(selected.Entry, archived.Entry))
                    return LocatePackages(Find, network);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or NotSupportedException)
        {
            return null;
        }
        return null;
    }

    private static PspProject8LevelObjectsSource? LocatePackages(Func<string, AssetSource?> find, bool network)
    {
        var zonePak = find(DirectoryName + (network ? "z_ms_net.pak.psp" : "z_ms.pak.psp"));
        var sky = find($"skies/{Sky}/{Sky}.psp_level");
        if (sky == null) return null;
        var expanded = find("pak/qb.pak/" + ManifestMember);
        var manifest = find("pak/qb.pak.psp") ?? expanded;
        return manifest == null ? null : new(zonePak, sky, manifest, expanded?.FileSystemPath, network);
    }

    internal static IReadOnlyDictionary<uint, PspRemixLevelNodes.Placement>? ReadPlacements(
        AssetSource level, PspLevelCompositionManifest.Resolved? composition, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Locate(level) is not { } owner) return null;
        if (composition != null)
        {
            // Loose level parsing normally already validated the generic loader and its zone wrapper.
            if (composition.Game != PspLevelCompositionManifest.Game.Project8 ||
                composition.IsNetworkVariant != owner.Network ||
                !SameFile(level.FileSystemPath, composition.LevelScenePath) ||
                !SameFile(owner.ExpandedManifestPath, composition.ManifestPath) ||
                !IsMarseilles(composition.ManifestEntry)) return null;
        }
        else if (owner.ReadManifestEntry(token) == null) return null;
        return owner.ReadStartupPlacements(token);
    }

    internal IReadOnlyDictionary<uint, PspRemixLevelNodes.Placement>? ReadStartupPlacements(CancellationToken token)
    {
        if (ZonePackage == null) return null;
        try
        {
            // The embedded .qb.psp filename has the original .nqb (node array) PAK type.
            return ParsePakMember(ZonePackage, NodesMember, ".nqb", NodesAsset,
                input => PspProject8LevelNodes.Read(input, Zone, token), token);
        }
        catch (Exception ex) when (ex.Data.Count == 0 &&
                                   ex is IOException or UnauthorizedAccessException or InvalidDataException
                                       or ArgumentException or NotSupportedException or OverflowException)
        {
            System.Diagnostics.Debug.WriteLine($"Unable to read PSP startup nodes from {ZonePackage.DisplayName}: {ex.Message}");
            return null;
        }
    }

    internal PspLevelCompositionManifest.Entry? ReadManifestEntry(CancellationToken token)
    {
        QbFile? ParseManifest(Stream input) => PspLevelCompositionManifest.HasSectionedEnvelope(input, token)
            ? QbFile.Parse(input, ManifestMember, token) : null;

        try
        {
            QbFile? qb;
            if (Names.Equals(Manifest.EntryName, "qb.pak.psp"))
                qb = ParsePakMember(Manifest, ManifestMember, ".qb", ManifestAsset, ParseManifest, token);
            else
            {
                using var input = Manifest.OpenRead(token);
                qb = ParseManifest(input);
            }
            if (qb == null || !PspLevelCompositionManifest.TryParse(qb, PspLevelCompositionManifest.Game.Project8,
                    out var entries, token)) return null;
            var matches = entries.Where(entry => Names.Equals(entry.LevelName, Zone)).Take(2).ToArray();
            return matches is [var selected] && IsMarseilles(selected) &&
                   PspLevelCompositionManifest.TryValidateEntryLoader(qb, selected) ? selected : null;
        }
        catch (Exception ex) when (ex.Data.Count == 0 &&
                                   ex is IOException or UnauthorizedAccessException or InvalidDataException
                                       or ArgumentException or NotSupportedException or OverflowException)
        {
            System.Diagnostics.Debug.WriteLine($"Unable to read PSP level ownership from {Manifest.DisplayName}: {ex.Message}");
            return null;
        }
    }

    private static bool IsMarseilles(PspLevelCompositionManifest.Entry entry) =>
        entry.IsStreamingLevel == true && Names.Equals(entry.LevelName, Zone) && Names.Equals(entry.SkyName, Sky) &&
        entry.OuterShellName == null && entry.StructureChecksum == Key.HashLower("Level_Z_MS") &&
        entry.LoadScriptChecksum == Key.HashLower("Load_Z_MS");

    private static T? ParsePakMember<T>(AssetSource source, string path, string type, uint assetKey,
        Func<Stream, T?> parse, CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        using var pak = source switch
        {
            FileSystemAssetSource file => ArchiveFileSystem.TryOpen(file.FileSystemPath),
            ArchiveAssetSource parent => parent.Backend.FileSystem.TryOpenNested(parent.Entry, token),
            _ => null
        };
        if (pak is not { Type: ArchiveAssetType.Pak }) return null;
        var typeKey = Key.HashLower(type);
        var matches = pak.Entries.Where(item => item.PakAssetChecksum == assetKey && item.PakTypeHash == typeKey)
            .Take(2).ToArray();
        if (matches is not [{ InCompanion: false, Size: >= 28 } entry] ||
            !Names.Equals(entry.FullName.Replace('\\', '/'), path)) return null;
        token.ThrowIfCancellationRequested();
        using var input = pak.OpenRead(entry, token);
        return parse(input);
    }

    private static bool SameFile(string? candidate, string original) =>
        candidate != null && Path.GetFullPath(candidate).Equals(Path.GetFullPath(original),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
