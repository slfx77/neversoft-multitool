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
///     rows (<see cref="AudioOutputStemPlanner" />), flat in the output folder. A Wii effects bank or stream index
///     gives one row per sound, as the Audio view listed them.
/// </summary>
internal sealed class FilesAudioExport
{
    private readonly IReadOnlyList<AudioFileEntry> _entries;
    private readonly MidiRenderOptions _midi;
    private readonly string _outputDirectory;
    private readonly IReadOnlyList<BrowseNode> _owners;
    private readonly IReadOnlyList<string> _paths;
    private readonly IReadOnlyList<string> _stems;
    private readonly int _vabSampleRate;
    private readonly IReadOnlyDictionary<int, IReadOnlySet<VabMemberIdentity>> _vabMembers;

    /// <summary>Keeps an admitted plan and names its outputs.</summary>
    /// <param name="tree">The tree the files belong to.</param>
    /// <param name="rows">Each row with the file it comes from and its reported path, in tree order.</param>
    /// <param name="outputDirectory">The output folder.</param>
    /// <param name="midi">The MIDI settings captured when Extract was pressed.</param>
    /// <param name="vabSampleRate">The VAB rate chosen when Extract was pressed.</param>
    private FilesAudioExport(BrowseTree tree, IReadOnlyList<Row> rows, string outputDirectory, MidiRenderOptions midi,
        int vabSampleRate)
    {
        Tree = tree;
        _owners = [.. rows.Select(static row => row.File)];
        _paths = [.. rows.Select(static row => row.Path)];
        Files = [.. _owners.Distinct<BrowseNode>(ReferenceEqualityComparer.Instance)];
        _entries = [.. rows.Select(static row => row.Entry)];
        _outputDirectory = outputDirectory;
        _midi = midi;
        _vabSampleRate = vabSampleRate;
        _vabMembers = rows.Select((row, index) => (row.VabMembers, index))
            .Where(static row => row.VabMembers is not null)
            .ToDictionary(static row => row.index, static row => row.VabMembers!);
        _stems = AudioOutputStemPlanner.Plan(
            [.. _entries.Select(static entry => new AudioOutputStemInput(entry.FileName, entry.RelativePath))]);
    }

    /// <summary>The tree the files belong to.</summary>
    internal BrowseTree Tree { get; }

    /// <summary>The files the Audio view's scans admitted, in tree order, each once.</summary>
    internal IReadOnlyList<BrowseNode> Files { get; }

    /// <summary>How many rows the conversion converts: one per file, and one per sound of a Wii bank.</summary>
    internal int Count => _entries.Count;

    /// <summary>The tree path a row's outcome is reported under: its file, or its bank followed by the sound.</summary>
    /// <param name="index">The row, from 0 to <see cref="Count" />.</param>
    /// <returns>The path.</returns>
    internal string PathOf(int index) => _paths[index];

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
    /// <param name="vabSampleRate">The captured VAB output rate.</param>
    /// <param name="retained">Keeps a release that failed.</param>
    /// <param name="token">Stops the reads.</param>
    /// <param name="vabMembers">Explicit frozen member subsets for the checked VAB banks.</param>
    /// <returns>The plan of the admitted files, or null when none is admitted or a file's scope is gone.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>Use on the thread that reads the tree.</remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The leases, behind a retiring cursor's owner, are released through the retained owner.")]
    internal static async Task<FilesAudioExport?> AdmitAsync(FilesAudioRows rows, BrowseTree tree,
        IReadOnlyList<BrowseNode> files, string outputDirectory, int vabSampleRate, RetainedAsyncDisposal retained,
        CancellationToken token, IReadOnlyDictionary<BrowseNode, IReadOnlySet<VabMemberIdentity>>? vabMembers = null)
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

            var kept = await Task.Run(() => Admit(rows, tree, candidates, token, vabMembers), token).ConfigureAwait(false);
            return kept.Count == 0 ? null : new FilesAudioExport(tree, kept, outputDirectory, midi, vabSampleRate);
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
    ///     What each file writes under its stem, for the Extract's check that no two checked files write one path
    ///     (<see cref="FilesOriginalExport.FirstShared" />): a bank's sounds go to the stem's folder, MIDI and SMAF
    ///     write a WAV and its JSON, an XA writes a WAV for one channel and the folder for several, and every other
    ///     file writes the stem's WAV.
    /// </summary>
    /// <returns>Each file with its output paths, in row order.</returns>
    internal IEnumerable<(BrowseNode File, string Path)> Outputs() =>
        _owners.SelectMany((file, index) => OutputsOf(_entries[index], Path.Combine(_outputDirectory, _stems[index]))
            .Select(path => (file, path)));

