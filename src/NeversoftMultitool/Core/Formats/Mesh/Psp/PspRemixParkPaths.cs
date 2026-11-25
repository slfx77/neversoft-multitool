// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Recognizes the PSP UMD directory layout and its exact extracted or packed data owners.</summary>
internal static class PspRemixParkPaths
{
    internal const string Manifest = "scripts/game/levels.qb";
    internal const string Menu = "scripts/game/menu/gamemenu_levelselect.qb";
    internal const string Sprites = "scripts/game/menu/sprites.qb";
    internal const string Disc = "datap.wad";

    internal static string? FindLooseSource(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (Directory.Exists(path))
        {
            if (Same(Path.GetFileName(path), "datap"))
            {
                return FileSystemAssetSource.FindRelativeFile(path, Manifest);
            }
            return FindUnderInstall(path, "datap/" + Manifest);
        }
        if (!File.Exists(path))
        {
            return null;
        }
        if (UmdForBoot(path) is { } umd)
        {
            return FindUnderInstall(umd, "datap/" + Manifest);
        }
        var nearest = new FileInfo(path).Directory;
        string relative;
        if (Same(Path.GetFileName(path), "levels.qb"))
        {
            relative = Manifest;
        }
        else if (Same(Path.GetFileName(path), "gamemenu_levelselect.qb"))
        {
            relative = Menu;
        }
        else if (path.EndsWith(PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase) && nearest is not null)
        {
            relative = $"levels/{nearest.Name}/{Path.GetFileName(path)}";
        }
        else
        {
            return null;
        }
        var data = nearest;
        foreach (var c in relative)
        {
            if (c == '/')
            {
                data = data?.Parent;
            }
        }
        if (data is null || !Same(data.Name, "datap") ||
            !string.Equals(FileSystemAssetSource.FindRelativeFile(data.FullName, relative), path,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            return null;
        }
        return FileSystemAssetSource.FindRelativeFile(data.FullName, Manifest);
    }

    internal static string? FindDisc(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        string? wad;
        if (Directory.Exists(path))
        {
            if (Same(Path.GetFileName(path), "datap"))
            {
                return null;
            }
            wad = FindUnderInstall(path, Disc);
        }
        else if (File.Exists(path) && (Same(Path.GetFileName(path), Disc) || Same(Path.GetFileName(path), "datap.hed")))
        {
            wad = FileSystemAssetSource.FindRelativeFile(Path.GetDirectoryName(path)!, Disc);
        }
        else if (File.Exists(path) && UmdForBoot(path) is { } umd)
        {
            wad = FindUnderInstall(umd, Disc);
        }
        else
        {
            return null;
        }
        return wad is not null && FileSystemAssetSource.FindRelativeFile(Path.GetDirectoryName(wad)!, "datap.hed") is not null
            ? wad : null;
    }

    internal static string DataForManifest(string path) => new FileInfo(path).Directory!.Parent!.Parent!.FullName;

    private static string? FindUnderInstall(string path, string member)
    {
        if (Same(Path.GetFileName(path), "PSP_GAME"))
        {
            return FileSystemAssetSource.FindRelativeFile(path, "USRDIR/" + member);
        }
        return FileSystemAssetSource.FindRelativeFile(path, member)
            ?? FileSystemAssetSource.FindRelativeFile(path, "PSP_GAME/USRDIR/" + member);
    }

    private static string? UmdForBoot(string path)
    {
        var system = new FileInfo(path).Directory;
        return (Same(Path.GetFileName(path), "EBOOT.BIN") || Same(Path.GetFileName(path), "BOOT.BIN"))
            && system?.Parent is { } game && Same(system.Name, "SYSDIR") && Same(game.Name, "PSP_GAME")
            ? game.FullName : null;
    }

    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
