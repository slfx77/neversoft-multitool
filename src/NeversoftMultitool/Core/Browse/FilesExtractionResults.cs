// SPDX-License-Identifier: 0BSD

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Slfx77.Multitool.Core.Documents;

namespace NeversoftMultitool.Core.Browse;

/// <summary>One file's line in the Extraction results: its tree path, and why it was not written.</summary>
/// <param name="Path">The file's tree path.</param>
/// <param name="Failure">Why the file was not written, or null when it was written.</param>
internal sealed record FilesExtractionLine(string Path, DocumentText? Failure);

/// <summary>
///     What one Extract did, across all its parts (the texture conversion, the copies, the bitmap and the video
///     conversion), as BMT's Extract reports it (AssetBrowserTab.Export.cs): each file as it ends, written or failed
///     with its reason, for the page's Extraction results, and the one summary the Extract ends with, on the page and
///     in the window status alike (<see cref="Summary" />).
/// </summary>
/// <remarks>
///     The parts report from their workers or the UI thread; the page takes the lines (<see cref="TryTake" />) on the
///     UI thread. A failure's reason is the failure's own text, as BMT shows it, or a catalog message.
/// </remarks>
internal sealed class FilesExtractionResults
{
    /// <summary>The summary of an Extract that ran to its end: the files written and failed, and its seconds.</summary>
    internal const string ExtractedKey = "Status.FilesExtracted";

    /// <summary>The one message of an Extract that Cancel stopped, whichever part was running.</summary>
    internal const string CancelledKey = "Files.Extract.Cancelled";

    /// <summary>The reason of a file a converter reported as failed without saying why, BMT's wording.</summary>
    internal const string NoOutputKey = "Files.Extract.NoOutput";

    private readonly Lock _gate = new();
    private readonly ConcurrentQueue<FilesExtractionLine> _lines = new();
    private int _failed;
    private (string Key, object?[] Arguments)? _fault;
    private int _written;

    /// <summary>The files written so far.</summary>
    internal int WrittenCount => Volatile.Read(ref _written);

    /// <summary>The files that failed so far.</summary>
    internal int FailedCount => Volatile.Read(ref _failed);

    /// <summary>Whether lines remain that the page has not taken.</summary>
    internal bool HasLines => !_lines.IsEmpty;

    /// <summary>Counts a file as written.</summary>
    /// <param name="path">The file's tree path.</param>
    /// <exception cref="ArgumentNullException">The path is null.</exception>
    internal void Written(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        Interlocked.Increment(ref _written);
        _lines.Enqueue(new FilesExtractionLine(path, null));
    }

    /// <summary>Counts a file as failed, with its failure's own text.</summary>
    /// <param name="path">The file's tree path.</param>
    /// <param name="message">The failure's text; none reads "The converter produced no output.", BMT's words.</param>
    /// <exception cref="ArgumentNullException">The path is null.</exception>
    internal void Failed(string path, string? message) => Failed(path,
        string.IsNullOrWhiteSpace(message) ? DocumentText.Resource(NoOutputKey) : DocumentText.Raw(message.Trim()));

    /// <summary>Counts a file as failed, with a reason.</summary>
    /// <param name="path">The file's tree path.</param>
    /// <param name="reason">Why it was not written.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal void Failed(string path, DocumentText reason)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(reason);
        Interlocked.Increment(ref _failed);
        _lines.Enqueue(new FilesExtractionLine(path, reason));
    }

    /// <summary>Counts every file of a part that wrote none of them as failed, for the part's one reason.</summary>
    /// <param name="files">The part's files.</param>
    /// <param name="key">The catalog key of the reason.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal void Refused(IEnumerable<BrowseNode> files, string key)
    {
        ArgumentNullException.ThrowIfNull(files);
        var reason = DocumentText.Resource(key);
        foreach (var file in files)
        {
            Failed(file.Path, reason);
        }
    }

    /// <summary>
    ///     Keeps a part's failure as a whole (its batch, its inputs' release or its progress failed), which the Extract
    ///     ends with in place of its counts, as BMT's page shows a failed export; the first one is kept.
    /// </summary>
    /// <param name="key">The catalog key of the part's failure message.</param>
    /// <param name="arguments">The message's values.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal void Fault(string key, params object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(arguments);
        lock (_gate)
        {
            _fault ??= (key, (object?[])arguments.Clone());
        }
    }

    /// <summary>Takes the oldest line no one has taken yet.</summary>
    /// <param name="line">The line, when there is one.</param>
    /// <returns>False when every line was taken.</returns>
    internal bool TryTake([NotNullWhen(true)] out FilesExtractionLine? line) => _lines.TryDequeue(out line);

    /// <summary>
    ///     The one message the Extract ends with: "Extraction cancelled. Files already written are kept." when Cancel
    ///     stopped it; else the first part failure (<see cref="Fault" />); else the files written and failed across all
    ///     parts with the whole Extract's time, "Extracted n file(s), n failed, in x.xxs".
    /// </summary>
    /// <param name="cancelled">Whether Cancel stopped the Extract.</param>
    /// <param name="elapsed">The time since Extract was pressed.</param>
    /// <returns>The catalog key and its values.</returns>
    internal (string Key, object?[] Arguments) Summary(bool cancelled, TimeSpan elapsed)
    {
        if (cancelled)
        {
            return (CancelledKey, []);
        }

        lock (_gate)
        {
            if (_fault is { } fault)
            {
                return fault;
            }
        }

        return (ExtractedKey, [WrittenCount, FailedCount, elapsed.TotalSeconds]);
    }
}