    /// <summary>The paths one row's conversion writes, as the Audio view's conversion names them.</summary>
    /// <param name="entry">The row.</param>
    /// <param name="stem">The output folder joined with the row's stem.</param>
    /// <returns>The folder, the files, or both for an XA whose channels are not counted yet.</returns>
    private static IEnumerable<string> OutputsOf(AudioFileEntry entry, string stem)
    {
        if (entry.AudioFormat is "MIDI" or "SMAF")
        {
            return [stem + ".wav", stem + ".json"];
        }

        if (entry.AudioFormat == "XA")
        {
            return [stem + ".wav", stem];
        }

        return entry.IsExpandable ? [stem] : [stem + ".wav"];
    }

    /// <summary>
    ///     The Audio view's batch for these files: their rows, the output folder, the stems, the selected VAB rate and
    ///     the MIDI settings, with every row as the catalog whose sources the conversion protects.
    /// </summary>
    /// <param name="captureInputFailure">Passes a conversion's failures to the input owner first.</param>
    /// <returns>The batch.</returns>
    /// <exception cref="ArgumentNullException">The receiver is null.</exception>
    internal AudioConverterTabConversionBatch CreateBatch(Action<Exception> captureInputFailure)
    {
        ArgumentNullException.ThrowIfNull(captureInputFailure);
        return new AudioConverterTabConversionBatch([.. _entries], _outputDirectory, _vabSampleRate, _midi, _stems,
            captureInputFailure) { VabMembers = _vabMembers };
    }

    /// <summary>Reads each file once and keeps those the Audio view's scans listed.</summary>
    /// <param name="rows">The audio rows.</param>
    /// <param name="tree">The tree.</param>
    /// <param name="files">The files, under their leases.</param>
    /// <param name="token">Stops the reads.</param>
    /// <returns>The admitted files' rows, in order; a Wii bank's sounds follow one another.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>A read cursor that did not close is thrown with its owner.</remarks>
    private static List<Row> Admit(FilesAudioRows rows, BrowseTree tree, BrowseNode[] files, CancellationToken token,
        IReadOnlyDictionary<BrowseNode, IReadOnlySet<VabMemberIdentity>>? vabMembers)
    {
        List<Row> kept = [];
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var selection = vabMembers?.GetValueOrDefault(file);
            FilesAudioRows.Admission? admission;
            try
            {
                admission = rows.Admit(file, tree, token);
            }
            catch (Exception error) when (error is not OperationCanceledException &&
                                          AudioSourceInput.GetRetirement(error) is null)
            {
                if (selection is not null)
                {
                    throw new InvalidDataException($"The selected VAB bank could not be read: {file.Path}", error);
                }

                // Unreadable bytes: the Audio view's scans left such a file out, so the Extract copies it.
                Trace.TraceInformation("Not audio the Audio view listed ({0}): {1}", error.Message, file.Path);
                continue;
            }

            if (selection is not null && (admission?.Entry?.AudioFormat != "VAB" || selection.Count == 0))
            {
                throw new InvalidDataException($"The selected VAB members do not match {file.Path}");
            }

            if (admission?.Entry is { } entry)
            {
                kept.Add(new Row(file, entry, file.Path, selection));
            }
            else if (admission?.Sounds is { Count: > 0 } sounds)
            {
                kept.AddRange(sounds.Select(sound => new Row(file, sound, file.Path + "/" + sound.FileName)));
            }
            else
            {
                Trace.TraceInformation("Not audio the Audio view listed ({0}): {1}", admission?.Refusal, file.Path);
            }
        }

        return kept;
    }

    /// <summary>One conversion: the file it reads, its row, and the tree path its outcome is reported under.</summary>
    /// <param name="File">The checked file.</param>
    /// <param name="Entry">The row the conversion converts.</param>
    /// <param name="Path">The file's path, or its bank's path followed by the sound's name.</param>
    private sealed record Row(BrowseNode File, AudioFileEntry Entry, string Path,
        IReadOnlySet<VabMemberIdentity>? VabMembers = null);
}
