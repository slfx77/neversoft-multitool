using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Uses Shared source observation while preserving existing audio diagnostics and caller behavior.</summary>
/// <param name="source">The readable cursor owned and serialized by the conversion adapter.</param>
/// <param name="allowSeek">Whether to expose the source's existing seek capability; false retains forward-only copying.</param>
/// <remarks>No payload buffer, source lease or disposal ownership is added. Calls are sequential;
/// disposing this wrapper never disposes the borrowed source.</remarks>
/// <exception cref="ArgumentNullException">The borrowed source is null.</exception>
internal sealed class AudioSourceReadStream(Stream source, bool allowSeek = false)
    : SourceReadObservationStream(source, allowSeek)
{
    /// <summary>Preserves the existing diagnostic key for distinct later audio source failures.</summary>
    protected override string FollowupFailureDataKey => "AudioSourceReadStream.FollowupFailure";

    /// <summary>Preserves the existing aggregate message for later audio source failures.</summary>
    protected override string FollowupFailureMessage => "Subsequent audio source operations failed.";

    /// <summary>Preserves the existing message when audio seek access is disabled or unsupported.</summary>
    protected override string UnsupportedSeekMessage => "The audio source observer does not expose seeking.";

    /// <summary>Preserves the WAV/WMA observation boundary, including combined staging or cleanup failures.</summary>
    /// <param name="operationFailure">The existing operation exception, possibly combining source and cleanup failures.</param>
    internal void ThrowIfReadFailed(Exception operationFailure) => ThrowIfSourceFailed(operationFailure);
}
