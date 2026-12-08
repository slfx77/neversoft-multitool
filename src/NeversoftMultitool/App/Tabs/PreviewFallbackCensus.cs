// SPDX-License-Identifier: 0BSD
using System.Globalization;
using System.Text;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;

namespace NeversoftMultitool;

/// <summary>
///     Lists, without a window, what each Models or Levels row shows on a computer without the WebView2 Runtime: one
///     tab-separated row per file and per clip, with the native verdict and, for a row that still needs the WebView, the
///     reason the native view gives.
/// </summary>
/// <remarks>
///     Rows are prepared as the tabs prepare them, with the native view preferred and no compatibility file encoded.
///     Verdicts: <c>native</c> (a scene the native view adopts), <c>native-raster</c> (the PS2 level raster),
///     <c>world-candidate</c> (a placed world the world view still admits or refuses), <c>fallback</c> (the WebView today,
///     a message in the guest), <c>empty</c> (no geometry) and <c>error</c> (the preparation threw).
/// </remarks>
internal static class PreviewFallbackCensus
{
    /// <summary>The TSV's first line.</summary>
    internal const string Header = "input\trow\tformat\tview\tclip\tclips\tverdict\treason";

    /// <summary>Folders are read at most this many levels below the given folder (three folders in all).</summary>
    private const int FolderDepth = 2;

    /// <summary>Prepares every admitted file of the inputs and writes the census.</summary>
    /// <param name="inputs">Original model files, or folders read at most three folders deep.</param>
    /// <param name="tsvPath">The census file to write.</param>
    /// <param name="clipLimit">How many clips of each animatable character are prepared.</param>
    /// <param name="output">Receives the summary line.</param>
    /// <param name="token">Cancels between files and clips.</param>
    /// <returns>Zero once the census is written.</returns>
    internal static async Task<int> RunAsync(IReadOnlyList<string> inputs, string tsvPath, int clipLimit,
        TextWriter output, CancellationToken token)
    {
        var files = inputs.SelectMany(Expand).ToArray();
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        await using (var writer = new StreamWriter(tsvPath, false, new UTF8Encoding(false)))
        {
            await writer.WriteLineAsync(Header.AsMemory(), token).ConfigureAwait(false);
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                foreach (var row in await Task.Run(() => Census(file, clipLimit, token), token).ConfigureAwait(false))
                {
                    counts[row.Verdict] = counts.GetValueOrDefault(row.Verdict) + 1;
                    await writer.WriteLineAsync(row.ToTsv().AsMemory(), token).ConfigureAwait(false);
                }
            }
        }
        var summary = string.Join(", ", counts.Select(static pair =>
            string.Create(CultureInfo.InvariantCulture, $"{pair.Key} {pair.Value}")));
        await output.WriteLineAsync(CliHelp.Format("CLI.Console.PreviewCensus.Completed", files.Length, summary, tsvPath))
            .ConfigureAwait(false);
        return 0;
    }

    private static IEnumerable<string> Expand(string input) => File.Exists(input)
        ? [Path.GetFullPath(input)]
        : Directory.EnumerateFiles(Path.GetFullPath(input), "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = FolderDepth,
            IgnoreInaccessible = true
        }).Order(StringComparer.OrdinalIgnoreCase);

    /// <summary>Scans one file as the Models tab scans a loose file, then prepares its row and its first clips.</summary>
    private static List<CensusRow> Census(string file, int clipLimit, CancellationToken token)
    {
        var rows = new List<CensusRow>();
        MeshFileEntry? entry;
        try
        {
            entry = MeshConverterTabFileScanner.ScanFile(new FileSystemAssetSource(file), token);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            rows.Add(new CensusRow(file, Path.GetFileName(file), "", "scan", "", 0, "error", error.Message));
            return rows;
        }
        if (entry is null)
        {
            return rows;
        }
        var view = entry.IsLevelContent ? "levels" : "models";
        IReadOnlyList<AnimationProbe> clips = [];
        string? discoveryFailure = null;
        if (entry.IsAnimatableCharacter)
        {
            try
            {
                clips = MeshCharacterClipDiscovery.Discover(entry, entry.XbxSkeletonSelection, token).Probes;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                discoveryFailure = error.Message;
            }
        }
        var row = new CensusRow(file, entry.FileName, entry.Format, view, "", clips.Count, "", "");
        rows.Add(Judge(row, () => MeshConverterTabFileConverter.PreparePreview(entry, cancellationToken: token,
            preferNative: true, encodeCompatibility: false, preferNativeWorld: true,
            animateNdsSelection: entry.NdsSkater is not null, preferNativePs2Level: entry.IsLevelContent), token));
        if (discoveryFailure is not null)
        {
            rows.Add(row with { Clip = "discovery", Verdict = "error", Reason = discoveryFailure });
        }
        foreach (var clip in clips.Take(clipLimit))
        {
            token.ThrowIfCancellationRequested();
            rows.Add(Judge(row with { Clip = clip.DisplayName }, () => MeshAnimatedPreviewPreparation.Prepare(entry,
                clip, null, null, false, entry.XbxSkeletonSelection, true, token), token));
        }
        return rows;
    }

    /// <summary>Prepares one row and names what the native view does with it.</summary>
    private static CensusRow Judge(CensusRow row, Func<MeshPreviewResult> prepare, CancellationToken token)
    {
        MeshPreviewResult result;
        try
        {
            result = prepare();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return row with { Verdict = "error", Reason = error.Message };
        }
        if (result.Ps2Level is not null)
        {
            return row with { Verdict = "native-raster" };
        }
        if (result.NativeWorldCandidate)
        {
            return row with { Verdict = "world-candidate" };
        }
        if (result.SharedScene is { } scene)
        {
            try
            {
                NativeSceneMaterialAdmission.Validate(scene, scene.DefaultSceneIndex, token);
                return row with { Verdict = "native" };
            }
            catch (NotSupportedException refusal)
            {
                return row with { Verdict = "fallback", Reason = refusal.Message };
            }
        }
        // The animated preparation fills Error even beside a drawable file, so it is a reason only for an empty row.
        var drawable = result.GlbBytes is { Length: > 0 } || result.Triangles > 0;
        var reason = MeshPreviewRefusal.Reason(CliHelp.Catalog, result.NativeDecline, result.NativeDeclineDetail,
            result.UnsupportedReason) ?? (drawable ? null : result.Error) ?? "";
        return row with { Verdict = drawable ? "fallback" : "empty", Reason = reason };
    }

    /// <summary>One census line.</summary>
    private sealed record CensusRow(string Input, string Row, string Format, string View, string Clip, int Clips,
        string Verdict, string Reason)
    {
        internal string ToTsv() => string.Join('\t', Clean(Input), Clean(Row), Clean(Format), View, Clean(Clip),
            Clips.ToString(CultureInfo.InvariantCulture), Verdict, Clean(Reason));

        private static string Clean(string text) => text.Replace("\r\n", " | ", StringComparison.Ordinal)
            .Replace('\n', ' ').Replace('\t', ' ');
    }
}
