namespace NeversoftMultitool.Core.Formats.Video;

internal static class StrMediaSourceSeekAlignment
{
    internal static StrMediaSourceSeekPosition AlignExplicit(
        TimeSpan requestedPosition,
        double frameRate,
        int frameCount,
        int audioSampleRate,
        int audioChannels,
        int audioByteLength)
    {
        if (!double.IsFinite(frameRate) || frameRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(frameRate));
        if (frameCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(frameCount));
        if (audioSampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(audioSampleRate));
        if (audioChannels <= 0)
            throw new ArgumentOutOfRangeException(nameof(audioChannels));
        if (audioByteLength < 0)
            throw new ArgumentOutOfRangeException(nameof(audioByteLength));

        var requestedFrame = Math.Floor(requestedPosition.TotalSeconds * frameRate);
        var frameIndex = requestedFrame <= 0
            ? 0
            : requestedFrame >= frameCount - 1
                ? frameCount - 1
                : (int)requestedFrame;
        var actualSeconds = frameIndex / frameRate;
        var actualPosition = TimeSpan.FromSeconds(actualSeconds);

        var bytesPerSampleFrame = checked(audioChannels * sizeof(short));
        var completeAudioBytes = audioByteLength - audioByteLength % bytesPerSampleFrame;
        // Round forward in sample-frame units; truncating bytes first can land one
        // complete PCM frame before the actual video-frame boundary.
        var firstSampleFrame = Math.Ceiling(actualPosition.TotalSeconds * audioSampleRate);
        if (TimeSpan.FromSeconds(firstSampleFrame / audioSampleRate) < actualPosition)
            firstSampleFrame++;
        var requestedAudioBytes = firstSampleFrame * bytesPerSampleFrame;
        var audioByteOffset = requestedAudioBytes >= completeAudioBytes
            ? completeAudioBytes
            : (int)requestedAudioBytes;

        return new StrMediaSourceSeekPosition(frameIndex, actualPosition, audioByteOffset);
    }
}
