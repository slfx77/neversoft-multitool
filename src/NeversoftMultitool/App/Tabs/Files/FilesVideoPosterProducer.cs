// SPDX-License-Identifier: 0BSD

using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>Decodes video posters on their own lane while Files retains the entry's original source lease.</summary>
internal sealed class FilesVideoPosterProducer(BrowseTree tree) : IFilesThumbnailProducer
{
    private readonly ConditionalWeakTable<BrowseNode, AssetSource> _sources = new();
    private MediaInputOwner? _pending;

    public bool Prepare(BrowseNode node)
    {
        if (_sources.TryGetValue(node, out _))
        {
            return true;
        }
        if (!FilesVideoFiles.IsVideoFile(node) || BrowseAssetSources.Create(node, tree) is not { } source)
        {
            return false;
        }
        _sources.Add(node, source);
        return true;
    }

    public ThumbnailContent? Produce(BrowseNode node, int cellPixels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_pending is { } pending)
        {
            AssetInputRetirement.RetireOwner(pending);
            _pending = null;
        }

        if (!_sources.TryGetValue(node, out var source))
        {
            return null;
        }

        try
        {
            var image = VideoAssetPoster.ReadAsync(source, cellPixels, token).AsTask().GetAwaiter().GetResult();
            return image is null ? null : new ThumbnailContent(image);
        }
        catch (Exception failure)
        {
            if (failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable owner)
            {
                _pending = owner as MediaInputOwner ?? new MediaInputOwner(owner);
                throw;
            }

            token.ThrowIfCancellationRequested();
            if (failure is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                return null;
            }
            throw;
        }
    }

    public ValueTask DisposeAsync() => _pending?.DisposeAsync() ?? ValueTask.CompletedTask;
}
