// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

/// <summary>
///     One planned Files audio conversion: the tree, the checked audio files whose leases it holds while it runs, the
///     Audio view's row of each (<see cref="FilesAudioRows" />), the output folder and the MIDI settings.
///     <see cref="AdmitAsync" /> reads each file's bytes while the Extract plans, as the Audio view's scans read them,
///     so a file they refuse is written as it is instead; the outputs are named as the Audio view named its checked
///     rows (<see cref="AudioOutputStemPlanner" />), flat in the output folder.
/// </summary>
internal sealed class FilesAudioExport
{
    private readonly IReadOnlyList<AudioFileEntry> _entries;
    private readonly MidiRenderOptions _midi;
    private readonly string _outputDirectory;
    private readonly IReadOnlyList<string> _stems;

    /// <summary>Keeps an admitted plan and names its outputs.</summary>
    /// <param name="tree">The tree the files belong to.</param>
    /// <param name="files">The admitted files, in tree order.</param>
    /// <param name="entries">Each file's row.</param>
    /// <param name="outputDirectory">The output folder.</param>
    /// <param name="midi">The MIDI settings captured when Extract was pressed.</param>
    private FilesAudioExport(BrowseTree tree, IReadOnlyList<BrowseNode> files, IReadOnlyList<AudioFileEntry> entries,
        string outputDirectory, MidiRenderOptions midi)
    {
        Tree = tree;
        Files = files;
        _entries = entries;
        _outputDirectory = outputDirectory;
        _midi = midi;
        _stems = AudioOutputStemPlanner.Plan(
            [.. entries.Select(static entry => new AudioOutputStemInput(entry.FileName, entry.RelativePath))]);
    }

    /// <summary>The tree the files belong to.</summary>
    internal BrowseTree Tree { get; }

    /// <summary>The files the Audio view's scans admitted, in tree order; each is converted once.</summary>
    internal IReadOnlyList<BrowseNode> Files { get; }

    /// <summary>
    ///     Reads the checked audio files while the Extract plans, before any part writes, and keeps those the Audio
    ///     view's scans listed: the Extract copies the others. A file whose bytes cannot be read is copied too. The
    ///     files are read on a worker under leases held here and released when the reads end; an archive entry whose
    ///     read cursor did not close retires before the leases, and a release that fails is kept by
    ///     <paramref name="retained" />, whose owner tries it again.
    /// </summary>
    /// <param name="rows">The audio rows shared with the preview, which keep each file's admission.</param>
    /// <param name="tree">The tree shown.</param>
    /// <param name="files">The checked audio files (<see cref="FilesExtractionRules.Split" />).</param>
    /// <param name="outputDirectory">The output folder captured now.</param>
    /// <param name="retained">Keeps a release that failed.</param>
    /// <param name="token">Stops the reads.</param>
    /// <returns>The plan of the admitted files, or null when none is admitted or a file's scope is gone.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>Use on the thread that reads the tree.</remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The leases, behind a retiring cursor's owner, are released through the retained owner.")]
    internal static async Task<FilesAudioExport?> AdmitAsync(FilesAudioRows rows, BrowseTree tree,
        IReadOnlyList<BrowseNode> files, string outputDirectory, RetainedAsyncDisposal retained,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(outputDirectory);
        ArgumentNullException.ThrowIfNull(retained);
        BrowseNode[] candidates =
            [.. files.Where(static file => file.Origin is SourceEntryOrigin or ArchiveEntryOrigin)];
        if (candidates.Length == 0)
        {
            return null;
        }

        var midi = MidiRenderOptions.FromSettings();
        var leases = new BrowseLeaseSet();
        IAsyncDisposable release = leases;
        try
        {
            if (!candidates.All(file => leases.Hold(file, tree)))
            {
                return null;
            }

            var kept = await Task.Run(() => Admit(rows, tree, candidates, token), token).ConfigureAwait(false);
            return kept.Count == 0 ? null
                : new FilesAudioExport(tree, [.. kept.Select(static item => item.File)],
                    [.. kept.Select(static item => item.Entry)], outputDirectory, midi);
        }
        catch (Exception error) when (AudioSourceInput.GetRetirement(error) is { } cursor)
        {
            // The entry's read cursor did not close: it retires before the leases are released.
            release = new MediaInputOwner(cursor, leases);
            throw;
        }
        finally
        {
            await retained.Own(release)!.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     The WAV each file's stem names, for the Extract's check that no two checked files write one path
    ///     (<see cref="FilesOriginalExport.FirstShared" />). A bank or a file of several channels writes its sounds
    ///     under the same stem.
    /// </summary>
    /// <returns>Each file with its output path, in <see cref="Files" /> order.</returns>
    internal IEnumerable<(BrowseNode File, string Path)> Outputs() =>
        Files.Select((file, index) => (file, Path.Combine(_outputDirectory, _stems[index] + ".wav")));

    /// <summary>
    ///     The Audio view's batch for these files: their rows, the output folder, the stems, the automatic VAB rate and
    ///     the MIDI settings, with every row as the catalog whose sources the conversion protects.
    /// </summary>
    /// <param name="captureInputFailure">Passes a conversion's failures to the input owner first.</param>
    /// <returns>The batch.</returns>
    /// <exception cref="ArgumentNullException">The receiver is null.</exception>
    internal AudioConverterTabConversionBatch CreateBatch(Action<Exception> captureInputFailure)
    {
        ArgumentNullException.ThrowIfNull(captureInputFailure);
        return new AudioConverterTabConversionBatch([.. _entries], _outputDirectory, 0, _midi, _stems,
            captureInputFailure);
    }

    /// <summary>Reads each file once and keeps those the Audio view's scans listed.</summary>
    /// <param name="rows">The audio rows.</param>
    /// <param name="tree">The tree.</param>
    /// <param name="files">The files, under their leases.</param>
    /// <param name="token">Stops the reads.</param>
    /// <returns>The admitted files with their rows, in order.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>A read cursor that did not close is thrown with its owner.</remarks>
    private static List<(BrowseNode File, AudioFileEntry Entry)> Admit(FilesAudioRows rows, BrowseTree tree,
        BrowseNode[] files, CancellationToken token)
    {
        List<(BrowseNode File, AudioFileEntry Entry)> kept = [];
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            FilesAudioRows.Admission? admission;
            try
            {
                admission = rows.Admit(file, tree, token);
            }
            catch (Exception error) when (error is not OperationCanceledException &&
                                          AudioSourceInput.GetRetirement(error) is null)
            {
                // Unreadable bytes: the Audio view's scans left such a file out, so the Extract copies it.
                Trace.TraceInformation("Not audio the Audio view listed ({0}): {1}", error.Message, file.Path);
                continue;
            }

            if (admission?.Entry is { } entry)
            {
                kept.Add((file, entry));
            }
            else
            {
                Trace.TraceInformation("Not audio the Audio view listed ({0}): {1}", admission?.Refusal, file.Path);
            }
        }

        return kept;
    }
}
