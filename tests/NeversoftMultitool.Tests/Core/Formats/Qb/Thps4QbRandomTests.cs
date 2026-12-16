using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class Thps4QbRandomTests(TestPaths paths)
{
    [Theory]
    [InlineData(QbTokenType.KeywordRandom)]
    [InlineData(QbTokenType.KeywordRandomNoRepeat)]
    [InlineData(QbTokenType.KeywordRandomPermute)]
    [InlineData(QbTokenType.KeywordRandom2)]
    public void FirstLineEndingDeterminesChoicePayloadWidth(QbTokenType opcode)
    {
        byte[] numbered = [2, 1, 0, 0, 0, (byte)opcode, 2, 0, 0, 0, 4, 0, 0, 0, 1, 0, 0, 0, 1, 0xFE, 0];
        var early = QbFile.Parse(numbered, "script.qb");
        Assert.Equal([(1, 4), (1, 1)],
            early.Tokens[1].RandomItems!.Select(item => ((int)item.Weight, item.JumpOffset)));
        Assert.Equal([0L, 5L, 18L, 20L], early.Tokens.Select(token => token.Offset));
        Assert.Equal(QbTokenType.EndOfFile, early.Tokens[^1].Type);
        Assert.Single(QbFile.Parse(numbered[..17], "script.qb").Tokens);

        byte[] weighted = [1, (byte)opcode, 2, 0, 0, 0, 3, 0, 7, 0, 4, 0, 0, 0, 1, 0, 0, 0, 1, 0xFE, 0];
        var later = QbFile.Parse(weighted, "skateshop.qb");
        Assert.Equal([(3, 4), (7, 1)],
            later.Tokens[1].RandomItems!.Select(item => ((int)item.Weight, item.JumpOffset)));
        Assert.Equal([0L, 1L, 18L, 20L], later.Tokens.Select(token => token.Offset));
    }

    [Fact]
    public void NumberedLinesDelimitRetailGlobalsAndPreserveNestedValues()
    {
        byte[] data = [
            22, 1, 0, 0, 0, 7, 3, 2, 10, 0, 0, 0, 4, 2, 11, 0, 0, 0,
            22, 2, 0, 0, 0, 7, 23, 7, 0, 0, 0, 2, 12, 0, 0, 0, 0];
        var qb = QbFile.Parse(data, "globals.qb");
        Assert.Equal([1u, 2u], qb.Items.Select(item => item.NameChecksum));
        var lines = QbDecompiler.Decompile(qb).Split(Environment.NewLine);
        Assert.Equal(4, lines.Length);
        Assert.EndsWith("{", lines[0].TrimEnd());
        Assert.Equal("}", lines[1].Trim());
        Assert.EndsWith("= 7", lines[2]);
        Assert.Equal([10, 11, 12], qb.Tokens.Where(t => t.Type == QbTokenType.EndOfLineNumber).Select(t => t.IntValue));
    }

    [CorpusFact]
    public void CapturedDiscScriptReadsTheSameAfterTheArchivesClose()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Sample builds not available");
        var path = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)", "SKATE4.WAD");
        Assert.SkipWhen(!File.Exists(path), "Retail disc unavailable");
        AssetSource buffered;
        using (var disc = ArchiveFileSystem.TryOpen(path))
        {
            Assert.NotNull(disc);
            var package = disc.FindByPath("pre/qb.pre");
            Assert.NotNull(package);
            using var scripts = disc.TryOpenNested(package);
            Assert.NotNull(scripts);
            var entry = scripts.FindByPath("scripts/skateshop.qb");
            Assert.NotNull(entry);
            buffered = ScriptAssetParser.Materialize(new ScriptArchiveAssetSource(scripts, entry));
        }
        var qb = ScriptAssetParser.ParseQb(buffered, TestContext.Current.CancellationToken);
        Assert.Equal(120502L, qb.Tokens[^1].Offset);
        Assert.Contains("Idle_Jango", qb.LocalNames.Values, StringComparer.OrdinalIgnoreCase);
    }

    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)", "SKATE4/Scripts/skateshop.qb", 120502, 25724)]
    [InlineData("Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)",
        "THPS4 CD1/Win/program files/Aspyr/Tony Hawks Pro Skater 4/Game/data/scripts/skateshop.qb", 122603, 26175)]
    public void RetailShopReachesNamesAndEveryChoiceTargetsAToken(
        string build, string relativePath, int eofOffset, int tokenCount)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Sample builds not available");
        var path = Path.Combine(paths.SampleBuildsDir!, build, relativePath);
        Assert.SkipWhen(!File.Exists(path), "Retail skate-shop script unavailable");
        var qb = ScriptAssetParser.ParseQb(new FileSystemAssetSource(path), TestContext.Current.CancellationToken);
        Assert.Equal(tokenCount, qb.Tokens.Count);
        Assert.Equal(QbTokenType.EndOfFile, qb.Tokens[^1].Type);
        Assert.Equal(eofOffset, qb.Tokens[^1].Offset);
        Assert.Contains("Idle_Jango", qb.LocalNames.Values, StringComparer.OrdinalIgnoreCase);
        var selector = Assert.Single(qb.Items, item => string.Equals(item.Name, "SkateshopAI", StringComparison.OrdinalIgnoreCase));
        var lines = QbDecompiler.DecompileItem(qb, selector).Split(Environment.NewLine);
        Assert.Equal(588, lines.Length);
        Assert.Contains(lines, line => line.Trim().Equals("case Jango", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(lines, line => line.Trim().Equals("@ playanim anim = Idle_Jango", StringComparison.OrdinalIgnoreCase));

        var offsets = qb.Tokens.Select(token => token.Offset).ToHashSet();
        var choices = qb.Tokens.Where(token => token.RandomItems is not null).ToArray();
        Assert.Equal(20, choices.Length);
        Assert.Equal(115, choices.Sum(choice => choice.RandomItemCount));
        Assert.Equal([13, 35, 57], choices[0].RandomItems!.Select(item => item.JumpOffset));
        foreach (var choice in choices)
        {
            var next = choice.Offset + 5;
            foreach (var item in choice.RandomItems!)
            {
                next += sizeof(int);
                Assert.Equal((ushort)1, item.Weight);
                Assert.Contains(next + item.JumpOffset, offsets);
            }
        }
    }
}
