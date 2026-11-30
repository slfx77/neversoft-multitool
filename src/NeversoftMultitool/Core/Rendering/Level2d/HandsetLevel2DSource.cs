// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>A handset preview bound to the original scene member and its export inputs.</summary>
internal sealed class HandsetLevel2DSource(string format, string name, AssetSource member,
    IReadOnlyList<string> protectedPaths, Func<CancellationToken, Level2DRender> render,
    string? memberSelection = null) : ILevel2DSource
{
    internal string Format { get; } = format;
    internal AssetSource Member { get; } = member;
    internal string? MemberSelection { get; } = memberSelection;
    public string DisplayName { get; } = name;
    public IReadOnlyList<Level2DLayer> Layers { get; } = [Level2DLayer.Art];
    public Level2DRender? Render(Level2DLayer layer) => Render(layer, default);
    internal Level2DRender? Render(Level2DLayer layer, CancellationToken token) =>
        layer == Level2DLayer.Art ? render(token) : null;

    internal DecodedImage MakeThumbnail(int pixels, CancellationToken token)
    {
        var art = render(token);
        return ImageThumbnailFitter.Fit(new DecodedImage(art.Width, art.Height, art.Rgba), pixels, token);
    }

    internal (int Width, int Height) ExportPng(string target, Level2DLayer layer, CancellationToken token)
    {
        if (layer != Level2DLayer.Art)
        {
            throw new ArgumentOutOfRangeException(nameof(layer));
        }

        var art = render(token);
        TransactionalOutputFile.WriteTransactionally(target, protectedPaths,
            stage => ImageWriter.WritePng(stage, art.Width, art.Height, art.Rgba), token);
        return (art.Width, art.Height);
    }
}
