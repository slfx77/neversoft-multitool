using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Video;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Connects bounded game decoding to the shared timed poster recipe without a playback session.</summary>
internal static class Vid1Poster
{
    /// <summary>Reads the poster at ten percent of the duration capped at one second, retaining input ownership with its caller.</summary>
    /// <param name="input">Readable, seekable input protected from concurrent reads and mutation by its owner.</param>
    /// <param name="sourceName">Original entry name used by VID1 variant interpretation.</param>
    /// <param name="maximumWidth">Positive poster width, at most the shared recipe's maximum dimension.</param>
    /// <param name="maximumHeight">Positive poster height, at most the shared recipe's maximum dimension.</param>
    /// <param name="cancellationToken">Cancels source scanning, frame decoding and shared pixel fitting.</param>
    /// <param name="options">The exact fixed settings used by the cache identity, or null to capture effective settings before decoding.</param>
    /// <returns>An independently owned RGBA poster, or null if the admitted source emits no frame.</returns>
    /// <exception cref="ArgumentException">The stream or requested dimensions are invalid.</exception>
    /// <exception cref="InvalidDataException">The bounded reader rejects the container.</exception>
    /// <exception cref="NotSupportedException">The compressed frame or dimensions exceed poster admission limits.</exception>
    /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
    internal static async ValueTask<DecodedImage?> ReadAsync(Stream input, string? sourceName,
        int maximumWidth, int maximumHeight, CancellationToken cancellationToken = default,
        Vid1DecoderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumWidth);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumWidth, VideoPoster.MaximumDimension);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumHeight);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumHeight, VideoPoster.MaximumDimension);
        cancellationToken.ThrowIfCancellationRequested();
        await using var source = new Vid1PosterStreamSource(input, sourceName, cancellationToken, options);
        return await VideoPoster.ReadDefaultAsync(source, maximumWidth, maximumHeight, cancellationToken).ConfigureAwait(false);
    }
}
