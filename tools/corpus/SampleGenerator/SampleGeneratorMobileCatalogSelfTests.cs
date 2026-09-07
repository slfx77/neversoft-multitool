namespace SampleGenerator;

internal static class SampleGeneratorMobileCatalogSelfTests
{
    internal static int Run()
    {
        AssertTitle("THUG Level Pack", "T.H.U.G.2, /icons/icon.png, THUG_LevelPack.Main", "thug-level-pack-j2me");
        AssertTitle("Tony Hawk TEGOS", "Tony Hawk's Downhill Jam,/data/icon.png,Main.MainMIDlet", "thdj-j2me");
        AssertTitle(" TonyHawksProjects8", "TonyHawksProjects8, /icon.png, z", "thp8-j2me");
        AssertTitle("TonyHawksPG", "TonyHawksPG,/icon.png,z", "thpg-j2me");
        AssertTitle("TonyHawksPG", "TonyHawksPG,/icon.png,WRAPPER", "thpg-j2me");
        AssertTitle("Tony Hawk 2", "Tony Hawk 2,meboy.png,MeBoy", "thps2-gbc-meboy", ["TONYHAWK'S2BTGE0"]);
        AssertTitle("", "", "thps-ngage", ["system/apps/tonyhawk/game_data.dz", "system/apps/tonyhawk/tonyhawk.app"]);
        AssertTitle("", "", "thps4-zodiac", ["Tony Hawk 4/Tony Hawk 4.prc", "Tony Hawk 4/TonyHawk-THSL/THSL.dat"]);
        AssertTitle("", "", "disney-console", ["Disney's Extreme Skate Adventure (USA).iso"]);
        var mod = Classify("Tony Hawk's Downhill Jam II (mod)", "Tony Hawk's Downhill Jam II (mod),icon.png,Main.MainMIDlet");
        Assert(mod.Title?.Id == "thdj-j2me" && mod.Flags.Contains("declared-mod"), "mod remains an identified Downhill Jam variant");
        Assert(Classify("Tony Jaa", "TonyJaa,icon.png,com.darkradi.main.Main").Title == null, "unrelated Tony title");
        Assert(Classify("Tony Hawk", "Tony Hawk,icon.png,MeBoy").Title == null, "unidentified emulator cartridge needs review");
        Assert(!SampleGeneratorMobileCatalog.Titles.Single(title => title.Id == "vert-j2me").InScope, "VERT excluded");
        Assert(SampleGeneratorMobileCatalog.Titles.Where(title => title.Id.EndsWith("meboy", StringComparison.Ordinal))
            .All(title => !title.InScope), "unofficial MeBoy wrappers excluded");
        Assert(SampleGeneratorMobileCatalog.Titles.Single(title => title.Id == "disney-console") is { InScope: true, Deferred: true },
            "Disney in project scope but deferred");
        Console.WriteLine("SampleGenerator mobile catalog self-test passed (15 checks).");
        return 0;
    }

    private static MobileClassification Classify(string name, string midlet, string[]? entries = null) =>
        SampleGeneratorMobileCatalog.Classify(new Dictionary<string, string>
        {
            ["MIDlet-Name"] = name,
            ["MIDlet-1"] = midlet,
        }, entries ?? []);

    private static void AssertTitle(string name, string midlet, string expected, string[]? entries = null) =>
        Assert(Classify(name, midlet, entries).Title?.Id == expected, expected);

    private static void Assert(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException($"Mobile catalog self-test failed: {description}.");
    }
}
