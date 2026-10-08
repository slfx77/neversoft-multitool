using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Retains one VID1 PCM scratch file and delegates bounded decoding and seeking to Shared.</summary>
/// <remarks>Preparation completes before publication. Retirement cancels and drains preparation before deleting its files.</remarks>
internal sealed class Vid1PreparedAudio : ISeekableAudioSource
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly string _directory;
    private readonly string _oggPath;
    private FileStream? _stream;
    private PcmStreamAudioSource? _pcm;
    private Task? _preparation;
    private Task? _retirement;
    private bool _closed;
    private bool _ready;
    private bool _createdDirectory;

    /// <summary>Captures the declared format and unique scratch paths without creating storage or starting a process.</summary>
    /// <param name="sampleRate">The first track's positive PCM frame rate.</param>
    /// <param name="channels">The original interleaved channel count supported by Shared PCM.</param>
    /// <param name="temporaryParent">An optional test-owned parent; production uses the application's temporary media directory.</param>
    internal Vid1PreparedAudio(int sampleRate, int channels, string? temporaryParent = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, 32);
        SampleRate = sampleRate;
        Channels = channels;
        var parent = temporaryParent ?? Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "Vid1Audio");
        _directory = Path.Combine(Path.GetFullPath(parent), Guid.NewGuid().ToString("N"));
        _oggPath = Path.Combine(_directory, "audio.ogg");
        PcmPath = Path.Combine(_directory, "audio.s16le");
    }

    /// <summary>The exact owned PCM pathname, valid only after successful preparation and before retirement.</summary>
    internal string PcmPath { get; }
    /// <inheritdoc />
    public int SampleRate { get; }
    /// <inheritdoc />
    public int Channels { get; }
    /// <summary>The complete decoded frame count, unknown until the producer finishes.</summary>
    public long? FrameCount => _pcm?.FrameCount;
    /// <inheritdoc />
    public DecodedMediaSeekKind SeekKind => DecodedMediaSeekKind.Indexed;
    /// <inheritdoc />
    public long FramePosition => _pcm?.FramePosition ?? 0;

    /// <summary>Runs one bounded remux/decoder producer and opens its completed PCM without a whole-file copy.</summary>
    /// <param name="produceAsync">Writes only the supplied Ogg and PCM paths and drains all owned processes before returning.</param>
    /// <param name="cancellationToken">Cancels preparation; the caller retains this owner until retirement succeeds.</param>
    /// <returns>Completion after PCM validation, Ogg removal and publication.</returns>
    internal Task PrepareAsync(Func<string, string, CancellationToken, Task> produceAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(produceAsync);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (_preparation is not null)
            {
                throw new InvalidOperationException("VID1 audio preparation has already started.");
            }
            _preparation = PrepareCoreAsync(produceAsync, cancellationToken);
            return _preparation;
        }
    }

    /// <summary>Reads at most Shared's bounded PCM block into caller-owned complete frames.</summary>
    /// <param name="samples">An interleaved destination aligned to Channels.</param>
    /// <param name="cancellationToken">Cancels the source read.</param>
    /// <returns>The number of samples read, or zero at the captured PCM endpoint.</returns>
    public ValueTask<int> ReadAsync(Memory<float> samples, CancellationToken cancellationToken = default) =>
        GetReadySource().ReadAsync(samples, cancellationToken);

    /// <summary>Repositions the retained file using Shared's complete-frame seek and failed-read recovery.</summary>
    /// <param name="frameIndex">The requested complete PCM frame, including the exclusive endpoint.</param>
    /// <param name="cancellationToken">Cancels before accepting the position.</param>
    /// <returns>The exact next frame index.</returns>
    public ValueTask<long> SeekAsync(long frameIndex, CancellationToken cancellationToken = default) =>
        GetReadySource().SeekAsync(frameIndex, cancellationToken);

    /// <summary>Closes admission and shares or retries retirement without releasing storage beneath active preparation.</summary>
    /// <returns>Completion after preparation, PCM access and exact-file cleanup have drained.</returns>
    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _closed = true;
            if (_retirement is null || _retirement.IsFaulted || _retirement.IsCanceled)
            {
                _retirement = RetireAsync();
            }
            return new ValueTask(_retirement);
        }
    }

    /// <summary>Runs outside the ownership lock and publishes only complete, nonempty PCM.</summary>
    /// <param name="produceAsync">The format-specific producer with exact scratch output paths.</param>
    /// <param name="cancellationToken">Original opening cancellation.</param>
    /// <returns>Completion after all source bytes are ready for bounded independent reads.</returns>
    private async Task PrepareCoreAsync(Func<string, string, CancellationToken, Task> produceAsync,
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = linked.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(_directory))
            {
                throw new IOException("The VID1 audio scratch directory already exists.");
            }
            Directory.CreateDirectory(_directory);
            _createdDirectory = true;
            await produceAsync(_oggPath, PcmPath, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            _stream = new FileStream(PcmPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                PcmStreamAudioSource.MaximumBufferBytes, FileOptions.Asynchronous | FileOptions.RandomAccess);
            if (_stream.Length == 0 || _stream.Length % (Channels * sizeof(short)) != 0)
            {
                throw new InvalidDataException("VID1 audio preparation produced incomplete or empty PCM frames.");
            }
            _pcm = new PcmStreamAudioSource(_stream, SampleRate, Channels,
                PcmSampleEncoding.Signed16LittleEndian, _stream.Length, leaveOpen: true);
            File.Delete(_oggPath);
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                _ready = true;
            }
        }
        catch (OperationCanceledException failure) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("VID1 audio preparation was canceled.", failure, cancellationToken);
        }
    }

    /// <summary>Rejects unprepared and retired reads while leaving storage release to the serialized source owner.</summary>
    /// <returns>The published Shared PCM cursor.</returns>
    private PcmStreamAudioSource GetReadySource()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            return _ready && _pcm is { } pcm ? pcm :
                throw new InvalidOperationException("VID1 audio preparation has not completed.");
        }
    }

    /// <summary>Drains preparation and PCM access before deleting only the two owned files and their empty directory.</summary>
    /// <returns>Completion of this retryable release attempt; failures retain every unfinished resource.</returns>
    private async Task RetireAsync()
    {
        await Task.Yield();
        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (_preparation is { } preparation)
        {
            // The preparation caller observes its original failure; retirement still releases its storage.
            await preparation.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        if (_pcm is { } pcm)
        {
            await pcm.DisposeAsync().ConfigureAwait(false);
            _pcm = null;
        }
        if (_stream is { } stream)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            _stream = null;
        }
        if (_createdDirectory)
        {
            File.Delete(_oggPath);
            File.Delete(PcmPath);
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: false);
            }
            _createdDirectory = false;
        }
        _lifetime.Dispose();
    }
}
