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
        var model = AtRoot(skater.GameplayFile);
        return model is not null && Companions(skater).All(name => AtRoot(name) is not null)
            ? new ArchiveAssetSource(disc, model) : null;

        ArchiveEntry? AtRoot(string name)
        {
            var matches = disc.FindAllByName(name)
                .Where(entry => entry.FullName.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return matches is [{ Size: > 0 } entry] ? entry : null;
        }
    }

    private static string[] Companions(ThpsPsxRoster.Entry skater) =>
        [Path.ChangeExtension(skater.GameplayFile, ".psh"), ThpsPsxRoster.FrontEndBank,
            Path.ChangeExtension(ThpsPsxRoster.FrontEndBank, ".psh"), skater.DefaultDeckTexture];
}
