using System.IO.Compression;
using System.Text.RegularExpressions;

namespace SampleGenerator;

internal sealed record MobileTitle(string Id, string Title, string Platform, bool InScope = true, bool Deferred = false)
{
    public string BuildName => $"{Title} ({Platform} - Variants)";
}

internal sealed record MobileClassification(MobileTitle? Title, string Reason, string[] Flags);

internal sealed class MobileVariant
{
    public required string Sha256 { get; init; }
    public required long Size { get; init; }
    public List<string> Sources { get; } = [];
    public MobileTitle? Title { get; set; }
    public string ClassificationReason { get; set; } = "";
    public string[] Flags { get; set; } = [];
    public string Status { get; set; } = "cataloged";
    public string? Error { get; set; }
    public string? PayloadSha256 { get; set; }
    public string? OutputPath { get; set; }
    public SortedDictionary<string, string> Manifest { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public MobileEntryGroup[] EntryGroups { get; set; } = [];
}

internal sealed record MobileEntryGroup(string Extension, int Count, long Bytes);

internal sealed record MobileCatalog(
    int SchemaVersion,
    string SourceRoot,
    string? BuildFilter,
    int SourceFiles,
    int UniquePackages,
    int DuplicateCopies,
    MobileTitle[] MissingTitles,
    MobileVariant[] Variants);

internal static partial class SampleGeneratorMobileCatalog
{
    internal static readonly MobileTitle[] Titles =
    [
        new("thps4-j2me", "Tony Hawk's Pro Skater 4", "J2ME"),
        new("thug-j2me", "Tony Hawk's Underground", "J2ME"),
        new("thug-level-pack-j2me", "Tony Hawk's Underground Level Pack", "J2ME"),
        new("thug2-j2me", "Tony Hawk's Underground 2", "J2ME"),
        new("thaw-j2me", "Tony Hawk's American Wasteland", "J2ME"),
        new("thdj-j2me", "Tony Hawk's Downhill Jam", "J2ME"),
        new("thp8-j2me", "Tony Hawk's Project 8", "J2ME"),
        new("thpg-j2me", "Tony Hawk's Proving Ground", "J2ME"),
        new("vert-j2me", "Tony Hawk VERT", "J2ME", InScope: false),
        new("thps-ngage", "Tony Hawk's Pro Skater", "N-Gage"),
        new("thps4-zodiac", "Tony Hawk's Pro Skater 4", "Zodiac"),
        new("thps-gbc-meboy", "Tony Hawk's Pro Skater", "GBC - MeBoy wrapper", InScope: false),
        new("thps2-gbc-meboy", "Tony Hawk's Pro Skater 2", "GBC - MeBoy wrapper", InScope: false),
        new("thps3-gbc-meboy", "Tony Hawk's Pro Skater 3", "GBC - MeBoy wrapper", InScope: false),
        new("disney-console", "Disney's Extreme Skate Adventure", "Console ISO", Deferred: true),
    ];

