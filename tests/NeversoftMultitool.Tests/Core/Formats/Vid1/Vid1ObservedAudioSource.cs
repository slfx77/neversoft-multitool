using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Supplies sparse analytical PCM and observable read, seek and retryable retirement behavior.</summary>
internal sealed class Vid1ObservedAudioSource : ISeekableAudioSource
{
    /// <inheritdoc />
    public int SampleRate { get; init; } = 1000;
    /// <inheritdoc />
    public int Channels { get; init; } = 2;
    /// <inheritdoc />
    public long? FrameCount { get; set; } = 1000;
    /// <inheritdoc />
    public DecodedMediaSeekKind SeekKind => DecodedMediaSeekKind.Indexed;
    /// <inheritdoc />
    public long FramePosition { get; set; }
    /// <summary>Maximum frames returned by one source invocation.</summary>
    internal int MaximumReadFrames { get; init; } = 2;
    /// <summary>Optional deliberately invalid returned sample count.</summary>
    internal int? ReportedSamples { get; set; }
    /// <summary>Optional deliberately inconsistent cursor advance.</summary>
    internal long? ReadFrameAdvance { get; set; }
    /// <summary>Difference between the requested and reported seek result.</summary>
    internal long SeekResultDelta { get; set; }
    /// <summary>Difference between the requested and actual seek cursor.</summary>
    internal long SeekPositionDelta { get; set; }
    /// <summary>Optional asynchronous source read used to hold cancellation until source work drains.</summary>
    internal Func<Memory<float>, CancellationToken, ValueTask<int>>? ReadOperation { get; set; }
    /// <summary>Number of actual source reads, including failed reads.</summary>
    internal int Reads { get; private set; }
    /// <summary>Number of actual source seeks.</summary>
    internal int Seeks { get; private set; }
    /// <summary>Last requested complete seek frame.</summary>
    internal long LastSeek { get; private set; }
    /// <summary>Number of retirement attempts.</summary>
    internal int Disposals { get; private set; }
    /// <summary>Failures remaining before retirement succeeds.</summary>
    internal int DisposeFailuresRemaining { get; set; }
    /// <summary>The exact original error reported by injected retirement failure.</summary>
    internal IOException DisposeFailure { get; } = new("Synthetic streamed PCM retirement failure.");

    /// <summary>Returns one small interleaved ramp segment, or delegates explicitly controlled asynchronous work.</summary>
    /// <param name="samples">Caller-owned complete-frame destination.</param>
    /// <param name="cancellationToken">Cancels source work.</param>
    /// <returns>The interleaved sample count, with optional contract violations for validation tests.</returns>
    public ValueTask<int> ReadAsync(Memory<float> samples, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Reads++;
        if (ReadOperation is { } read)
        {
            return read(samples, cancellationToken);
        }
        if (samples.IsEmpty || samples.Length % Channels != 0)
        {
            throw new ArgumentException("The source requires a positive complete-frame buffer.", nameof(samples));
        }
        var frames = (int)Math.Min(FrameCount!.Value - FramePosition,
            Math.Min(MaximumReadFrames, samples.Length / Channels));
        for (var frame = 0; frame < frames; frame++)
        {
            var value = (FramePosition + frame) % 32768 / 32768f;
            for (var channel = 0; channel < Channels; channel++)
            {
                samples.Span[frame * Channels + channel] = channel % 2 == 0 ? value : -value;
            }
        }
        FramePosition += ReadFrameAdvance ?? frames;
        return ValueTask.FromResult(ReportedSamples ?? frames * Channels);
    }

    /// <summary>Repositions without allocating preceding samples and can report inconsistent alignment.</summary>
    /// <param name="frameIndex">Requested complete frame.</param>
    /// <param name="cancellationToken">Cancels before cursor changes.</param>
    /// <returns>The exact request unless the test injects a result mismatch.</returns>
    public ValueTask<long> SeekAsync(long frameIndex, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Seeks++;
        LastSeek = frameIndex;
        FramePosition = frameIndex + SeekPositionDelta;
        return ValueTask.FromResult(frameIndex + SeekResultDelta);
    }

    /// <summary>Counts each retirement attempt and preserves the injected error until an explicit retry.</summary>
    /// <returns>Completion or the source's original retirement failure.</returns>
    public ValueTask DisposeAsync()
    {
        Disposals++;
        if (DisposeFailuresRemaining > 0)
        {
            DisposeFailuresRemaining--;
            return ValueTask.FromException(DisposeFailure);
        }
        return ValueTask.CompletedTask;
    }
}
