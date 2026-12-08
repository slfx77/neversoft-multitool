// SPDX-License-Identifier: 0BSD

using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Rle;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     What Files keeps for one bitmap file: its bytes, its exact occurrence and its width. Formats without a
///     recorded width (RLE, BMR, ZLB) are shown at a detected width until the person types one beside the picture
///     ("Files.Preview.Bitmap.Width"); the preview, the tile and a later export read the same value.
/// </summary>
/// <remarks>
///     The width override is set on the UI thread and read on workers. The width is detected once, on the first
///     worker that needs it, under that worker's lease.
/// </remarks>
internal sealed class FilesBitmapRow
{
    /// <summary>The smallest width the person can type, as in the Bitmaps view.</summary>
    public const int MinimumWidth = 1;

    /// <summary>The largest width the person can type, as in the Bitmaps view.</summary>
    public const int MaximumWidth = 1024;

    private const int NotDetected = -1;

    private readonly Lock _gate = new();
    private volatile int _detectedWidth = NotDetected;
    private volatile int _widthOverride;

    /// <summary>Describes a bitmap file; nothing is read.</summary>
    /// <param name="fileName">The file's name, which selects the decoder.</param>
    /// <param name="source">The file's bytes.</param>
    /// <param name="reference">The file's exact occurrence, or null when its scope gives none.</param>
    /// <exception cref="ArgumentNullException">The name or the source is null.</exception>
    public FilesBitmapRow(string fileName, AssetSource source, AssetReference? reference)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(source);
        FileName = fileName;
        Source = source;
        Reference = reference;
    }

    /// <summary>The file's name, which selects the decoder.</summary>
    public string FileName { get; }

    /// <summary>The file's bytes; read only under a lease of the node.</summary>
    public AssetSource Source { get; }

    /// <summary>The file's exact occurrence, or null.</summary>
    public AssetReference? Reference { get; }

    /// <summary>Whether the format records its own dimensions, so no width applies.</summary>
    public bool HasSelfDescribedDimensions => BitmapFile.HasSelfDescribedDimensions(FileName);

    /// <summary>The width the person typed, or null while the detected width is used.</summary>
    /// <remarks>A value outside <see cref="MinimumWidth" /> to <see cref="MaximumWidth" /> is brought inside.</remarks>
    public int? WidthOverride
    {
        get
        {
            var width = _widthOverride;
            return width > 0 ? width : null;
        }
        set => _widthOverride = value is { } width ? Math.Clamp(width, MinimumWidth, MaximumWidth) : 0;
    }

    /// <summary>The width shown beside the picture before any decode: the typed width, else the detected one once it is known.</summary>
    public int? KnownWidth
    {
        get
        {
            if (WidthOverride is { } typed)
            {
                return typed;
            }

            var detected = _detectedWidth;
            return detected >= 0 ? detected : null;
        }
    }

    /// <summary>The width a decode uses: the typed width, else the detected width, which is probed on first use.</summary>
    /// <param name="token">Stops the probe.</param>
    /// <returns>The width; zero when the file cannot be inspected, which the decoder then reports.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public int EffectiveWidth(CancellationToken token) => WidthOverride ?? DetectedWidth(token);

    /// <summary>The detected width, probed once.</summary>
    /// <param name="token">Stops the probe; a canceled probe is tried again by the next caller.</param>
    /// <returns>The detected width, or zero when the file cannot be inspected.</returns>
    /// <exception cref="OperationCanceledException">The token was canceled.</exception>
    public int DetectedWidth(CancellationToken token)
    {
        var known = _detectedWidth;
        if (known != NotDetected)
        {
            return known;
        }

        lock (_gate)
        {
            known = _detectedWidth;
            if (known == NotDetected)
            {
                known = BitmapPreviewLoader.DetectWidth(Source, token);
                _detectedWidth = known;
            }

            return known;
        }
    }
}

/// <summary>The one <see cref="FilesBitmapRow" /> per bitmap node of the shown tree; a row lives as long as its node.</summary>
/// <remarks>Safe on any thread.</remarks>
internal sealed class FilesBitmapRows
{
    private readonly ConditionalWeakTable<BrowseNode, FilesBitmapRow> _rows = new();

    /// <summary>The row of a bitmap file node, made on first use.</summary>
    /// <param name="node">A file node.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>The row, or null when the node has no bytes of its own or its scope left the tree.</returns>
    /// <exception cref="ArgumentNullException">The node or tree is null.</exception>
    public FilesBitmapRow? Get(BrowseNode node, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        if (_rows.TryGetValue(node, out var known))
        {
            return known;
        }

        if (BrowseAssetSources.Create(node, tree) is not { } source)
        {
            return null;
        }

        var row = new FilesBitmapRow(node.Name, source, BrowseAssetSources.ReferenceOf(node, tree));
        return _rows.GetValue(node, _ => row);
    }

    /// <summary>The row of a node if one was made.</summary>
    /// <param name="node">Any node.</param>
    /// <returns>The row or null.</returns>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    public FilesBitmapRow? Find(BrowseNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return _rows.TryGetValue(node, out var known) ? known : null;
    }
}
