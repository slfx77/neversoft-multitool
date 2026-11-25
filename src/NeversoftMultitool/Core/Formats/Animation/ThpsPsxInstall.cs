// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Resolves a named US PlayStation outfit from its own executable, extracted assets or disc.</summary>
internal static class ThpsPsxInstall
{
    internal const string DiscName = "CD.WAD";

    /// <summary>Returns the only supported release executable in this folder. Do not pair a shared CD.WAD with an ambiguous owner.</summary>
    internal static string? FindExecutable(string installFolder)
    {
        if (!Directory.Exists(installFolder)) return null;
        var files = Directory.EnumerateFiles(installFolder)
            .Where(path => ThpsPsxRoster.IsExecutable(Path.GetFileName(path))).Take(2).ToArray();
        return files.Length == 1 ? files[0] : null;
    }

    internal static IReadOnlyList<ThpsPsxRoster.Entry> ReadRoster(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var executableName = Path.GetFileName(path);
        if (!ThpsPsxRoster.IsExecutable(executableName)) return [];
        using var input = File.OpenRead(path);
        if (input.Length > 4 * 1024 * 1024) return [];
        var data = new byte[(int)input.Length];
        input.ReadExactly(data);
        token.ThrowIfCancellationRequested();
        return ThpsPsxRoster.Read(data, executableName);
    }

    internal static string? FindLoose(string install, ThpsPsxRoster.Entry skater)
        => CompleteOutfit(install, "CD/" + skater.GameplayFile, skater)
           ?? CompleteOutfit(install, skater.GameplayFile, skater);

    /// <summary>A directly opened model must be a complete outfit at the selected root or CD path.</summary>
    internal static bool IsLooseMember(string install, string path, ThpsPsxRoster.Entry skater)
    {
        var fullPath = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(install, fullPath).Replace('\\', '/');
        if (!relative.Equals(skater.GameplayFile, StringComparison.OrdinalIgnoreCase) &&
            !relative.Equals("CD/" + skater.GameplayFile, StringComparison.OrdinalIgnoreCase)) return false;
        var model = CompleteOutfit(install, relative, skater);
        return model != null && fullPath.Equals(Path.GetFullPath(model),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static string? CompleteOutfit(string install, string relative, ThpsPsxRoster.Entry skater)
    {
        var model = FileSystemAssetSource.FindRelativeFile(install, relative);
        if (model is null) return null;
        var directory = Path.GetDirectoryName(model)!;
        return Companions(skater).All(name => FileSystemAssetSource.FindRelativeFile(directory, name) is not null)
            ? model : null;
    }

    internal static ArchiveAssetSource? FindMember(ArchiveAssetBackend? disc, ThpsPsxRoster.Entry skater)
    {
        if (disc is not { Type: ArchiveAssetType.Wad } || disc.FileSystem.Parent is not null ||
            !Path.GetFileName(disc.ArchivePath).Equals(DiscName, StringComparison.OrdinalIgnoreCase)) return null;
        var model = FindRootEntry(disc, skater.GameplayFile);
        return model is not null && Companions(skater).All(name =>
            FindRootEntry(disc, name, skater.Game == ThpsPsxRoster.Release.Thps1 && name == skater.DefaultDeckTexture) is not null)
            ? new ArchiveAssetSource(disc, model) : null;
    }

    internal static byte[]? ReadStockDeck(AssetSource source, ThpsPsxRoster.Entry skater)
    {
        if (skater.Game == ThpsPsxRoster.Release.Thps1 && source is ArchiveAssetSource archive &&
            archive.Backend.Type == ArchiveAssetType.Wad && archive.Backend.FileSystem.Parent is null &&
            archive.Entry.FullName.Equals(skater.GameplayFile, StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(archive.Backend.ArchivePath).Equals(DiscName, StringComparison.OrdinalIgnoreCase))
            return FindRootEntry(archive.Backend, skater.DefaultDeckTexture, allowDuplicateDeck: true) is { } deck
                ? archive.Backend.ReadEntryBytes(deck) : null;
        return source.TryReadRelativeCompanion(skater.DefaultDeckTexture);
    }

    private static ArchiveEntry? FindRootEntry(ArchiveAssetBackend disc, string name, bool allowDuplicateDeck = false)
    {
        var matches = disc.FindAllByName(name)
            .Where(entry => entry.FullName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches is [{ Size: > 0 } single]) return single;
        // THPS1 ships the same b_hawk02.bmp in two separate disc sectors. The largest stock
        // deck is a 32x64 indexed BMP with a 256-entry palette and four-byte file alignment.
        const int maxDeckBytes = (54 + 256 * 4 + 32 * 64 + 3) & ~3;
        if (!allowDuplicateDeck || matches.Length < 2 || matches[0].Size is <= 0 or > maxDeckBytes ||
            matches.Any(entry => entry.Size != matches[0].Size)) return null;
        var first = disc.ReadEntryBytes(matches[0]);
        for (var i = 1; i < matches.Length; i++)
            if (!first.AsSpan().SequenceEqual(disc.ReadEntryBytes(matches[i]))) return null;
        return matches[0];
    }

    private static string[] Companions(ThpsPsxRoster.Entry skater) => skater.Game == ThpsPsxRoster.Release.Thps1
        ? [skater.SelectBankFile, skater.DefaultDeckTexture]
        : [Path.ChangeExtension(skater.GameplayFile, ".psh"), skater.SelectBankFile,
            Path.ChangeExtension(skater.SelectBankFile, ".psh"), skater.DefaultDeckTexture];
}
