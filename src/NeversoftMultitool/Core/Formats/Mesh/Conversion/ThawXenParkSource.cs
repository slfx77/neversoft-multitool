// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Slfx77.Multitool.Core.IO;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Joins a retail THAW Xenon park's main rigid scene to its own texture dictionary.</summary>
internal static class ThawXenParkSource
{
    // The gameplay WorldZones in scripts/game/levels.qb.xen; shops, transitions, menus and test worlds
    // also have geometry, but do not acquire a playable park identity through that shared suffix.
    private static readonly HashSet<string> Parks = new(StringComparer.OrdinalIgnoreCase)
    {
        "z_ho", "z_bh", "z_dt", "z_el", "z_sm", "z_oi", "z_lv", "z_sr", "z_sv", "z_sv2",
        "z_at", "z_ch", "z_dn", "z_ja", "z_ma", "z_ms", "z_sz"
    };

    private const uint SceneType = 0x7EA7357B; // THAW WorldZone level MDL record.
    private static readonly uint TextureType = QbChecksum.HashLower(".tex");
    private const string SceneSuffix = ".scn.mdl.xen";
    private const string BankSuffix = ".tex.tex.xen";

    /// <summary>Returns a filesystem source or a member borrowing the selected archive's existing lifetime.</summary>
    internal static AssetSource? TryResolve(AssetSource scene, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!scene.EntryName.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        try
        {
            return scene switch
            {
                ArchiveAssetSource archive when archive.Backend.Type == ArchiveAssetType.Pak => FromArchive(archive, token),
                FileSystemAssetSource file => FromExpanded(file, token),
                _ => null
            };
        }
        catch (Exception error) when (IsInputFailure(error))
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static ArchiveAssetSource? FromArchive(ArchiveAssetSource scene, CancellationToken token)
    {
        var container = scene.Backend.DisplayPath.Replace('\\', '/');
        var separator = container.LastIndexOf("::", StringComparison.Ordinal);
        var name = Path.GetFileName(separator < 0 ? container : container[(separator + 2)..]);
        const string suffix = ".pak.xen";
        if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || !Parks.Contains(name[..^suffix.Length]))
        {
            return null;
        }
        var pair = FindPair(scene.Backend.Entries, name[..^suffix.Length], token);
        return pair is { } owned && ReferenceEquals(scene.Entry, owned.Scene)
            ? new ArchiveAssetSource(scene.Backend, owned.Bank) : null;
    }

    private static AssetSource? FromExpanded(FileSystemAssetSource scene, CancellationToken token)
    {
        var selected = new FileInfo(scene.FileSystemPath);
        var memberFolder = selected.Directory;
        var package = memberFolder?.Parent?.Parent?.Parent;
        if (memberFolder is null || package?.Parent is not { } zone || !Parks.Contains(zone.Name) ||
            !package.Name.Equals(zone.Name + ".pak", StringComparison.OrdinalIgnoreCase) ||
            !memberFolder.Name.Equals(zone.Name, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(memberFolder.Parent?.Name, "worldzones", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(memberFolder.Parent?.Parent?.Name, "worlds", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var listing = FileSystemAssetSource.FindRelativeFile(zone.FullName, package.Name + ".xen");
        if (listing is null || !selected.Exists)
        {
            return null;
        }
        using var input = File.OpenRead(listing);
        using var prepared = new PakArchivePreparation(input, listing);
        prepared.Initialize(token);
        if (!prepared.IsArchive || FindPair(PakArchive.GetFileList(prepared), zone.Name, token) is not { } owned ||
            selected.Length != owned.Scene.Size || !IsExpandedMember(zone, package, owned.Scene, selected.FullName))
        {
            return null;
        }
        var bank = FileSystemAssetSource.FindRelativeFile(zone.FullName, package.Name + "/" + owned.Bank.FullName);
        if (bank is not null)
        {
            return new FileInfo(bank).Length == owned.Bank.Size ? new FileSystemAssetSource(bank) : null;
        }

        // An extracted main alone still has its original sibling in this very same PAK.
        // Detach that member before retiring the locally opened compressed archive.
        if (!PakArchive.TryResolveEntryData(owned.Bank, prepared.Data, null, out var data, out var position))
        {
            return null;
        }
        using var payload = new BorrowedReadOnlyRangeStream(data.GetPayloadStream(), position, owned.Bank.Size, token);
        var bytes = new byte[checked((int)owned.Bank.Size)];
        payload.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        return new BufferedAssetSource(listing + "::" + owned.Bank.FullName, owned.Bank.Name, bytes);
    }

    private static bool IsExpandedMember(DirectoryInfo zone, DirectoryInfo package, ArchiveEntry entry, string selected)
    {
        var actual = FileSystemAssetSource.FindRelativeFile(zone.FullName, package.Name + "/" + entry.FullName);
        return string.Equals(actual, selected, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static (ArchiveEntry Scene, ArchiveEntry Bank)? FindPair(IReadOnlyList<ArchiveEntry> entries, string zone,
        CancellationToken token)
    {
        var path = $@"worlds\worldzones\{zone}\{zone}";
        var sceneKey = QbChecksum.HashLower(path + ".scn");
        var bankKey = QbChecksum.HashLower(path + ".tex");
        ArchiveEntry? scene = null;
        ArchiveEntry? bank = null;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            // In these PAKs the embedded display path for the main and effects can collide.
            // The original resource keys and the main's parent link distinguish them.
            if (entry.PakAssetChecksum == sceneKey)
            {
                if (scene is not null || entry.PakParentChecksum != bankKey || !Matches(entry, zone, SceneSuffix, SceneType))
                {
                    return null;
                }
                scene = entry;
            }
            else if (entry.PakAssetChecksum == bankKey)
            {
                if (bank is not null || entry.PakParentChecksum != 0 || !Matches(entry, zone, BankSuffix, TextureType))
                {
                    return null;
                }
                bank = entry;
            }
        }
        return scene is not null && bank is not null ? (scene, bank) : null;
    }

    private static bool Matches(ArchiveEntry entry, string zone, string suffix, uint type)
    {
        var path = entry.FullName.Replace('\\', '/');
        var separator = path.LastIndexOf('/');
        return entry.PakTypeHash == type && !entry.InCompanion && entry.Size is > 0 and <= int.MaxValue &&
            separator > 0 && path[..separator].Equals($"worlds/worldzones/{zone}", StringComparison.OrdinalIgnoreCase) &&
            path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Decodes only an explicitly selected or source-qualified Xenon texture bank.</summary>
    internal static MeshChecksumTextureResolver? BuildTextureProvider(AssetSource bank, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var bytes = bank.ReadBytes();
            token.ThrowIfCancellationRequested();
            if (!NextGenTexFile.TryProbe(bytes, out var isPs3, out _) || isPs3)
            {
                return null;
            }
            var resolver = NextGenSkinTextures.FromDecoded(NextGenTexFile.Parse(bytes));
            token.ThrowIfCancellationRequested();
            return resolver;
        }
        catch (Exception error) when (IsInputFailure(error))
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static bool IsInputFailure(Exception error)
        => error is (IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException) &&
            ArchiveFileSystem.IsUnmarkedInputFailure(error);
}
