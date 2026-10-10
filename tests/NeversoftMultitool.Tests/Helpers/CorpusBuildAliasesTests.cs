using NeversoftMultitool.Tools;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>Checks corpus naming and cartridge lookup using isolated fixture directories.</summary>
public sealed class CorpusBuildAliasesTests : IDisposable
{
    private readonly string _root = Path.GetFullPath(Path.Combine("TestOutput", "corpus-alias-test-" + Guid.NewGuid().ToString("N")));

    /// <summary>Creates this test case's private directory for profiles and sample paths.</summary>
    public CorpusBuildAliasesTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void RenamedBuildIsFoundThroughBothSharedTestLookups()
    {
        var aliases = Profile("""
            {"builds":[{"game":"Fixture","date":"2001-2-3","platform":"GBC","kind":"Final",
                         "previousNames":["Fixture (GBC - Variants)"]}]}
            """);
        var directory = Path.Combine(_root, aliases.ResolveName("Fixture (GBC - Variants)"), "Variants", "fixture");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "game.gbc");
        File.WriteAllText(file, "fixture");
        var paths = new TestPaths(_root, aliases);
        Assert.Equal("Fixture (2001-2-3, GBC - Final)", paths.ResolveBuildName("Fixture (GBC - Variants)"));
        Assert.Equal(file, paths.FindSampleFile("Fixture (GBC - Variants)", "GAME.GBC"));
        Assert.Equal(file, Assert.Single(paths.FindSampleFiles("Fixture (GBC - Variants)", "*.gbc")));
    }

    [Fact]
    public void CanonicalDirectoryWinsWithLegacyFallbackUntilRename()
    {
        var aliases = Profile("""
            {"builds":[{"game":"Fixture","platform":"GBC","kind":"Final","previousNames":["Old"]}]}
            """);
        var old = Directory.CreateDirectory(Path.Combine(_root, "Old")).FullName;
        Assert.Equal(old, aliases.ResolveDirectory(_root, "Old"));
        var canonical = Directory.CreateDirectory(Path.Combine(_root, "Fixture (GBC - Final)")).FullName;
        Assert.Equal(canonical, aliases.ResolveDirectory(_root, "Old"));
    }

    [Fact]
    public void CustomNamingSanitizationAndVariantMatchCorpusConvention()
    {
        var aliases = Profile("""
            {"naming":{"undated":"{game}: {platform}"},"builds":[
              {"game":"Fixture","platform":"GBC","kind":"Final","variant":"rev-2","previousNames":["Old"]}]}
            """);
        Assert.Equal("Fixture_ GBC (rev-2)", aliases.ResolveName("Old"));
        Assert.Equal("Unlisted", aliases.ResolveName("Unlisted"));
        Assert.Equal("Old", CorpusBuildAliases.Load(Path.Combine(_root, "missing.json")).ResolveName("Old"));
    }

    [Theory]
    [InlineData("2001-2")]
    [InlineData("2001")]
    public void PartialDatePrecisionIsPreserved(string date)
    {
        var aliases = Profile($$"""
            {"builds":[{"game":"Fixture","date":"{{date}}","platform":"GBC","kind":"Final","previousNames":["Old"]}]}
            """);
        Assert.Equal($"Fixture ({date}, GBC - Final)", aliases.ResolveName("Old"));
    }

    [Theory]
    [InlineData("""{"builds":[{"game":"A","previousNames":["../escape"]}]}""")]
    [InlineData("""{"builds":[{"game":"A","previousNames":["Old"]},{"game":"B","previousNames":["Old"]}]}""")]
    public void UnsafeOrAmbiguousAliasIsRejected(string json) => Assert.Throws<InvalidDataException>(() => Profile(json));

    /// <summary>A uniquely staged cartridge is found regardless of its extension casing or source filename.</summary>
    /// <param name="fileName">The original name retained from a source archive.</param>
    [Theory]
    [InlineData("game.gbc")]
    [InlineData("GAME.GBC")]
    [InlineData("Cartridge.GbC")]
    public void UniqueGbcRomIgnoresExtensionCase(string fileName)
    {
        var aliases = Profile("""{"builds":[{"game":"Fixture","platform":"GBC","kind":"Final","previousNames":["Old"]}]}""");
        var directory = Directory.CreateDirectory(Path.Combine(_root, aliases.ResolveName("Old"), "nested")).FullName;
        var rom = Path.Combine(directory, fileName);
        File.WriteAllText(rom, "fixture");
        File.WriteAllText(Path.Combine(directory, "decoy.gbc.txt"), "not a cartridge");
        var paths = new TestPaths(_root, aliases);
        Assert.Equal(rom, paths.FindGbcRom("Old"));
    }

    /// <summary>Multiple cartridge occurrences remain ambiguous instead of selecting a filesystem-order result.</summary>
    [Fact]
    public void MultipleGbcRomsRemainAnError()
    {
        var aliases = Profile("""{"builds":[{"game":"Fixture","platform":"GBC","kind":"Final","previousNames":["Old"]}]}""");
        var directory = Directory.CreateDirectory(Path.Combine(_root, aliases.ResolveName("Old"))).FullName;
        File.WriteAllText(Path.Combine(directory, "first.gbc"), "first");
        File.WriteAllText(Path.Combine(directory, "second.GBC"), "second");
        var paths = new TestPaths(_root, aliases);
        Assert.Throws<InvalidOperationException>(() => paths.FindGbcRom("Old"));
    }

    /// <summary>An absent cartridge retains the null result used by existing corpus availability guards.</summary>
    [Fact]
    public void MissingGbcRomRemainsNull()
    {
        var aliases = Profile("""{"builds":[{"game":"Fixture","platform":"GBC","kind":"Final","previousNames":["Old"]}]}""");
        var directory = Directory.CreateDirectory(Path.Combine(_root, aliases.ResolveName("Old"))).FullName;
        File.WriteAllText(Path.Combine(directory, "game.txt"), "not a cartridge");
        var paths = new TestPaths(_root, aliases);
        Assert.Null(paths.FindGbcRom("Old"));
    }

    /// <summary>Loads an independently supplied alias profile from this case's private directory.</summary>
    /// <param name="json">The profile document to write and parse.</param>
    /// <returns>The alias resolver produced by the existing profile reader.</returns>
    /// <remarks>Invalid profile and file I/O failures remain observable by the calling assertion.</remarks>
    private CorpusBuildAliases Profile(string json)
    {
        var path = Path.Combine(_root, "profile.json");
        File.WriteAllText(path, json);
        return CorpusBuildAliases.Load(path);
    }

    /// <summary>Removes only this case's private directory and fixture files.</summary>
    public void Dispose() => Directory.Delete(_root, recursive: true);
}
