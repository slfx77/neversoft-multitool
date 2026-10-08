using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Exposes one admitted VID1 frame as borrowed straight RGBA for shared poster processing.</summary>
/// <remarks>
/// This adapter does not start playback, decode audio, seek, or retain an input stream.
/// One caller must serialize reads and disposal. The current presentation provider emits the first
/// decoded frame immediately; subsequent frame reordering is outside this single-frame adapter.
/// </remarks>
internal sealed class Vid1PosterSource : IVideoSource
{
    private Vid1VideoFile? _file;
    private Vid1Decoder? _decoder;
    private byte[]? _pixels;
    private bool _consumed;
    private bool _disposed;

    /// <summary>Admits one frame before allocating its decoder state.</summary>
    /// <param name="file">One-frame document produced by the bounded poster reader.</param>
    /// <exception cref="ArgumentException">The document contains other than one frame.</exception>
    /// <exception cref="NotSupportedException">The coded image exceeds the poster allocation profile.</exception>
    internal Vid1PosterSource(Vid1VideoFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.FrameCount != 1 || file.Frames.Count != 1) throw new ArgumentException("A one-frame VID1 document is required.", nameof(file));
        Vid1PosterReader.AdmitDimensions(file.Width, file.Height);
        _file = file;
    }

    /// <summary>This one-frame adapter cannot seek.</summary>
    public bool CanSeek => false;
    /// <summary>The adapter does not claim the complete video's duration.</summary>
    public TimeSpan? Duration => null;

    /// <summary>Decodes the first frame once and converts its owned BGRA buffer to borrowed straight RGBA.</summary>
    /// <param name="cancellationToken">Cancels before allocation, between macroblocks, and between conversion rows.</param>
    /// <returns>The first frame, then null at EOF; pixels remain owned by this adapter.</returns>
    /// <exception cref="ObjectDisposedException">The adapter has been disposed.</exception>
    /// <exception cref="OperationCanceledException">Cancellation was requested; an interrupted read consumes this adapter.</exception>
    public ValueTask<VideoFrame?> ReadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_consumed) return ValueTask.FromResult<VideoFrame?>(null);
        _consumed = true;
        var file = _file!;
        _decoder = new Vid1Decoder(file);
        cancellationToken.ThrowIfCancellationRequested();
        _pixels = new byte[checked(file.Width * file.Height * 4)];
        _decoder.DecodeFrameToBgra(file.Frames[0], _pixels, cancellationToken);
        for (var y = 0; y < file.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var x = 0; x < file.Width; x++)
            {
                var offset = (y * file.Width + x) * 4;
                (_pixels[offset], _pixels[offset + 2]) = (_pixels[offset + 2], _pixels[offset]);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        var image = new DecodedImage(file.Width, file.Height, _pixels);
        return ValueTask.FromResult<VideoFrame?>(new VideoFrame(image, TimeSpan.Zero,
            TimeSpan.FromSeconds(file.FrameRateDenominator / (double)file.FrameRateNumerator)));
    }

    /// <summary>Rejects seeking because the adapter contains only one frame.</summary>
    /// <param name="position">Unused requested position.</param>
    /// <param name="cancellationToken">Cancellation takes precedence over unsupported seeking.</param>
    /// <returns>No successful operation.</returns>
    /// <exception cref="NotSupportedException">Seeking is unavailable.</exception>
    public ValueTask SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        throw new NotSupportedException("A VID1 poster source cannot seek.");
    }

    /// <summary>Releases all retained frame and decoder references without disposing any caller-owned source.</summary>
    /// <returns>Synchronous completion; callers must not dispose during a read.</returns>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        _file = null;
        _decoder = null;
        _pixels = null;
        return ValueTask.CompletedTask;
    }
}
