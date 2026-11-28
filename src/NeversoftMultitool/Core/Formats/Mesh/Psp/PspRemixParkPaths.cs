// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Recognizes the PSP UMD directory layout and its exact extracted or packed data owners.</summary>
internal static class PspRemixParkPaths
{
    internal const string Manifest = "scripts/game/levels.qb";
    internal const string Menu = "scripts/game/menu/gamemenu_levelselect.qb";
    internal const string Sprites = "scripts/game/menu/sprites.qb";
    internal const string Disc = "datap.wad";
    internal const string Project8Package = "pak/qb.pak.psp";
    internal const string Project8Manifest = "pak/qb.pak/scripts/game/levels.qb.psp";
    private const string Project8Menu = "pak/qb.pak/scripts/game/menu/gamemenu_levelselect.qb.psp";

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
                return LooseOwner(path);
            }
            return FindInstalledOwner(path);
        }
        if (!File.Exists(path))
        {
            return null;
        }
        if (UmdForBoot(path) is { } umd)
        {
            return FindInstalledOwner(umd);
        }
        if (DataForLevel(path) is { } sceneRoot)
        {
            return LooseOwner(sceneRoot);
        }
        var relative = Path.GetFileName(path).ToLowerInvariant() switch
        {
            "levels.qb" => Manifest,
            "gamemenu_levelselect.qb" => Menu,
            "levels.qb.psp" => Project8Manifest,
            "gamemenu_levelselect.qb.psp" => Project8Menu,
            "qb.pak.psp" => Project8Package,
            _ => null
        };
        return relative is not null && DataForMember(path, relative) is { } root ? LooseOwner(root) : null;
    }

    private static string? FindInstalledOwner(string input)
    {
        var owner = FindUnderInstall(input, "datap/" + Manifest)
            ?? FindUnderInstall(input, "datap/" + Project8Package)
            ?? FindUnderInstall(input, "datap/" + Project8Manifest);
        return owner is null ? null : LooseOwner(DataForManifest(owner));
    }

    private static string? LooseOwner(string root)
    {
        var remix = FileSystemAssetSource.FindRelativeFile(root, Manifest);
        var project8 = FileSystemAssetSource.FindRelativeFile(root, Project8Package)
            ?? FileSystemAssetSource.FindRelativeFile(root, Project8Manifest);
        if (remix is not null && project8 is not null)
        {
            return null;
        }
        return remix ?? project8;
    }

    internal static string? DataForLevel(string path)
    {
        if (!path.EndsWith(PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var full = Path.GetFullPath(path);
        var zone = new FileInfo(full).Directory;
        if (zone?.Parent is not { } parent)
        {
            return null;
        }
        var directory = parent.Name.ToLowerInvariant() switch
        {
            "levels" or "skies" => parent.Name,
            "worldzones" => "worlds/worldzones",
            _ => null
        };
        return directory is null ? null : DataForMember(full, $"{directory}/{zone.Name}/{Path.GetFileName(full)}");
    }

    internal static string? DataForMember(string full, string relative)
    {
        var parent = new FileInfo(full).Directory;
        foreach (var character in relative)
        {
            if (character == '/')
            {
                parent = parent?.Parent;
            }
        }
        return parent is not null && Same(parent.Name, "datap") &&
            full.Equals(FileSystemAssetSource.FindRelativeFile(parent.FullName, relative),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            ? parent.FullName : null;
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

    internal static string DataForManifest(string path)
    {
        var directory = new FileInfo(path).Directory;
        while (directory is not null && !Same(directory.Name, "datap"))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidDataException("The PSP manifest has no datap owner.");
    }

    internal static string? FindUnderInstall(string path, string member)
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
