// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

/// <summary>Underground 2's sectioned files store a script inside a struct without its length.</summary>
public sealed class QbSectionUnsizedScriptTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";

    /// <summary>The disc ships each of these lists in both formats, so their inline scripts must have the same tokens.</summary>
    [Theory]
    [InlineData("cas_skater_m.qb")]
    [InlineData("cas_skater_shared.qb")]
    public void InlineScriptsMatchTheClassicCopy(string name)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var file = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), "DATAP", "scripts", "game", name);
        Assert.SkipWhen(!File.Exists(file), "Underground 2 is not available");
        // Only the classic form repeats the field's name behind the keyword.
        var classic = Scripts(QbFile.Parse(file)).Select(static script => script[(script.IndexOf(' ') + 1)..]).ToArray();

        Assert.NotEmpty(classic);
        Assert.Equal(classic, Scripts(QbFile.Parse(file + ".ps2")));
    }

    /// <summary>An option keeps its outfit rule under the same name in both formats.</summary>
    [Fact]
    public void AnOptionHasItsRuleInBothFormats()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var file = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), "DATAP", "scripts", "game", "cas_skater_m.qb");
        Assert.SkipWhen(!File.Exists(file), "Underground 2 is not available");
        var classic = Rules(file);

        Assert.NotEmpty(classic);
        Assert.Equal(classic, Rules(file + ".ps2"));
    }

    private static string[] Rules(string file) =>
    [
        .. new Thps3ProQb(QbFile.Parse(file), TestContext.Current.CancellationToken).RequireGlobal("skater_m_head").Elements()
            .SelectMany(static option => option.InlineScripts())
            .Select(static rule => $"{rule.Name:X8} " + string.Join(' ', rule.Commands.ToArray()
                .Select(static token => $"{token.Type}:{token.NameChecksum:X8}")))
    ];

    /// <summary>Each inline script as its tokens' types and names, line ends left out.</summary>
    private static List<string> Scripts(QbFile file)
    {
        var scripts = new List<string>();
        List<string>? current = null;
        foreach (var token in file.Tokens)
        {
            if (token.Type == QbTokenType.KeywordScript)
            {
                current = [];
                continue;
            }

            if (current is not null && token.Type is not (QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber))
            {
                current.Add($"{token.Type}:{token.NameChecksum:X8}");
            }

            if (token.Type == QbTokenType.KeywordEndScript && current is not null)
            {
                scripts.Add(string.Join(' ', current));
                current = null;
            }
        }

        return scripts;
    }
}
