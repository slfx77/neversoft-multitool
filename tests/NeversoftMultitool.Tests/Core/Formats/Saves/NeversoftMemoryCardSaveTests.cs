// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Saves;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Saves;

/// <summary>Real saves copied from memory cards into the private media folder, which is not part of the repository.</summary>
public sealed class NeversoftMemoryCardSaveTests(TestPaths paths)
{
    /// <summary>
    ///     Every save in the folder decodes with its game's own tables. The saves are personal, so a failure names only
    ///     the game and a position in the folder, and nothing here counts or describes them.
    /// </summary>
    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater 4", "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)", "SKATE4/Scripts")]
    [InlineData("Tony Hawk's Underground", "Tony Hawk's Underground (2003-10-2, PS2 - Final)", "SKATE5/Scripts/game")]
    [InlineData("Tony Hawk's Underground 2", "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)", "DATAP/scripts/game")]
    [InlineData("Tony Hawk's American Wasteland", "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "DATAP/pak/qb.pak/scripts/game")]
    [InlineData("Tony Hawk's Proving Ground", "Tony Hawk's Proving Ground (2007-9-2, PS2 - Final)", "")]
    public void EverySaveDecodesWithItsGamesTables(string game, string build, string scriptFolder)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Sample builds not available");
        var saves = Path.GetFullPath(Path.Combine(paths.SampleBuildsDir!, "..", "..", "..", "Media", "Reference", "SaveFiles",
            game, "PS2"));
        var disc = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), scriptFolder);
        Assert.SkipUnless(Directory.Exists(saves) && Directory.Exists(disc), "The saves or the disc are unavailable");
        var scripts = NeversoftSaveScripts.Find(disc, TestContext.Current.CancellationToken);
        Assert.NotEmpty(scripts);

        var failed = new List<string>();
        var folders = Directory.GetDirectories(saves).Order(StringComparer.Ordinal).ToArray();
        for (var index = 0; index < folders.Length; index++)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            // Beside the save itself, a save folder holds only its icon and the icon's description.
            var file = Directory.EnumerateFiles(folders[index]).MaxBy(static path =>
                Path.HasExtension(path) && Path.GetExtension(path).ToLowerInvariant() is ".ico" or ".sys"
                    ? -1 : new FileInfo(path).Length);
            try
            {
                var save = NeversoftSaveScripts.Fit(scripts, names => NeversoftSaveFile.Read(File.ReadAllBytes(file!), names)).Decoded;
                if (save.Data.Count == 0)
                {
                    failed.Add($"{game} {index}: no fields");
                }

                failed.AddRange(Mistaken(save, NeversoftSaveName.TryRead(Path.GetFileName(file!)), game).Select(what => $"{game} {index}: {what}"));
            }
            catch (InvalidDataException)
            {
                failed.Add($"{game} {index}: refused");
            }
        }

        Assert.NotEmpty(folders);
        Assert.Empty(failed);
    }

    private static IEnumerable<string> Mistaken(NeversoftSaveFile save, NeversoftSaveName? name, string game)
    {
        var kind = NeversoftSaveKinds.Of(save.Data);
        if (kind is null)
        {
            yield return "of no known kind";
        }

        // A save a player downloaded or renamed can have any name.
        if (name is not null && (name.Kind != kind || name.Game != game))
        {
            yield return "the name tells something else than the contents";
        }

        var goals = SavedGoal.Read(save.Data);
        if (goals.Count > 0 && kind != NeversoftSaveKind.Progress)
        {
            yield return "goals outside a saved game";
        }

        if (goals.Any(goal => QbChecksum.TryResolve(goal.Key) is null))
        {
            yield return "a goal has no name";
        }
    }
}
