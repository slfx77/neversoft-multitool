// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>A handset preview bound to the original scene member and its export inputs.</summary>
internal sealed class HandsetLevel2DSource(string format, string name, AssetSource member,
    IReadOnlyList<string> protectedPaths, Func<CancellationToken, Level2DRender> render,
    string? memberSelection = null,
    Func<PgSceneCamera, CancellationToken, Level2DRender>? renderAtCamera = null,
    Func<int, CancellationToken, Level2DRender>? renderAtTime = null) : ILevel2DSource
{
    internal string Format { get; } = format;
    internal AssetSource Member { get; } = member;
    internal string? MemberSelection { get; } = memberSelection;
    internal bool SupportsNativeCamera => renderAtCamera is not null;
    internal bool SupportsNativeAnimation => renderAtTime is not null;
    public string DisplayName { get; } = name;
    public IReadOnlyList<Level2DLayer> Layers { get; } = [Level2DLayer.Art];
    public Level2DRender? Render(Level2DLayer layer) => Render(layer, default);
    internal Level2DRender? Render(Level2DLayer layer, CancellationToken token) =>
        Render(layer, null, token);

    internal Level2DRender? Render(Level2DLayer layer, PgSceneCamera? camera, CancellationToken token)
    {
        if (layer != Level2DLayer.Art)
        {
            return null;
        }

        if (camera is null)
        {
            return render(token);
        }

        var renderNativeView = renderAtCamera ??
            throw new ArgumentException("This handset level has no native camera.", nameof(camera));
        return renderNativeView(camera, token);
    }

    internal Level2DRender? RenderAtTime(Level2DLayer layer, int milliseconds, CancellationToken token)
    {
        if (layer != Level2DLayer.Art)
        {
            return null;
        }

        var renderNativeFrame = renderAtTime ??
            throw new ArgumentException("This handset level has no native animation.", nameof(milliseconds));
        return renderNativeFrame(milliseconds, token);
    }

    internal DecodedImage MakeThumbnail(int pixels, CancellationToken token)
    {
        var art = render(token);
        return ImageThumbnailFitter.Fit(new DecodedImage(art.Width, art.Height, art.Rgba), pixels, token);
    }

    internal (int Width, int Height) ExportPng(string target, Level2DLayer layer, CancellationToken token) =>
        ExportPng(target, layer, null, token);

    internal (int Width, int Height) ExportPng(string target, Level2DLayer layer, PgSceneCamera? camera,
        CancellationToken token)
    {
        var art = Render(layer, camera, token) ?? throw new ArgumentOutOfRangeException(nameof(layer));
        return WritePng(target, art, token);
    }

    internal (int Width, int Height) ExportPngAtTime(string target, Level2DLayer layer, int milliseconds,
        CancellationToken token)
    {
        var art = RenderAtTime(layer, milliseconds, token) ?? throw new ArgumentOutOfRangeException(nameof(layer));
        return WritePng(target, art, token);
    }

    private (int Width, int Height) WritePng(string target, Level2DRender art, CancellationToken token)
    {
        TransactionalOutputFile.WriteTransactionally(target, protectedPaths,
            stage => ImageWriter.WritePng(stage, art.Width, art.Height, art.Rgba), token);
        return (art.Width, art.Height);
    }
}
