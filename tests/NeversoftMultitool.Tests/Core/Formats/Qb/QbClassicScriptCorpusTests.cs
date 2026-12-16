// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class QbClassicScriptCorpusTests(TestPaths paths)
{
    /// <summary>
    /// The tokenizer gives up quietly on a wrong reading, so a script can lose most of its text without an error.
    /// Reaching the last byte, with every random choice landing on a token, rules that out. As text, every choice has to
    /// have a beginning and an end, and every script has to begin and end at the margin.
    /// </summary>
    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)", 455, 8876, false)]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)", 655, 5506, false)]
    [InlineData("Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)", 356, 2844, false)]
    [InlineData("Tony Hawk's Underground (2003-10-2, PS2 - Final)", 1443, 7826, false)]
    [InlineData("Tony Hawk's Underground 2 (2004-10-5, PC - Final)", 869, 5388, true)]
    [InlineData("Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)", 832, 5388, true)]
    [InlineData("Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)", 492, 2694, true)]
    [InlineData("Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)", 1021, 5690, true)]
    public void EveryScriptReachesItsLastByteAndEveryChoiceLandsOnAToken(
        string build, int scripts, int choices, bool fastBranches)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Sample builds not available");
        var root = Path.Combine(paths.SampleBuildsDir!, build);
        Assert.SkipWhen(!Directory.Exists(root), "The build is not available");
        var read = 0;
        var targets = 0;
        var sawFastBranch = false;
        var wrong = new List<string>();
        foreach (var path in Directory.EnumerateFiles(root, "*.qb*", SearchOption.AllDirectories).Where(IsScript))
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var data = File.ReadAllBytes(path);
            if (QbSectionParser.IsSectionedQb(data)) continue;
            read++;
            var script = QbFile.Parse(data, Path.GetFileName(path));
            var tokens = script.Tokens;
            var readable = new QbRandomChoices(tokens, 0, tokens.Count);
            wrong.AddRange(tokens.Where((token, index) => token.RandomItems is not null && !readable.Knows(index))
                .Select(token => $"{Path.GetRelativePath(root, path)} has unreadable choices at {token.Offset}"));
            wrong.AddRange(script.Items.Where(item => item.Kind == QbItemKind.Script && !StandsAtTheMargin(script, item))
                .Select(item => $"{Path.GetRelativePath(root, path)} has script {item.Name} away from the margin"));
            var offsets = tokens.Select(static token => token.Offset).ToHashSet();
            var numbered = tokens.Exists(static token => token.Type == QbTokenType.EndOfLineNumber);
            sawFastBranch |= tokens.Any(static token => token.IsFastBranch);
            if (tokens[^1].Type != QbTokenType.EndOfFile || tokens[^1].Offset != data.Length - 1)
                wrong.Add($"{Path.GetRelativePath(root, path)} stops at {tokens[^1].Offset} of {data.Length}");
            foreach (var random in tokens.Where(static token => token.RandomItems is not null))
            {
                var weights = numbered ? 0 : sizeof(ushort);
                var next = random.Offset + 5 + weights * random.RandomItemCount;
                foreach (var item in random.RandomItems!)
                {
                    next += sizeof(int);
                    targets++;
                    if (!offsets.Contains(next + item.JumpOffset))
                        wrong.Add($"{Path.GetRelativePath(root, path)} has a choice at {random.Offset} that lands inside a token");
                }
            }
        }

        Assert.Empty(wrong);
        Assert.Equal((scripts, choices, fastBranches), (read, targets, sawFastBranch));
    }

    private static bool StandsAtTheMargin(QbFile file, QbItem item)
    {
        var text = QbDecompiler.DecompileItem(file, item).TrimEnd();
        return text.StartsWith("script ", StringComparison.Ordinal) &&
            text.EndsWith("\nendscript", StringComparison.Ordinal);
    }

    private static bool IsScript(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".qb", StringComparison.OrdinalIgnoreCase) ||
            new[] { ".ps2", ".psp", ".xbx", ".wpc" }.Any(suffix => name.EndsWith(".qb" + suffix, StringComparison.OrdinalIgnoreCase));
    }
}
