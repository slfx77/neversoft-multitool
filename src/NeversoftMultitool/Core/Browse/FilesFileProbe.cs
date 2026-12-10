// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using NeversoftMultitool.Core.Formats.Rle;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The header probe "Do not convert common formats" asks before it keeps a file as it is: whether the file's own
///     bytes are the standard format its name gives, read by Shared's header identification (no pixel is decoded),
///     and how many images a TIFF stores. Any identification failure (a Neversoft variant, a wrong magic, a truncated
///     header) means "not regular", so the file converts; a damaged file with a valid header is kept as it is, which is
///     the right outcome for a copy. Convert audio asks it whether a .dat or unnamed file begins as a sound
///     (<see cref="FilesAudioHeaders" />), which reads only the file's first bytes.
/// </summary>
/// <remarks>
///     <see cref="ReadAllAsync" /> holds the leases of the files <see cref="FilesExtractionRules.NeedsFacts" /> names
///     and reads them on a worker.
/// </remarks>
internal static class FilesFileProbe
{
    private const int CopyBufferSize = 81920;

    /// <summary>Reads the facts of one file from its bytes.</summary>
    /// <param name="input">The file's bytes at their start; one that cannot seek is buffered in memory first.</param>
    /// <param name="name">The file's name, whose extension says which format it should be.</param>
    /// <param name="token">Stops the read.</param>
    /// <returns>The facts; the default (not regular, no levels) for a name that is no common format's.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>The input is read, never disposed; a TIFF is read whole, as its image chain may lie anywhere.</remarks>
    internal static FilesFileFacts Read(Stream input, string name, CancellationToken token) =>
        Read(input, name, null, token);

    /// <summary>Reads the facts of one file from its bytes, given its length for a stream that cannot tell it.</summary>
    /// <param name="input">The file's bytes at their start; one that cannot seek is buffered in memory first.</param>
    /// <param name="name">The file's name, whose extension says which format it should be.</param>
    /// <param name="length">The file's length, used only for a .dat or unnamed file's stream that cannot seek.</param>
    /// <param name="token">Stops the read.</param>
    /// <returns>
    ///     The facts; for a .dat or unnamed file only whether it begins as a sound; the default (not regular, no
    ///     levels) for any other name that is no common format's.
    /// </returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>The input is read, never disposed; a TIFF is read whole, as its image chain may lie anywhere.</remarks>
    internal static FilesFileFacts Read(Stream input, string name, long? length, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(name);
        token.ThrowIfCancellationRequested();
        if (FilesAudioHeaders.IsCandidateName(name))
        {
            return new FilesFileFacts(false, 0, FilesAudioHeaders.Read(input, name, length, token));
        }

        if (!FilesExtractionRules.IsCommonFormatName(name))
        {
            return default;
        }

        var tiff = BitmapFile.IsTiffExtension(name);
        if (!tiff && input.CanSeek)
        {
            return new FilesFileFacts(Identifies(input, name, token), 0);
        }

        byte[] bytes;
        try
        {
            bytes = ReadAll(input, token);
        }
        catch (Exception error) when (error is IOException or NotSupportedException)
        {
            return default;
        }

        using var buffered = new MemoryStream(bytes, writable: false);
        var identified = Identifies(buffered, name, token);
        if (!tiff)
        {
            return new FilesFileFacts(identified, 0);
        }

        var levels = TiffMipChain.GetLevelCount(bytes);
        return new FilesFileFacts(identified && levels == 1, levels);
    }

    /// <summary>
    ///     Reads the facts of each file whose route depends on its bytes
    ///     (<see cref="FilesExtractionRules.NeedsFacts" />), under a lease of its own, before an Extract sends the
    ///     files to their routes.
    /// </summary>
    /// <param name="tree">The tree shown.</param>
    /// <param name="files">The captured files.</param>
    /// <param name="choices">The Extraction page's choices.</param>
    /// <param name="token">Stops the probe.</param>
    /// <returns>The facts of the files read; a file whose scope is gone is not read, and converts.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <exception cref="AggregateException">A lease did not release; the Extract fails and says so.</exception>
    /// <remarks>Use on the thread that reads the tree; each file is read on a worker.</remarks>
    internal static async Task<Dictionary<BrowseNode, FilesFileFacts>> ReadAllAsync(BrowseTree tree,
        IReadOnlyList<BrowseNode> files, FilesExtractionChoices choices, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(choices);
        Dictionary<BrowseNode, FilesFileFacts> facts = new(ReferenceEqualityComparer.Instance);
        await using var leases = new BrowseLeaseSet();
        List<BrowseNode> read = [];
        foreach (var file in files)
        {
            if (FilesExtractionRules.NeedsFacts(file, choices) && leases.Hold(file, tree))
            {
                read.Add(file);
            }
        }

        foreach (var file in read)
        {
            facts[file] = await ReadAsync(file, tree, token);
        }

        return facts;
    }

    /// <summary>Opens a node's own bytes and reads its facts on a worker.</summary>
    /// <param name="node">A loose file or an archive entry.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="token">Stops the read.</param>
    /// <returns>The facts; the default when the file cannot be read, so it converts and its failure shows.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    /// <remarks>The caller holds the node's lease until the returned task completes.</remarks>
    internal static Task<FilesFileFacts> ReadAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        return Task.Run<FilesFileFacts>(() =>
        {
            try
            {
                using var input = FilesOriginalExport.OpenRead(node, tree, token);
                return Read(input, node.Name, node.Size, token);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                                              or InvalidDataException or InvalidOperationException)
            {
                Trace.TraceWarning("The header of {0} could not be read: {1}", node.Path, error);
                return default(FilesFileFacts);
            }
        }, token);
    }

    /// <summary>Whether Shared's header identification reads the format the name gives.</summary>
    /// <param name="input">A seekable stream at the file's start; its position is restored.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="token">Stops the read.</param>
    /// <returns>True when the identified format is the name's.</returns>
    private static bool Identifies(Stream input, string name, CancellationToken token)
    {
        try
        {
            return ImageFrameDecoder.IdentifyHeader(input, token).Format == BitmapFile.StandardFormat(name);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or NotSupportedException
                                          or ArgumentException or AggregateException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>Reads a stream to its end in memory, checking the token between reads.</summary>
    /// <param name="input">The stream.</param>
    /// <param name="token">Stops the read.</param>
    /// <returns>The bytes.</returns>
    private static byte[] ReadAll(Stream input, CancellationToken token)
    {
        using var copy = new MemoryStream();
        var buffer = new byte[CopyBufferSize];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            copy.Write(buffer, 0, read);
        }

        return copy.ToArray();
    }
}
