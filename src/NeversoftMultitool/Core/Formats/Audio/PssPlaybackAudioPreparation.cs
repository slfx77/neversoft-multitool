// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Owns one selected ADS stage and serialized bounded WAV production for a playback candidate.</summary>
/// <remarks>The original PSS cursor remains borrowed. Disposal closes write admission before waiting for an active
/// writer; a failed stage close retains its exact owner for a later explicit retry.</remarks>
internal sealed class PssPlaybackAudioPreparation : IAsyncDisposable
{
    private readonly object _gate = new();
    private IDisposable? _owner;
    private Action<Stream, CancellationToken>? _writeWave;
    private int _closing;
    private bool _disposed;

    /// <summary>Transfers an admitted ADS owner and its bounded writer, or retains only a non-admitted inventory result.</summary>
    /// <param name="inspection">The immutable result of the complete original packet walk.</param>
    /// <param name="owner">The exact selected ADS stage, or null when no stage was admitted.</param>
    /// <param name="writeWave">The serialized borrowed-output writer for supported ADS audio, otherwise null.</param>
    /// <exception cref="ArgumentNullException">The inspection is null.</exception>
    /// <exception cref="ArgumentException">A supported ADS result has no WAV writer.</exception>
    internal PssPlaybackAudioPreparation(PssPlaybackAudioInspection inspection, IDisposable? owner = null,
        Action<Stream, CancellationToken>? writeWave = null)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        if (inspection.State == PssPlaybackAudioState.SupportedAds && writeWave is null)
        {
            throw new ArgumentException("Supported ADS preparation requires a WAV writer.", nameof(writeWave));
        }
        Inspection = inspection;
        _owner = owner;
        _writeWave = writeWave;
    }

    /// <summary>Gets the selected support, source identity, and packet timestamp candidates without owning the source cursor.</summary>
    internal PssPlaybackAudioInspection Inspection { get; }

    /// <summary>Gets the exact admitted ADS codec or revision, including a valid but unsupported value.</summary>
    internal uint? OriginalCodec => Inspection.OriginalAdsCodec;

    /// <summary>Writes one PCM16 WAV from the retained ADS stage without reopening or demultiplexing the original input.</summary>
    /// <param name="output">The borrowed writable destination, left open on success and failure.</param>
    /// <param name="cancellationToken">Cancels sample validation, bounded ADS reads, and output writes.</param>
    /// <exception cref="ArgumentNullException">The output is null.</exception>
    /// <exception cref="ObjectDisposedException">Retirement has started, including after a failed close attempt.</exception>
    /// <exception cref="InvalidDataException">The selected packet listing or ADS data was malformed.</exception>
    /// <exception cref="NotSupportedException">No supported selected ADS writer is available.</exception>
    /// <exception cref="OperationCanceledException">The requested WAV preparation is canceled.</exception>
    /// <exception cref="IOException">The retained stage or borrowed output fails.</exception>
    internal void WriteWave(Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closing != 0, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (Inspection.State == PssPlaybackAudioState.Malformed)
            {
                throw new InvalidDataException(Inspection.Diagnostic ?? "Malformed PSS audio cannot be prepared for playback.");
            }
            if (_writeWave is null)
            {
                throw new NotSupportedException(Inspection.Diagnostic ?? "No supported PSS ADS audio is selected.");
            }
            _writeWave(output, cancellationToken);
        }
    }

    /// <summary>Stops new writes, drains the current writer, and closes the exact retained stage with retryable failure.</summary>
    /// <returns>Completion after successful stage retirement; an exception leaves only explicit disposal retry available.</returns>
    /// <exception cref="IOException">The selected stage could not close and remains owned by this preparation.</exception>
    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _closing, 1);
        lock (_gate)
        {
            if (_disposed)
            {
                return ValueTask.CompletedTask;
            }
            _owner?.Dispose();
            _owner = null;
            _writeWave = null;
            _disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
