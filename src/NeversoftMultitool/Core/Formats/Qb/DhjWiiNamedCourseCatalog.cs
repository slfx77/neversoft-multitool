// SPDX-License-Identifier: 0BSD
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Playable headzones selected by the retail Downhill Jam Wii graph and level loaders.</summary>
internal sealed class DhjWiiNamedCourseCatalog
{
    private DhjWiiNamedCourseCatalog(string install, string qbPackage, string textPackage, string bannerPath,
        DhjWiiZoneLinks graph, IReadOnlyList<DhjWiiGhostCourse> courses, IReadOnlyList<string> textDictionary)
    {
        Install = install;
        QbPackage = qbPackage;
        TextPackage = textPackage;
        BannerPath = bannerPath;
        Graph = graph;
        Courses = courses;
        TextDictionary = textDictionary;
    }

    internal string Install { get; }
    internal string QbPackage { get; }
    internal string TextPackage { get; }
    internal string BannerPath { get; }
    internal DhjWiiZoneLinks Graph { get; }
    internal IReadOnlyList<DhjWiiGhostCourse> Courses { get; }
    internal IReadOnlyList<string> TextDictionary { get; }

    internal static DhjWiiNamedCourseCatalog? TryOpen(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var selected = Path.GetFullPath(input);
        var folder = Directory.Exists(selected);
        var install = folder ? selected : GetInstallForPackage(selected);
        if (install is null || FileSystemAssetSource.FindRelativeFile(install, "opening.bnr") is not { } banner
            || !IsDownhillJamBanner(banner))
        {
            return null;
        }

        var package = FileSystemAssetSource.FindRelativeFile(install, "pak/qb.pak.ngc");
        if (package is null || (!folder && !string.Equals(selected, package,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
        {
            return null;
        }
        var textPackage = FileSystemAssetSource.FindRelativeFile(install, "pak/languages/textdict.pak.ngc")
            ?? throw new InvalidDataException("The Downhill Jam Wii text dictionary is missing or ambiguous.");
        var text = DhjWiiGhostAssets.ReadDictionary(textPackage, token);
        using var source = File.OpenRead(package);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(source, token);
        var graph = DhjWiiZoneLinks.Read(install, text, source, entries, token);
        var levels = DhjWiiGhostAppearance.ReadNamedScript(source, entries, "scripts/game/levels.qb.ngc", 256 * 1024, token);
        var courses = new List<DhjWiiGhostCourse>(graph.HeadZones.Count);
        foreach (var head in graph.HeadZones)
        {
            token.ThrowIfCancellationRequested();
            var id = Key.HashLower("Level_" + head.Zone);
            var definition = levels.Global(id);
            if (head.NodeChecksum != Key.HashLower(head.Zone) || definition is null)
            {
                throw levels.Bad($"The playable zone '{head.Zone}' has no matching original level.");
            }
            var load = definition.Value.Require("load_script").Key;
            var course = DhjWiiGhostCourseCatalog.ReadLevel(install, levels, text, load, token);
            if (course.LevelChecksum != id || !course.Zone.Equals(head.Zone, StringComparison.OrdinalIgnoreCase))
            {
                throw levels.Bad($"The original loader for '{head.Zone}' selects another level.");
            }
            courses.Add(course);
        }
        return new(install, package, textPackage, banner, graph, courses.AsReadOnly(), Array.AsReadOnly(text));
    }

    internal DhjWiiGhostCourse Select(string nameOrZone)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nameOrZone);
        var zone = Courses.FirstOrDefault(course => course.Zone.Equals(nameOrZone, StringComparison.OrdinalIgnoreCase));
        if (zone is not null)
        {
            return zone;
        }
        var matches = Courses.Where(course => course.DisplayName.Equals(nameOrZone, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches switch
        {
            [var course] => course,
            [] => throw new InvalidDataException($"Unknown Downhill Jam Wii course '{nameOrZone}'."),
            _ => throw new InvalidDataException($"Ambiguous Downhill Jam Wii course '{nameOrZone}'. Select a zone: " +
                string.Join(", ", matches.Select(static course => course.Zone)))
        };
    }

    internal IReadOnlyDictionary<uint, uint> ReadCourseArtwork(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var available = DhjWiiCourseArtwork.ReadAvailableKeys(Install, token);
        using var input = File.OpenRead(QbPackage);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(input, token);
        return DhjWiiCourseArtworkCatalog.Read(input, entries, Courses, available, token);
    }

    private static string? GetInstallForPackage(string path)
    {
        var parent = Path.GetDirectoryName(path);
        return Path.GetFileName(path).Equals("qb.pak.ngc", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileName(parent), "pak", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(parent) : null;
    }

    private static bool IsDownhillJamBanner(string path)
    {
        using var input = File.OpenRead(path);
        Span<byte> banner = stackalloc byte[0x104];
        return input.ReadAtLeast(banner, banner.Length, throwOnEndOfStream: false) == banner.Length
            && banner.Slice(0x40, 4).SequenceEqual("IMET"u8)
            && Encoding.BigEndianUnicode.GetString(banner[0xB0..]).TrimEnd('\0') == "Downhill Jam";
    }
}
