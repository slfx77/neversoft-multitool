namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Copied XA channel metadata and its parent timeline, independent of the retired source cursor.</summary>
public sealed class XaSourceMetadata
{
    /// <summary>Copies the admitted channel catalog without taking ownership of any input or playback resource.</summary>
    /// <param name="channels">Channel descriptions in their original ascending identity order.</param>
    /// <param name="durationSeconds">The longest channel duration or the original nullable raw duration.</param>
    /// <exception cref="ArgumentNullException">The channel catalog is null.</exception>
    internal XaSourceMetadata(IReadOnlyList<XaExtractor.XaChannelInfo> channels, double? durationSeconds)
    {
        ArgumentNullException.ThrowIfNull(channels);
        Channels = Array.AsReadOnly(channels.ToArray());
        DurationSeconds = durationSeconds;
    }

    /// <summary>Gets the read-only channel catalog; raw or malformed sectored input has no channel rows.</summary>
    public IReadOnlyList<XaExtractor.XaChannelInfo> Channels { get; }

    /// <summary>Gets the longest channel duration, integral raw stereo duration, or null for unrecognized input.</summary>
    public double? DurationSeconds { get; }
}
