// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Finds the executable an extracted PlayStation disc boots and reads the level names it lists.</summary>
internal static class PsxLevelNameInstall
{
    private const string ConfigName = "SYSTEM.CNF";
    private const string PrototypeExecutable = "PSX.EXE";
    private const string BootKey = "BOOT";
    private const string BootDevice = "cdrom:";
    private const string ExtractedDiscFolder = "CD";
    private const int MaximumConfigBytes = 4 * 1024;
    private const int MaximumExecutableBytes = 4 * 1024 * 1024;

    /// <summary>The folders that may hold the executable of the disc a loose file came from.</summary>
    /// <param name="filePath">The loose file's path.</param>
    /// <returns>
    ///     The file's own folder, then the disc root when the file sits in the CD folder an extracted CD.WAD leaves
    ///     beside the executable.
    /// </returns>
    internal static IEnumerable<string> Folders(string filePath)
    {
        if (new FileInfo(filePath).Directory is not { } directory)
        {
            yield break;
        }
        yield return directory.FullName;
        if (directory.Name.Equals(ExtractedDiscFolder, StringComparison.OrdinalIgnoreCase) &&
            directory.Parent is { } parent)
        {
            yield return parent.FullName;
        }
    }

    /// <summary>
    ///     Reads the level names of the executable this disc folder boots; a folder that cannot be read has none.
    /// </summary>
    /// <param name="install">The folder holding the disc's executable.</param>
    /// <param name="token">Cancels before the executable is read.</param>
    /// <param name="resolveDiscLayout">Use the PlayStation profile resolver to find the owning disc executable.</param>
    /// <returns>The level table's rows, or none when there is no readable executable or no table.</returns>
    internal static IReadOnlyList<PsxLevelName> TryReadNames(string install, CancellationToken token,
        bool resolveDiscLayout = false)
    {
        try
        {
            if (!resolveDiscLayout)
            {
                return ReadNames(install, token);
            }

            return PsxEngineProfileResolver.FindPlayStationExecutable(install, token) is { } executable
                ? ReadExecutableNames(executable, token)
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Reads the level names of the executable this disc folder boots.</summary>
    /// <param name="install">The folder holding the disc's executable.</param>
    /// <param name="token">Cancels before the executable is read.</param>
    /// <returns>The level table's rows, or none when there is no executable or no table.</returns>
    internal static IReadOnlyList<PsxLevelName> ReadNames(string install, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindExecutable(install) is not { } executable)
        {
            return [];
        }
        return ReadExecutableNames(executable, token);
    }

    private static IReadOnlyList<PsxLevelName> ReadExecutableNames(string executable, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var input = File.OpenRead(executable);
        if (input.Length > MaximumExecutableBytes)
        {
            return [];
        }
        var data = new byte[(int)input.Length];
        input.ReadExactly(data);
        return ThpsPsxLevelCatalog.ReadNames(data);
    }

    /// <summary>Finds the executable the console starts from this folder.</summary>
    /// <param name="install">The disc's root folder.</param>
    /// <returns>
    ///     The file SYSTEM.CNF names after BOOT; without SYSTEM.CNF, the single PSX.EXE or product-code file
    ///     (such as SLUS_900.86) the folder holds; otherwise null.
    /// </returns>
    internal static string? FindExecutable(string install) => FindExecutable(install, out _);

    /// <summary>Finds the boot file and reports whether the folder supplied a boot declaration or executable candidates.</summary>
    internal static string? FindExecutable(string install, out bool hasBootCandidates)
    {
        if (FileSystemAssetSource.FindRelativeFile(install, ConfigName) is { } config)
        {
            hasBootCandidates = true;
            if (new FileInfo(config).Length > MaximumConfigBytes || BootPath(File.ReadLines(config)) is not { } boot)
            {
                return null;
            }
            return FileSystemAssetSource.FindRelativeFile(install, boot);
        }
        // Prototype discs and bare executable dumps carry no SYSTEM.CNF.
        var candidates = Directory.EnumerateFiles(install)
            .Where(path => IsExecutableName(Path.GetFileName(path))).Take(2).ToArray();
        hasBootCandidates = candidates.Length != 0;
        return candidates.Length == 1 ? candidates[0] : null;
    }

    /// <summary>Reads the boot path from SYSTEM.CNF lines such as <c>BOOT = cdrom:\SLUS_008.75;1</c>.</summary>
    /// <param name="lines">The configuration lines.</param>
    /// <returns>The disc-relative path with forward slashes and no version, or null when there is no PlayStation BOOT line.</returns>
    internal static string? BootPath(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var separator = line.IndexOf('=');
            if (separator < 0 || !line[..separator].Trim().Equals(BootKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var value = line[(separator + 1)..].Trim();
            if (!value.StartsWith(BootDevice, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            value = value[BootDevice.Length..];
            var version = value.IndexOf(';');
            if (version >= 0)
            {
                value = value[..version];
            }
            value = value.Replace('\\', '/').Trim().TrimStart('/');
            return value.Length == 0 ? null : value;
        }
        return null;
    }

    internal static bool IsExecutableName(string name) =>
        name.Equals(PrototypeExecutable, StringComparison.OrdinalIgnoreCase) ||
        (name.Length == 11 && name[4] == '_' && name[8] == '.' && name[..4].All(char.IsAsciiLetter) &&
         name[5..8].All(char.IsAsciiDigit) && name[9..].All(char.IsAsciiDigit));
}
