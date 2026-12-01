// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Reads the exact Project 8 PSP script members from one source generation.</summary>
internal static class PspProject8ParkPackage
{
    internal const string ManifestPath = "scripts/game/levels.qb.psp";
    internal const string MenuPath = "scripts/game/menu/gamemenu_levelselect.qb.psp";
    private const string PackagePath = "pak/qb.pak.psp";
    private const long MaximumScriptBytes = 4 * 1024 * 1024;

    internal static (QbFile Manifest, QbFile Menu)? ReadScripts(PspRemixParkSources sources, CancellationToken token,
        string manifestPath = ManifestPath, string menuPath = MenuPath) =>
        Read(sources, true, token, manifestPath, menuPath) is { Menu: { } menu } files ? (files.Manifest, menu) : null;

    /// <summary>Raw level composition needs only the manifest, not a working frontend menu.</summary>
    internal static QbFile? ReadManifest(PspRemixParkSources sources, CancellationToken token) =>
        Read(sources, false, token)?.Manifest;

    internal static PspProject8ParkArtwork? ReadArtwork(PspRemixParkSources sources, CancellationToken token) =>
        PspProject8ParkArtwork.Create(sources, token);

    private static Scripts? Read(PspRemixParkSources sources, bool includeMenu, CancellationToken token,
        string manifestPath = ManifestPath, string menuPath = MenuPath)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (sources.FindFile(PackagePath) is { } package)
            {
                // A present original PAK/PAB is authoritative. A damaged or incomplete
                // pair cannot be completed from a separately extracted script generation.
                return ReadPackage(package, opened =>
                {
                    var first = ReadMember(opened, manifestPath, token);
                    var second = first != null && includeMenu ? ReadMember(opened, menuPath, token) : null;
                    return first != null && (!includeMenu || second != null) ? new Scripts(first, second) : null;
                }, token);
            }
            if (!sources.IsLoose)
            {
                return null;
            }
            var manifest = ReadExpanded(manifestPath);
            var menu = includeMenu ? ReadExpanded(menuPath) : null;
            return manifest != null && (!includeMenu || menu != null) ? new Scripts(manifest, menu) : null;

            QbFile? ReadExpanded(string path)
            {
                if (sources.FindFile("pak/qb.pak/" + path) is not { } source)
                {
                    return null;
                }
                using var stream = source.OpenRead(token);
                return Parse(stream, path, token, allowBigEndianSize: true);
            }
        }
        catch (Exception failure) when (PspRemixParkSources.OptionalFailure(failure))
        {
            return null;
        }
    }

    /// <summary>
    ///     Borrows the caller's physical/member source and owns only its opened PAK.
    ///     The callback must return detached data, published after clean retirement.
    ///     Read/cancellation failures retain any failed cleanup owner on the original exception.
    /// </summary>
    internal static T? ReadPackage<T>(AssetSource source, Func<IArchiveFileSystem, T?> read, CancellationToken token)
        where T : class
    {
        token.ThrowIfCancellationRequested();
        if (!HasUniqueSource(source, token))
        {
            return null;
        }
        var package = source switch
        {
            FileSystemAssetSource file => ArchiveFileSystem.TryOpen(file.FileSystemPath),
            ArchiveAssetSource member => member.Backend.FileSystem.TryOpenNested(member.Entry, token),
            _ => null
        };
        if (package == null)
        {
            return null;
        }
#pragma warning disable CA2000 // Owner is retired before publication or retained on the original admission/cleanup failure.
        var owner = new MediaInputOwner(new ExploreArchiveOwner(package));
#pragma warning restore CA2000
        T? result;
        try
        {
            token.ThrowIfCancellationRequested();
            result = package.Type == ArchiveAssetType.Pak ? read(package) : null;
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [owner], nameof(PspProject8ParkPackage));
            throw;
        }
        try
        {
            AssetInputRetirement.RetireOwner(owner);
        }
        catch (Exception failure)
        {
            var pending = AssetInputRetirement.GetRetirement(failure, "PspProject8ParkPackage.Retirement",
                [[StreamingMediaProcess.RetirementDataKey]], []);
            failure.Data[StreamingMediaProcess.RetirementDataKey] = pending == null ? owner : new MediaInputOwner(pending, owner);
            throw;
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static bool HasUniqueSource(AssetSource source, CancellationToken token)
    {
        var companion = Path.GetFileName(PakArchive.GetPabPath(source.EntryName));
        if (source is ArchiveAssetSource archived)
        {
            var path = archived.Entry.FullName.Replace('\\', '/');
            var companionPath = string.IsNullOrEmpty(archived.Entry.Directory) ? companion
                : archived.Entry.Directory.Replace('\\', '/') + "/" + companion;
            var originals = 0;
            var companions = 0;
            foreach (var entry in archived.Backend.Entries)
            {
                token.ThrowIfCancellationRequested();
                var name = entry.FullName.Replace('\\', '/');
                if (name.Equals(path, StringComparison.OrdinalIgnoreCase))
                {
                    if (++originals != 1 || !ReferenceEquals(entry, archived.Entry))
                    {
                        return false;
                    }
                }
                if (name.Equals(companionPath, StringComparison.OrdinalIgnoreCase) && ++companions > 1)
                {
                    return false;
                }
                if ((name.Equals(path, StringComparison.OrdinalIgnoreCase) || name.Equals(companionPath, StringComparison.OrdinalIgnoreCase)) &&
                    archived.Backend.Type == ArchiveAssetType.Wad && entry.IsCompressed)
                {
                    return false;
                }
            }
            return originals == 1;
        }
        if (source is not FileSystemAssetSource file || Path.GetDirectoryName(Path.GetFullPath(file.FileSystemPath)) is not { } directory)
        {
            return false;
        }
        if (FileSystemAssetSource.FindRelativeFile(directory, source.EntryName) is null)
        {
            return false;
        }
        var matches = Directory.EnumerateFiles(directory).Where(path =>
            Path.GetFileName(path).Equals(companion, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        token.ThrowIfCancellationRequested();
        return matches.Length == 0 || matches.Length == 1 && (File.GetAttributes(matches[0]) & FileAttributes.ReparsePoint) == 0;
    }

    internal static QbFile? ReadMember(IArchiveFileSystem package, string path, CancellationToken token,
        string type = ".qb", uint? assetKey = null)
    {
        var key = assetKey ?? Key.HashLower(path.Replace('/', '\\'));
        var typeKey = Key.HashLower(type);
        ArchiveEntry? found = null;
        foreach (var entry in package.Entries)
        {
            token.ThrowIfCancellationRequested();
            var samePath = entry.FullName.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase);
            if (entry.PakAssetChecksum != key && !samePath)
            {
                continue;
            }
            if (found != null || !samePath || entry.PakAssetChecksum != key ||
                entry.PakTypeHash != typeKey || entry.Size is < 28 or > MaximumScriptBytes)
            {
                return null;
            }
            found = entry;
        }
        if (found == null)
        {
            return null;
        }
        // The archive filesystem owns and bounds the actual same-owner PAB when present.
        using var stream = package.OpenRead(found, token);
        return Parse(stream, path, token);
    }

    private static QbFile? Parse(Stream stream, string path, CancellationToken token, bool allowBigEndianSize = false)
    {
        token.ThrowIfCancellationRequested();
        return stream.Length is >= 28 and <= MaximumScriptBytes &&
            PspLevelCompositionManifest.HasSectionedEnvelope(stream, token, allowBigEndianSize)
            ? QbFile.Parse(stream, path, token) : null;
    }

    private sealed record Scripts(QbFile Manifest, QbFile? Menu);
}
