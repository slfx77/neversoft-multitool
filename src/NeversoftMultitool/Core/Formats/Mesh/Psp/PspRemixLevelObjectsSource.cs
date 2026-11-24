// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>The original node QB used by both ordinary and network variants of a Remix park.</summary>
/// <remarks>Archive sources borrow the selected level's owner and must be read before its lease is released.</remarks>
internal sealed record PspRemixLevelObjectsSource(string LevelName, bool IsNetworkVariant, AssetSource NodeQb)
{
    private const string ManifestPath = "scripts/game/levels.qb";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// <summary>Checks the scene path and its two companions without reading or parsing any file contents.</summary>
    internal static bool IsCandidate(AssetSource level) =>
        Locate(level) is not null || PspProject8LevelObjectsSource.Locate(level) is not null;

    internal static PspLevelFile ParseLevel(byte[] data, AssetSource level, bool includeObjects,
        PspLevelCompositionManifest.Resolved? composition, CancellationToken token)
    {
        if (!includeObjects || !PspLevelFile.HasObjectRecords(data))
            return PspLevelFile.Parse(data);
        if (TryResolve(level, out var source, token, composition))
        {
            try
            {
                var placements = PspRemixLevelNodes.Read(source.NodeQb.ReadBytes(), source.LevelName,
                    source.IsNetworkVariant, token);
                return PspLevelFile.Parse(data, placements);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                            or ArgumentException or OverflowException or IndexOutOfRangeException)
            {
                System.Diagnostics.Debug.WriteLine($"Unable to load PSP startup objects from {source.NodeQb.EntryName}: {ex.Message}");
            }
        }
        var project8 = PspProject8LevelObjectsSource.ReadPlacements(level, composition, token);
        return PspLevelSceneSources.ParseWithStartupObjects(data, project8);
    }

    /// <summary>Requires the original Remix load script to select this unique park in its own levels.qb.</summary>
    internal static bool TryResolve(AssetSource level, [NotNullWhen(true)] out PspRemixLevelObjectsSource? result,
        CancellationToken cancellationToken = default, PspLevelCompositionManifest.Resolved? composition = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        result = null;
        if (Locate(level) is not { } located)
        {
            return false;
        }

        if (composition != null)
        {
            // The ordinary loose mesh conversion has already parsed and validated this exact manifest.
            if (composition.Game != PspLevelCompositionManifest.Game.Thug2Remix
                || composition.IsNetworkVariant != located.Context.IsNetworkVariant
                || !Names.Equals(composition.ManifestEntry.LevelName, located.Context.LevelName)
                || !SameFile(level.FileSystemPath, composition.LevelScenePath)
                || !SameFile(located.Manifest.FileSystemPath, composition.ManifestPath))
            {
                return false;
            }
        }
        else
        {
            try
            {
                var bytes = located.Manifest.ReadBytes();
                cancellationToken.ThrowIfCancellationRequested();
                if (bytes.Length == 0 || bytes[^1] != (byte)QbTokenType.EndOfFile)
                {
                    return false;
                }
                var qb = QbFile.ParseLegacyFastBranches(bytes, "levels.qb");
                if (!PspLevelCompositionManifest.TryParse(qb, PspLevelCompositionManifest.Game.Thug2Remix,
                        out var entries, cancellationToken))
                {
                    return false;
                }
                var matches = entries.Where(entry => Names.Equals(entry.LevelName, located.Context.LevelName))
                    .Take(2).ToArray();
                if (matches.Length != 1 || matches[0].LoadScriptChecksum is null
                    || !PspLevelCompositionManifest.TryValidateEntryLoader(qb, matches[0]))
                {
                    return false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                           or ArgumentException or OverflowException or IndexOutOfRangeException)
            {
                return false;
            }
        }

        result = located.Context;
        return true;
    }

    private static Located? Locate(AssetSource level)
    {
        try
        {
            return level switch
            {
                FileSystemAssetSource loose => LocateLoose(loose),
                ArchiveAssetSource member => LocateWad(member),
                _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            return null;
        }
    }

    private static Located? LocateLoose(FileSystemAssetSource level)
    {
        var path = Path.GetFullPath(level.FileSystemPath);
        var folder = Directory.GetParent(path);
        var levels = folder?.Parent;
        var datap = levels?.Parent;
        if (folder == null || levels == null || datap == null
            || !Names.Equals(levels.Name, "levels") || !Names.Equals(datap.Name, "datap")
            || !IsLevelFile(folder.Name, level.EntryName, out var network))
        {
            return null;
        }

        var scene = FileSystemAssetSource.FindRelativeFile(datap.FullName, $"levels/{folder.Name}/{level.EntryName}");
        if (!SameFile(scene, path))
        {
            return null;
        }
        var nodes = level.FindRelativeCompanionPath(folder.Name + ".qb");
        var manifest = FileSystemAssetSource.FindRelativeFile(datap.FullName, ManifestPath);
        return nodes == null || manifest == null ? null : new Located(
            new PspRemixLevelObjectsSource(folder.Name, network, new FileSystemAssetSource(nodes)),
            new FileSystemAssetSource(manifest));
    }

    private static Located? LocateWad(ArchiveAssetSource level)
    {
        var backend = level.Backend;
        if (backend.Type != ArchiveAssetType.Wad || backend.FileSystem.Parent != null
            || !Names.Equals(Path.GetFileName(backend.ArchivePath), "datap.wad"))
        {
            return null;
        }

        // The retail plaintext HED splits each entry into a basename and an owning directory.
        var path = AssetSource.NormalizeRelativeCompanionPath(level.Entry.FullName);
        var parts = path?.Split('/');
        if (parts is not { Length: 3 } || !Names.Equals(parts[0], "levels")
            || !IsLevelFile(parts[1], parts[2], out var network)
            || level.Entry is { IsCompressed: true } or { Size: <= 0 }
            || !backend.FileSystem.FindAllByName(parts[2]).Any(entry => ReferenceEquals(entry, level.Entry)))
        {
            return null;
        }

        var nodes = FindMember(backend, $"levels/{parts[1]}/{parts[1]}.qb");
        var manifest = FindMember(backend, ManifestPath);
        return nodes == null || manifest == null ? null : new Located(
            new PspRemixLevelObjectsSource(parts[1], network, new ArchiveAssetSource(backend, nodes)),
            new ArchiveAssetSource(backend, manifest));
    }

    private static bool IsLevelFile(string owner, string fileName, out bool network)
    {
        network = Names.Equals(fileName, owner + "_net" + PspLevelFile.Suffix);
        return !PspLevelFile.IsStandaloneSkyFileName(owner + PspLevelFile.Suffix)
               && (network || Names.Equals(fileName, owner + PspLevelFile.Suffix));
    }

    private static ArchiveEntry? FindMember(ArchiveAssetBackend backend, string path)
    {
        var basename = path[(path.LastIndexOf('/') + 1)..];
        var matches = backend.FileSystem.FindAllByName(basename)
            .Where(entry => Names.Equals(entry.FullName.Replace('\\', '/'), path)).Take(2).ToArray();
        // The THUG plaintext HED marks an external (NO_WAD) member with IsCompressed.
        return matches is [{ IsCompressed: false, Size: > 0 } usable] ? usable : null;
    }

    private static bool SameFile(string? left, string right) =>
        left != null && Path.GetFullPath(left).Equals(Path.GetFullPath(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private sealed record Located(PspRemixLevelObjectsSource Context, AssetSource Manifest);
}