    internal static MobileClassification Classify(
        IReadOnlyDictionary<string, string> manifest, IReadOnlyCollection<string> entries)
    {
        var name = manifest.GetValueOrDefault("MIDlet-Name", "").Trim();
        var midlet = manifest.GetValueOrDefault("MIDlet-1", "");
        var entryClass = midlet.Split(',').Last().Trim();
        var identity = Normalize(name + " " + midlet);
        List<string> flags = [];
        if ((name + midlet).Contains("(mod)", StringComparison.OrdinalIgnoreCase))
            flags.Add("declared-mod");
        if (RedistributorLabel().IsMatch(name))
            flags.Add("redistributor-label");

        MobileClassification Match(string id, string reason) =>
            new(Titles.Single(title => title.Id == id), reason, flags.ToArray());

        // Entry classes disambiguate renamed suites and the misleading T.H.U.G.2 display label.
        if (entryClass == "THUG_LevelPack.Main")
            return Match("thug-level-pack-j2me", "THUG_LevelPack.Main entry class; not Underground 2.");
        if (entryClass == "MeBoy")
        {
            flags.Add("emulator-wrapper");
            if (entries.Contains("TONYHAWK'SPBTFE0"))
                return Match("thps-gbc-meboy", "MeBoy suite with THPS GBC cartridge chunks.");
            if (entries.Contains("TONYHAWK'S2BTGE0"))
                return Match("thps2-gbc-meboy", "MeBoy suite with THPS2 GBC cartridge chunks.");
            if (entries.Contains("TONYHAWKPS3B3TE0"))
                return Match("thps3-gbc-meboy", "MeBoy suite with THPS3 GBC cartridge chunks.");
            return new(null, "Unidentified MeBoy cartridge; review required.", flags.ToArray());
        }
        if (entryClass is "thawk11" or "GameMIDletTonyHawk")
            return Match("vert-j2me", "VERT entry class; later standalone title outside the cutoff.");
        if (entryClass == "THPS4")
            return Match("thps4-j2me", "THPS4 entry class; Street/Vert subtype remains unverified.");
        if (entryClass is "jamdat.GameMIDlet" or "THUG.Main" && identity.Contains("tony"))
            return Match("thug-j2me", "Underground suite name and entry class.");
        if (entryClass == "THAW" && identity.Contains("americanwasteland"))
            return Match("thaw-j2me", "American Wasteland suite name and THAW entry class.");
        if (entryClass == "Main.MainMIDlet" && identity.Contains("downhilljam"))
            return Match("thdj-j2me", "Downhill Jam suite identity; 3D and declared mods remain variants.");
        if (identity.Contains("tonyhawk") &&
            (identity.Contains("project8") || identity.Contains("projects8") || identity.Contains("hawksp8")))
            return Match("thp8-j2me", "Project 8 MIDlet identity.");
        if (identity.Contains("tonyhawk") &&
            (identity.Contains("provingground") || identity.Contains("hawkspg")))
            return Match("thpg-j2me", "Proving Ground MIDlet identity.");
        if (identity.Contains("tonyhawk") && identity.Contains("underground2"))
            return Match("thug2-j2me", "Underground 2 MIDlet identity; newly supplied package needs verification.");

        var paths = entries.Select(path => path.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (paths.Any(path => path.Equals("Disney's Extreme Skate Adventure (USA).iso", StringComparison.OrdinalIgnoreCase)))
            return Match("disney-console", "Console ISO; in project scope but deferred from the mobile import pass.");
        if (paths.Contains("system/apps/tonyhawk/game_data.dz") &&
            paths.Contains("system/apps/tonyhawk/tonyhawk.app"))
            return Match("thps-ngage", "N-Gage/Symbian Tony Hawk application and game_data.dz archive layout.");
        if (paths.Any(path => path.EndsWith("/Tony Hawk 4.prc", StringComparison.OrdinalIgnoreCase)) &&
            paths.Any(path => path.EndsWith("/TonyHawk-THSL/THSL.dat", StringComparison.OrdinalIgnoreCase)))
            return Match("thps4-zodiac", "Zodiac Palm application and THSL.dat archive layout.");
        return new(null, identity.Contains("tonyjaa")
            ? "Tony Jaa is unrelated to Tony Hawk; catalog only."
            : "No recognized Tony Hawk mobile package identity; retained in catalog for review.", flags.ToArray());
    }

    internal static MobileEntryGroup[] DescribeEntries(ZipArchive archive) => archive.Entries
        .Where(entry => !entry.FullName.EndsWith('/') && !entry.FullName.EndsWith('\\'))
        .GroupBy(entry => Path.GetExtension(entry.FullName).ToLowerInvariant())
        .OrderBy(group => group.Key, StringComparer.Ordinal)
        .Select(group => new MobileEntryGroup(
            group.Key.Length == 0 ? "(no extension)" : group.Key, group.Count(), group.Sum(entry => entry.Length)))
        .ToArray();

    private static string Normalize(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    [GeneratedRegex(@"tegos|gamerwap|seclub|konon|yamimad|netai|argim|\bby\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RedistributorLabel();
}
