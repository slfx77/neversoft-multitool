using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Video;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Connects bounded game decoding to the shared portable poster recipe without a playback session.</summary>
internal static class Vid1Poster
{
    /// <summary>Reads one bounded VID1 poster while retaining ownership of the borrowed input with its caller.</summary>
    /// <param name="input">Readable, seekable input protected from concurrent reads and mutation by its owner.</param>
    /// <param name="sourceName">Original entry name used by VID1 variant interpretation.</param>
    /// <param name="maximumWidth">Positive poster width, at most the shared recipe's maximum dimension.</param>
    /// <param name="maximumHeight">Positive poster height, at most the shared recipe's maximum dimension.</param>
    /// <param name="cancellationToken">Cancels source scanning, frame decoding and shared pixel fitting.</param>
    /// <returns>An independently owned RGBA poster, or null if the admitted source emits no frame.</returns>
    /// <exception cref="ArgumentException">The stream or requested dimensions are invalid.</exception>
    /// <exception cref="InvalidDataException">The bounded reader rejects the container.</exception>
    /// <exception cref="NotSupportedException">The compressed frame or dimensions exceed poster admission limits.</exception>
    /// <exception cref="OperationCanceledException">Cancellation was requested.</exception>
    internal static async ValueTask<DecodedImage?> ReadAsync(Stream input, string? sourceName,
        int maximumWidth, int maximumHeight, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumWidth);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumWidth, VideoPoster.MaximumDimension);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumHeight);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumHeight, VideoPoster.MaximumDimension);
        var file = Vid1PosterReader.Read(input, sourceName, cancellationToken);
        await using var source = new Vid1PosterSource(file);
        return await VideoPoster.ReadFirstAsync(source, maximumWidth, maximumHeight, cancellationToken).ConfigureAwait(false);
    }
}
