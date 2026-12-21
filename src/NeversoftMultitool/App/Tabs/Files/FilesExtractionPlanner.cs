// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Lifetime;

namespace NeversoftMultitool;

/// <summary>The parts of one Extract; a part without files is null.</summary>
/// <param name="Textures">The texture conversion.</param>
/// <param name="Originals">The copies as they are.</param>
/// <param name="Bitmaps">The bitmap conversion.</param>
/// <param name="Audio">The audio conversion.</param>
/// <param name="Videos">The video conversion.</param>
internal sealed record FilesExtractionPlan(FilesTextureExport? Textures, FilesOriginalExport? Originals,
    FilesBitmapExport? Bitmaps, FilesAudioExport? Audio, FilesVideoExport? Videos);

/// <summary>
///     Plans one Extract once its archives are listed (<see cref="FilesExtractionRun" />): captures the checked files
///     (<see cref="FilesChecks.CaptureFiles" />), keeps files of one output path with the same bytes once
///     (<see cref="FilesIdenticalFiles" />), probes the files whose route depends on their bytes
///     (<see cref="FilesFileProbe.ReadAllAsync" />), and sends each where its section says
///     (<see cref="FilesExtractionRules.Split" />). A file a converter cannot read (no row, an archive family it cannot
///     borrow, an audio file or a video the gates refuse, every video while ffmpeg is missing) is written as it is
///     instead (<see cref="FilesAudioExport.AdmitAsync" />, <see cref="FilesVideoExport.AdmitAsync" />). Two checked
///     files of one output path with different bytes stop the Extract here, before anything is written
///     (<see cref="FilesOriginalExport.FirstShared" />).
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class FilesExtractionPlanner
{
    private readonly RetainedAsyncDisposal _admissionReleases = new();

    /// <summary>Retries the releases of the gates' leases that failed.</summary>
    /// <returns>Completion after the retry.</returns>
    internal Task RetryFailedAsync() => _admissionReleases.RetryFailedAsync();

    /// <summary>Plans each part of an Extract whose archives are listed.</summary>
    /// <param name="request">What the Extract works from.</param>
    /// <param name="disposed">Whether the page was disposed.</param>
    /// <param name="report">Writes a message to the window status and, while its source is shown, on the page.</param>
    /// <param name="token">The Extract's cancellation.</param>
    /// <returns>The parts, or null when the Extract stopped or nothing can be written (which it reports).</returns>
    internal async Task<FilesExtractionPlan?> PlanAsync(FilesExtractionRequest request, Func<bool> disposed,
        Action<string, object?[]> report, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(disposed);
        ArgumentNullException.ThrowIfNull(report);
        var (tree, checks, choices) = (request.Tree, request.Checks, request.Choices);
        // The listing refreshed the tree, whose checks then cover the archives' entries; synced here too, so the
        // capture covers them even while no tree is bound. An entry an archive lists twice with the same bytes (THPS1's
        // CD.HED) is written once, by every route.
        checks.Sync();
        var checkedFiles = checks.CaptureFiles(choices.ArchiveContents);
        if (choices.ConvertAudio && request.VabMembers.Keys.FirstOrDefault(file =>
                !checkedFiles.Contains(file, ReferenceEqualityComparer.Instance)) is { } missingBank)
        {
            report("Files.Audio.MemberSelectionChanged", [missingBank.Path]);
            return null;
        }
        var files = await FilesIdenticalFiles.KeepOneAsync(tree, checkedFiles, request.Output, token,
            choices.ConvertAudio && request.VabMembers.Count > 0 ? SameVabSelection : null);
        var facts = await FilesFileProbe.ReadAllAsync(tree, files, choices, token);
        if (Stopped())
        {
            return null;
        }

        var split = FilesExtractionRules.Split(files, choices, facts);
        if (choices.ConvertAudio && request.VabMembers.Keys.FirstOrDefault(file => files.Contains(file) &&
                !split.Audio.Contains(file)) is { } changedBank)
        {
            report("Files.Audio.MemberSelectionChanged", [changedBank.Path]);
            return null;
        }

        var output = request.Output;
        bool SameVabSelection(BrowseNode left, BrowseNode right)
        {
            var first = request.VabMembers.GetValueOrDefault(left);
            var second = request.VabMembers.GetValueOrDefault(right);
            return first is null ? second is null : second is not null && first.SetEquals(second);
        }

        // The Audio and Video views' gates are asked now, before anything is written, so the copies take a file they
        // refuse.
        var audio = split.Audio.Count == 0 ? null
            : await FilesAudioExport.AdmitAsync(request.AudioRows, tree, split.Audio, output, choices.VabSampleRate,
                _admissionReleases, token, request.VabMembers);
        if (Stopped())
        {
            return null;
        }

        if (choices.ConvertAudio && request.VabMembers.Keys.FirstOrDefault(file => files.Contains(file) &&
                (audio is null || !audio.Files.Contains(file))) is { } refusedBank)
        {
            report("Files.Audio.MemberSelectionChanged", [refusedBank.Path]);
            return null;
        }

        var videos = split.Videos.Count == 0 || SfdConverter.FindFfmpeg(token) is null ? null
            : await FilesVideoExport.AdmitAsync(
                FilesVideoExport.Capture(tree, split.Videos, output), _admissionReleases, token);
        if (Stopped())
        {
            return null;
        }

        var textures = split.Textures.Count == 0 ? null
            : FilesTextureExport.Plan(request.TextureRows, tree, split.Textures, output, request.TextureOptions);
        var bitmaps = split.Bitmaps.Count == 0 ? null
            : FilesBitmapExport.Capture(request.BitmapRows, tree, split.Bitmaps, output);
        HashSet<BrowseNode> converted = new(ReferenceEqualityComparer.Instance);
        foreach (var part in new[] { textures?.Files, bitmaps?.Files, audio?.Files, videos?.Files })
        {
            if (part is not null)
            {
                converted.UnionWith(part);
            }
        }

        var originals = FilesOriginalExport.Plan(tree, [.. files.Where(file => !converted.Contains(file))], output);
        if (textures is null && originals is null && bitmaps is null && audio is null && videos is null)
        {
            report("Files.Extract.NothingChecked", []);
            return null;
        }

        // No part may replace another part's output: two checked files of one path stop the Extract unwritten.
        IReadOnlyList<(BrowseNode File, string Path)> textureOutputs =
            textures is null ? [] : await textures.ReadOutputsAsync();
        if (FilesOriginalExport.FirstShared(
                [
                    .. textureOutputs, .. originals?.Destinations() ?? [], .. audio?.Outputs() ?? [],
                    .. videos?.Outputs() ?? []
                ]) is { } shared)
        {
            report("Files.Extract.OutputsOverlap", [shared]);
            return null;
        }

        if (textures is not null && originals is not null)
        {
            // A bank names its textures only as it writes them; a copy then refuses a file the conversion wrote.
            await Task.Run(originals.NoteDestinations, token);
        }

        if (Stopped())
        {
            return null;
        }

        return new FilesExtractionPlan(textures, originals, bitmaps, audio, videos);

        // The page was disposed, Cancel was pressed or another source opened: nothing is planned further.
        bool Stopped() => disposed() || token.IsCancellationRequested || !request.Shown();
    }
}
