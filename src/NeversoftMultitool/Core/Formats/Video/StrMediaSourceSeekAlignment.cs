namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Aligns STR video and XA audio using the established presentation rounding for both cursor representations.</summary>
internal static class StrMediaSourceSeekAlignment
{
    /// <summary>Retains the original array-backed native source's complete-byte-frame alignment contract.</summary>
    /// <param name="requestedPosition">The requested video timeline position.</param>
    /// <param name="frameRate">The original video presentation rate.</param>
    /// <param name="frameCount">The original complete video frame count.</param>
    /// <param name="audioSampleRate">The original PCM sample rate.</param>
    /// <param name="audioChannels">The interleaved channel count.</param>
    /// <param name="audioByteLength">The original PCM array's byte length.</param>
    /// <returns>The video boundary and its complete-frame-aligned PCM byte offset.</returns>
    internal static StrMediaSourceSeekPosition AlignExplicit(
        TimeSpan requestedPosition,
        double frameRate,
        int frameCount,
        int audioSampleRate,
        int audioChannels,
        int audioByteLength)
    {
        if (!double.IsFinite(frameRate) || frameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameRate));
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(audioSampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(audioChannels);
        ArgumentOutOfRangeException.ThrowIfNegative(audioByteLength);
        var bytesPerSampleFrame = checked(audioChannels * sizeof(short));
        var aligned = AlignFrames(requestedPosition, frameRate, frameCount, audioSampleRate,
            audioByteLength / bytesPerSampleFrame);
        return new StrMediaSourceSeekPosition(checked((int)aligned.FrameIndex), aligned.ActualPosition,
            checked((int)(aligned.AudioFrame * bytesPerSampleFrame)));
    }

    /// <summary>Preserves video-floor and PCM-ceiling rounding without narrowing either stream to an array offset.</summary>
    /// <param name="requestedPosition">The original requested timeline position.</param>
    /// <param name="frameRate">The finite positive video presentation rate.</param>
    /// <param name="frameCount">The complete video frame count.</param>
    /// <param name="audioSampleRate">The first XA audio sector's sample rate.</param>
    /// <param name="audioFrameCount">The complete soundtrack frame count, or zero when absent.</param>
    /// <returns>The clamped video ordinal, actual video timestamp and first audio frame at or after that timestamp.</returns>
    internal static (long FrameIndex, TimeSpan ActualPosition, long AudioFrame) AlignFrames(
        TimeSpan requestedPosition, double frameRate, long frameCount, int audioSampleRate, long audioFrameCount)
    {
        if (!double.IsFinite(frameRate) || frameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameRate));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(audioSampleRate);
        ArgumentOutOfRangeException.ThrowIfNegative(audioFrameCount);

        var requestedFrame = Math.Floor(requestedPosition.TotalSeconds * frameRate);
        var frameIndex = requestedFrame >= frameCount - 1 ? frameCount - 1 : (long)Math.Max(0, requestedFrame);
        var actualSeconds = frameIndex / frameRate;
        var actualPosition = TimeSpan.FromSeconds(actualSeconds);

        // Round forward in sample-frame units; truncating bytes first can land one
        // complete PCM frame before the actual video-frame boundary.
        var firstSampleFrame = Math.Ceiling(actualPosition.TotalSeconds * audioSampleRate);
        if (TimeSpan.FromSeconds(firstSampleFrame / audioSampleRate) < actualPosition)
        {
            firstSampleFrame++;
        }

        var audioFrame = firstSampleFrame >= audioFrameCount ? audioFrameCount : checked((long)firstSampleFrame);
        return (frameIndex, actualPosition, audioFrame);
    }
}
