// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Resolves a named US PlayStation outfit from its own executable, extracted assets or disc.</summary>
internal static class Thps2PsxInstall
{
    internal const string DiscName = "CD.WAD";

    internal static IReadOnlyList<Thps2PsxRoster.Entry> ReadRoster(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var input = File.OpenRead(path);
        if (input.Length > 4 * 1024 * 1024) return [];
        var data = new byte[(int)input.Length];
        input.ReadExactly(data);
        return Thps2PsxRoster.Read(data);
    }

    internal static string? FindLoose(string install, Thps2PsxRoster.Entry skater)
    {
        return CompleteOutfit("CD/" + skater.GameplayFile) ?? CompleteOutfit(skater.GameplayFile);

        string? CompleteOutfit(string relative)
        {
            var model = FileSystemAssetSource.FindRelativeFile(install, relative);
            if (model is null) return null;
            var directory = Path.GetDirectoryName(model)!;
            string[] companions = [Path.ChangeExtension(skater.GameplayFile, ".psh"), Thps2PsxRoster.FrontEndBank,
                Path.ChangeExtension(Thps2PsxRoster.FrontEndBank, ".psh"), skater.DefaultDeckTexture];
            return companions.All(name => FileSystemAssetSource.FindRelativeFile(directory, name) is not null) ? model : null;
        }
    }

    internal static ArchiveAssetSource? FindMember(ArchiveAssetBackend? disc, Thps2PsxRoster.Entry skater)
    {
        if (disc is not { Type: ArchiveAssetType.Wad } || disc.FileSystem.Parent is not null ||
            !Path.GetFileName(disc.ArchivePath).Equals(DiscName, StringComparison.OrdinalIgnoreCase)) return null;
        var matches = disc.FindAllByName(skater.GameplayFile)
            .Where(entry => entry.FullName.Equals(skater.GameplayFile, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length == 1 ? new ArchiveAssetSource(disc, matches[0]) : null;
    }
}
