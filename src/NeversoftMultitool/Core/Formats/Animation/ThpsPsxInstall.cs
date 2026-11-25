// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Resolves a named US PlayStation outfit from its own executable, extracted assets or disc.</summary>
internal static class ThpsPsxInstall
{
    // 32x64 indexed BMP with a 256-entry palette and four-byte file alignment.
    private const int MaxStockDeckBytes = (54 + 256 * 4 + 32 * 64 + 3) & ~3;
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
        var alias = PreviousDeckFileName(skater);
        return Companions(skater).All(name => alias is not null && name == skater.DefaultDeckTexture
            ? ReadLooseDeckWithAlias(directory, name, alias) is not null
            : FileSystemAssetSource.FindRelativeFile(directory, name) is not null) ? model : null;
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
        if (source is FileSystemAssetSource loose && PreviousDeckFileName(skater) is { } alias)
            return ReadLooseDeckWithAlias(Path.GetDirectoryName(Path.GetFullPath(loose.FileSystemPath))!,
                skater.DefaultDeckTexture, alias);
        if (skater.Game == ThpsPsxRoster.Release.Thps1 && source is ArchiveAssetSource archive &&
            archive.Backend.Type == ArchiveAssetType.Wad && archive.Backend.FileSystem.Parent is null &&
            archive.Entry.FullName.Equals(skater.GameplayFile, StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(archive.Backend.ArchivePath).Equals(DiscName, StringComparison.OrdinalIgnoreCase))
            return FindRootEntry(archive.Backend, skater.DefaultDeckTexture, allowDuplicateDeck: true) is { } deck
                ? archive.Backend.ReadEntryBytes(deck) : null;
        return source.TryReadRelativeCompanion(skater.DefaultDeckTexture);
    }

    // Prior extractions of the THPS4 hashed HED kept these two stock decks under their original CRCs.
    private static string? PreviousDeckFileName(ThpsPsxRoster.Entry skater) => skater.Game == ThpsPsxRoster.Release.Thps4
        ? skater.DefaultDeckTexture.ToLowerInvariant() switch
        {
            "s2gbb01o.bmp" => "AD95AF4C.dat",
            "s2glp01n.bmp" => "193E7281.dat",
            _ => null
        } : null;

    private static byte[]? ReadLooseDeckWithAlias(string directory, string name, string alias)
    {
        // Extracting again over an older folder may leave both spellings of the same artwork.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[]? artwork = null;
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            var candidate = Path.GetFileName(path);
            if (!name.Equals(candidate, StringComparison.OrdinalIgnoreCase) &&
                !alias.Equals(candidate, StringComparison.OrdinalIgnoreCase)) continue;
            if (!names.Add(candidate) ||
                (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return null;
            using var file = File.OpenRead(path);
            var length = file.Length;
            if (length is <= 0 or > MaxStockDeckBytes) return null;
            var bytes = new byte[(int)length];
            file.ReadExactly(bytes);
            if (artwork is not null && !artwork.AsSpan().SequenceEqual(bytes)) return null;
            artwork = bytes;
        }
        return artwork;
    }

    private static ArchiveEntry? FindRootEntry(ArchiveAssetBackend disc, string name, bool allowDuplicateDeck = false)
    {
        var matches = disc.FindAllByName(name)
            .Where(entry => entry.FullName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches is [{ Size: > 0 } single]) return single;
        // THPS1 ships the same b_hawk02.bmp in two separate disc sectors.
        if (!allowDuplicateDeck || matches.Length < 2 || matches[0].Size is <= 0 or > MaxStockDeckBytes ||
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
