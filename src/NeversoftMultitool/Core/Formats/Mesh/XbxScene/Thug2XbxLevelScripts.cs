// SPDX-License-Identifier: 0BSD
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Qb;
using Layout = NeversoftMultitool.Core.Formats.Mesh.XbxScene.Thug2XbxLevelManifest.Layout;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>The two shipping scripts that identify a THUG2 scene layout and define its playable menu.</summary>
internal sealed class Thug2XbxLevelScripts
{
    private sealed record Profile(Layout Layout, string Label, int LevelsLength, string LevelsHash,
        int MenuLength, string MenuHash);

    private static readonly Profile[] Releases =
    [
        new(Layout.XboxExtractedPre, "thug2_xbox_final_extracted_pre",
            40_602, "573DE1EFBA93FC5A88EC34E25979745B77F2E62FE9FD4E6C7DD60A846042656F",
            56_196, "646DCAD2D372576BF363749178C71F3515B9FDE94ACEC220C8246E724D07AE17"),
        new(Layout.WindowsExtractedPre, "thug2_windows_final_extracted_pre",
            39_707, "05FD27EB295BA535CF46CCA8CCF890C2388EF1FA4C7294DBC9F4703EEDE379D8",
            55_991, "687A49F5E2B0A6ED0DCEC13D3D17136DE983D174F0F69A692F15368B672B4CDC"),
        new(Layout.WindowsDirect, "thug2_windows_final_direct",
            40_644, "3E684EF9220C88E727B4FD73D2BC9FC438085094B8384C19891C8376C45B3FF5",
            56_287, "E7AA225C4A85F64953519DCD27FECBDDBBD9E404809DB340E2C250A770F62295")
    ];

    private readonly byte[] _levels;
    private readonly byte[] _menu;
    internal Layout SourceLayout { get; }
    internal string BuildLabel { get; }
    internal string LevelsPath { get; }
    internal string MenuPath { get; }

    private Thug2XbxLevelScripts(Profile profile, string levelsPath, string menuPath, byte[] levels, byte[] menu)
    {
        SourceLayout = profile.Layout;
        BuildLabel = profile.Label;
        LevelsPath = levelsPath;
        MenuPath = menuPath;
        _levels = levels;
        _menu = menu;
    }

    private static Profile? MatchLengths(bool extracted, long levels, long menu) =>
        Array.Find(Releases, profile => (profile.Layout != Layout.WindowsDirect) == extracted
            && levels == profile.LevelsLength && menu == profile.MenuLength);

    internal static bool HasRetailLengths(bool extracted, string levelsPath, string menuPath) =>
        MatchLengths(extracted, new FileInfo(levelsPath).Length, new FileInfo(menuPath).Length) is not null;

    internal static Thug2XbxLevelScripts? Read(bool extracted, string levelsPath, string menuPath,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var levels = File.OpenRead(levelsPath);
        using var menu = File.OpenRead(menuPath);
        if (MatchLengths(extracted, levels.Length, menu.Length) is not { } profile)
        {
            return null;
        }
        return Read(profile, levelsPath, menuPath, levels, menu, token);
    }

    /// <summary>Validates the two Xbox QB occurrences before decompressing either original member.</summary>
    internal static Thug2XbxLevelScripts? ReadPacked(ArchiveAssetSource levelSource, ArchiveAssetSource menuSource,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(levelSource.Backend.FileSystem, menuSource.Backend.FileSystem)
            || MatchLengths(true, levelSource.Entry.Size, menuSource.Entry.Size) is not { Layout: Layout.XboxExtractedPre } profile)
        {
            return null;
        }
        using var levels = levelSource.OpenRead(token);
        using var menu = menuSource.OpenRead(token);
        return Read(profile, levelSource.EntryName, menuSource.EntryName, levels, menu, token);
    }

    private static Thug2XbxLevelScripts? Read(Profile profile, string levelsPath, string menuPath, Stream levels,
        Stream menu, CancellationToken token)
    {
        if (levels.Length != profile.LevelsLength || menu.Length != profile.MenuLength)
        {
            return null;
        }
        var levelsBytes = new byte[profile.LevelsLength];
        var menuBytes = new byte[profile.MenuLength];
        levels.ReadExactly(levelsBytes);
        token.ThrowIfCancellationRequested();
        menu.ReadExactly(menuBytes);
        token.ThrowIfCancellationRequested();
        if (Convert.ToHexString(SHA256.HashData(levelsBytes)) != profile.LevelsHash
            || Convert.ToHexString(SHA256.HashData(menuBytes)) != profile.MenuHash)
        {
            return null;
        }
        return new(profile, levelsPath, menuPath, levelsBytes, menuBytes);
    }

    internal IReadOnlyList<Thug2Ps2LevelManifest.Entry> ReadMenu(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var levels = QbFile.ParseLegacyFastBranches(_levels, Path.GetFileName(LevelsPath));
        token.ThrowIfCancellationRequested();
        var menu = QbFile.ParseLegacyFastBranches(_menu, Path.GetFileName(MenuPath));
        return Thug2Ps2LevelScripts.TryBuildEntries(levels, menu, out var entries, token) ? entries : [];
    }
}
