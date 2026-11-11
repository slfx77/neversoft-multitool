using System.Text;
using NeversoftMultitool.Core.Formats.Texture;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Adapts the existing bitmap decoder to the bounded, content-hashed texture thumbnail pipeline.</summary>
/// <remarks>
/// Only the existing top image is shown; conversion still owns TIFF mip export. The caller retains the
/// original source lease until this producer retires its dependent inputs. Failed cleanup remains retryable.
/// Existing codec allocations precede the shared decoded-pixel admission check.
/// </remarks>
internal sealed class BitmapBrowserThumbnailProducer(ApplicationThumbnailCache? cache) : IAsyncDisposable
{
    private const string Recipe = "nmt-bitmap-top-image-rgba8-width-v1";
    private readonly TextureBrowserThumbnailProducer _producer = new(cache);

    /// <summary>Keys the captured original occurrence, decoder route, width and actual bytes before fitting artwork.</summary>
    internal DecodedImage? Produce(AssetSource source, AssetReference reference, string fileName,
        int effectiveWidth, int cellPixels, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        token.ThrowIfCancellationRequested();
        if (!BitmapFile.IsSupportedExtension(fileName))
        {
            throw new NotSupportedException("This file has no bitmap decoder.");
        }

        var selfDescribed = BitmapFile.HasSelfDescribedDimensions(fileName);
        if (!selfDescribed && (effectiveWidth <= 0 || effectiveWidth > TextureBrowserThumbnailProducer.MaximumDecodedEdge))
        {
            throw new NotSupportedException("The bitmap width is outside the gallery pixel budget.");
        }

        // Framing keeps nested/archive occurrence identifiers and filename delimiters unambiguous.
        using var identity = new MemoryStream();
        using (var writer = new BinaryWriter(identity, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Recipe);
            writer.Write(reference.SourceId);
            writer.Write(reference.Path);
            writer.Write(reference.OccurrenceId ?? string.Empty);
            writer.Write(fileName);
            writer.Write(selfDescribed ? 0 : effectiveWidth);
        }

        return _producer.Produce(source, Convert.ToBase64String(identity.ToArray()), 0, cellPixels, true,
            (captured, _, cancellation) => Decode(captured, fileName, selfDescribed ? null : effectiveWidth, cancellation),
            token);
    }

    /// <summary>Drains retained thumbnail inputs before the caller releases their original source lease.</summary>
    /// <returns>Completion of this retirement attempt; failures retain the same inputs for explicit retry.</returns>
    public ValueTask DisposeAsync() => _producer.DisposeAsync();

    /// <summary>Preserves standard-image alpha and expands the legacy RGB decoder's opaque pixels once.</summary>
    private static DecodedImage Decode(AssetSource captured, string fileName, int? width, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = BitmapFile.Convert(captured.ReadBytes(), fileName, width);
        token.ThrowIfCancellationRequested();
        if (!result.Success)
        {
            throw new InvalidDataException(result.ErrorMessage ?? "Failed to decode bitmap.");
        }

        if (result.RgbaPixels is { Length: > 0 } rgba)
        {
            return new DecodedImage(result.Width, result.Height, rgba);
        }

        var pixelCount = checked(result.Width * result.Height);
        if (result.Width > TextureBrowserThumbnailProducer.MaximumDecodedEdge
            || result.Height > TextureBrowserThumbnailProducer.MaximumDecodedEdge
            || pixelCount > TextureBrowserThumbnailProducer.MaximumDecodedPixels)
        {
            throw new NotSupportedException("The decoded bitmap exceeds the gallery pixel budget.");
        }

        var pixels = PixelBuffers.OpaqueRgba(result.RgbPixels.AsSpan(0, checked(pixelCount * 3)), token);

        return new DecodedImage(result.Width, result.Height, pixels);
    }
}
