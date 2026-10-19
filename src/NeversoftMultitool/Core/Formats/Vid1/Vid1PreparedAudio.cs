using System.Globalization;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Replays bounded selected-track PCM from an owned streaming decoder over retained VID1 input.</summary>
/// <remarks>Readiness retains one complete frame. Only verified output EOF publishes a length; replay drains the
/// previous process before reusing its input cursor. Shared owns both PCM conversion and process retirement.</remarks>
internal sealed class Vid1PreparedAudio : ISeekableAudioSource, IAudioAnalysisIdentityProvider
{
    /// <summary>The selected-track remux and actual FFmpeg PCM16 command used for every replay.</summary>
    internal const string DecoderRecipe = "vid1-track-ogg-remux/v2;" +
        "-loglevel error -f ogg -i pipe:0 -f s16le -acodec pcm_s16le pipe:1";

    private const string AnalysisRecipe = DecoderRecipe + ";PcmStreamAudioSource/signed16le-to-float32/v1";
    private readonly string _analysisRecipe;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly float[] _firstFrame;
    private readonly float[] _discard;
    private readonly Func<CancellationToken, ValueTask<byte[]?>>? _readDecoderIdentity;
    private Func<CancellationToken, Task<(Stream Output, IAsyncDisposable Owner)>>? _openAsync;
    private CancellationTokenSource? _processCancellation;
    private IAsyncDisposable? _processOwner;
    private PcmStreamAudioSource? _pcm;
    private Task? _preparation;
    private Task? _retirement;
    private long _frameCount = -1;
    private long _framePosition;
    private long _decodedPosition;
    private bool _pendingFrame;
    private bool _closed;
    private bool _ready;
    private bool _faulted;

    /// <summary>Captures the original PCM format without opening a process or creating scratch files.</summary>
    /// <param name="sampleRate">The selected track's positive PCM frame rate.</param>
    /// <param name="channels">The original interleaved channel count supported by Shared PCM.</param>
    /// <param name="readDecoderIdentity">Optional identity for the exact executable captured before the first process.
    /// The same reader must reject changed dependencies after replay; unknown injected producers remain uncached.</param>
    /// <param name="trackIndex">The original nonnegative soundtrack ordinal, included in waveform identity.</param>
    internal Vid1PreparedAudio(int sampleRate, int channels,
        Func<CancellationToken, ValueTask<byte[]?>>? readDecoderIdentity = null, int trackIndex = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(trackIndex);
        _analysisRecipe = string.Create(CultureInfo.InvariantCulture, $"{AnalysisRecipe};track={trackIndex}");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, 32);
        SampleRate = sampleRate;
        Channels = channels;
        _readDecoderIdentity = readDecoderIdentity;
        _firstFrame = new float[channels];
        var discardSamples = PcmStreamAudioSource.MaximumBufferBytes / sizeof(float);
        _discard = new float[discardSamples - discardSamples % channels];
    }

    /// <inheritdoc />
    public int SampleRate { get; }
    /// <inheritdoc />
    public int Channels { get; }
    /// <summary>The actual complete-frame extent, unknown until aligned output EOF and successful decoder completion.</summary>
    public long? FrameCount
    {
        get
        {
            var count = Interlocked.Read(ref _frameCount);
            return count >= 0 ? count : null;
        }
    }
    /// <inheritdoc />
    public DecodedMediaSeekKind SeekKind => DecodedMediaSeekKind.Replay;
    /// <inheritdoc />
    public long FramePosition => Interlocked.Read(ref _framePosition);

    /// <summary>Identifies the admitted remux, PCM16 decoder and float conversion without consuming any audio.</summary>
    /// <param name="cancellationToken">Cancels bounded identity work without changing the playback cursor.</param>
    /// <returns>A complete implementation/dependency key, or null for an unknown or changed external decoder.</returns>
    /// <remarks>Identity shares the existing operation gate so replay and disposal cannot retire its process or input
    /// before the identity request drains. Cancellation does not fault the PCM cursor or discard its pending frame.
    /// Executable identity is revalidated at lookup against the stamp preceding the first process, including after replay.
    /// A key already returned cannot be revoked if the executable changes later during that same analysis.</remarks>
    public async ValueTask<AudioWaveformCacheKey?> GetAnalysisIdentityAsync(
        CancellationToken cancellationToken = default)
    {
        using var operation = CreateOperationCancellation(cancellationToken);
        var entered = false;
        try
        {
            await _operations.WaitAsync(operation.Token).ConfigureAwait(false);
            entered = true;
            ValidateReady();
            if (_readDecoderIdentity is null)
            {
                return null;
            }
            var externalIdentity = await _readDecoderIdentity(operation.Token).ConfigureAwait(false);
            operation.Token.ThrowIfCancellationRequested();
            if (externalIdentity is not { Length: > 0 })
            {
                return null;
            }
            var identity = ManagedAudioAnalysisIdentity.Create(_analysisRecipe, externalIdentity);
            operation.Token.ThrowIfCancellationRequested();
            return identity;
        }
        catch (NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            operation.Token.ThrowIfCancellationRequested();
            return null;
        }
        catch (OperationCanceledException failure)
        {
            ThrowCallerCancellation(failure, cancellationToken);
            throw;
        }
        finally
        {
            if (entered)
            {
                _operations.Release();
            }
        }
    }

    /// <summary>Starts one decoder and stages its first complete PCM frame without decoding the remaining track.</summary>
    /// <param name="openAsync">Opens a fresh frame-zero PCM16 stream and transfers its owner. The borrowed output
    /// must return EOF only after successful producer/process completion, as Shared's StandardOutput does.
    /// A failed factory retains any unfinished owner under StreamingMediaProcess.RetirementDataKey.</param>
    /// <param name="cancellationToken">Cancels this readiness operation; later cancellation does not stop playback.</param>
    /// <returns>Completion when a complete frame is ready, preserving public frame position zero.</returns>
    internal Task PrepareAsync(Func<CancellationToken, Task<(Stream Output, IAsyncDisposable Owner)>> openAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(openAsync);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (_preparation is not null)
            {
                throw new InvalidOperationException("VID1 audio preparation has already started.");
            }
            _openAsync = openAsync;
            _preparation = PrepareCoreAsync(cancellationToken);
            return _preparation;
        }
    }

    /// <summary>Reads available complete frames, including the staged first frame exactly once.</summary>
    /// <param name="samples">A positive interleaved destination aligned to Channels.</param>
    /// <param name="cancellationToken">Cancels reading and drains the failed process before returning.</param>
    /// <returns>The number of samples read, or zero at verified EOF.</returns>
    public async ValueTask<int> ReadAsync(Memory<float> samples, CancellationToken cancellationToken = default)
    {
        if (samples.Length == 0 || samples.Length % Channels != 0)
        {
            throw new ArgumentException("VID1 PCM output requires a positive whole-frame buffer.", nameof(samples));
        }
        using var operation = CreateOperationCancellation(cancellationToken);
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ValidateReady();
            if (_faulted)
            {
                throw new InvalidOperationException("A failed VID1 audio stream requires an explicit seek before reading.");
            }
            try
            {
                var count = await ReadCoreAsync(samples, operation.Token).ConfigureAwait(false);
                operation.Token.ThrowIfCancellationRequested();
                Interlocked.Exchange(ref _framePosition, _decodedPosition);
                return count;
            }
            catch (Exception failure)
            {
                await RetireAfterFailureAsync(failure).ConfigureAwait(false);
                ThrowCallerCancellation(failure, cancellationToken);
                throw;
            }
        }
        finally
        {
            _operations.Release();
        }
    }

    /// <summary>Drains the obsolete decoder, reopens the same input and discards bounded PCM blocks to the requested frame.</summary>
    /// <param name="frameIndex">A nonnegative frame index, clamped to the actual EOF when reached.</param>
    /// <param name="cancellationToken">Cancels replay and drains its decoder before returning failure.</param>
    /// <returns>The reached complete-frame index, published only after replay succeeds.</returns>
    public async ValueTask<long> SeekAsync(long frameIndex, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        using var operation = CreateOperationCancellation(cancellationToken);
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ValidateReady();
            _faulted = true;
            try
            {
                await RetireCurrentAsync().ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                failure.Data[StreamingMediaProcess.RetirementDataKey] = this;
                ThrowCallerCancellation(failure, cancellationToken);
                throw;
            }
            try
            {
                operation.Token.ThrowIfCancellationRequested();
                await OpenCoreAsync(operation.Token).ConfigureAwait(false);
                var target = FrameCount is { } known ? Math.Min(frameIndex, known) : frameIndex;
                while (_decodedPosition < target)
                {
                    var frames = (int)Math.Min(target - _decodedPosition, _discard.Length / Channels);
                    if (await ReadCoreAsync(_discard.AsMemory(0, frames * Channels), operation.Token)
                            .ConfigureAwait(false) == 0)
                    {
                        break;
                    }
                }
                operation.Token.ThrowIfCancellationRequested();
                Interlocked.Exchange(ref _framePosition, _decodedPosition);
                _faulted = false;
                return _decodedPosition;
            }
            catch (Exception failure)
            {
                await RetireAfterFailureAsync(failure).ConfigureAwait(false);
                ThrowCallerCancellation(failure, cancellationToken);
                throw;
            }
        }
        finally
        {
            _operations.Release();
        }
    }

    /// <summary>Closes admission, cancels active work and shares retryable retirement without releasing a live process's input.</summary>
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

    /// <summary>Publishes preparation before callbacks and serializes it with all later cursor operations.</summary>
    /// <param name="cancellationToken">The readiness caller's original token.</param>
    private async Task PrepareCoreAsync(CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        using var operation = CreateOperationCancellation(cancellationToken);
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            try
            {
                await OpenCoreAsync(operation.Token).ConfigureAwait(false);
                operation.Token.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_closed, this);
                    _ready = true;
                }
            }
            catch (Exception failure)
            {
                await RetireAfterFailureAsync(failure).ConfigureAwait(false);
                ThrowCallerCancellation(failure, cancellationToken);
                throw;
            }
        }
        finally
        {
            _operations.Release();
        }
    }

    /// <summary>Owns a replacement before validating its output and retains a single frame for bounded readiness.</summary>
    /// <param name="token">Cancels only this open/readiness operation, without retaining the caller registration afterwards.</param>
    private async Task OpenCoreAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _processCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        using var registration = token.UnsafeRegister(static state => ((CancellationTokenSource)state!).Cancel(),
            _processCancellation);
        try
        {
            var opened = await _openAsync!(_processCancellation.Token).ConfigureAwait(false);
            _processOwner = opened.Owner ?? throw new InvalidDataException("VID1 PCM has no decoder owner.");
            token.ThrowIfCancellationRequested();
            _pcm = PcmStreamAudioSource.CreateStreaming(opened.Output, SampleRate, Channels,
                PcmSampleEncoding.Signed16LittleEndian, leaveOpen: true);
            var count = await _pcm.ReadAsync(_firstFrame, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (count != Channels)
            {
                throw new InvalidDataException("VID1 audio decoded no complete PCM frame.");
            }
            _decodedPosition = 0;
            _pendingFrame = true;
        }
        catch (Exception failure)
        {
            if (_processOwner is null && failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable owner)
            {
                _processOwner = owner;
            }
            throw;
        }
    }

    /// <summary>Reads one bounded block and validates any newly observed immutable complete-frame extent.</summary>
    /// <param name="samples">The caller or replay buffer containing complete frames.</param>
    /// <param name="token">Cancels the read before accepting its position.</param>
    /// <returns>The available interleaved sample count.</returns>
    private async ValueTask<int> ReadCoreAsync(Memory<float> samples, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_pendingFrame)
        {
            _firstFrame.AsMemory().CopyTo(samples);
            _pendingFrame = false;
            _decodedPosition = 1;
            return Channels;
        }
        var count = await _pcm!.ReadAsync(samples, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var next = checked(_decodedPosition + count / Channels);
        if (FrameCount is { } known && (next > known || (count == 0 && next != known)))
        {
            throw new InvalidDataException("VID1 replay changed the verified PCM extent.");
        }
        if (count == 0)
        {
            if (_pcm.FrameCount != next)
            {
                throw new InvalidDataException("VID1 PCM ended without a verified complete-frame extent.");
            }
            Interlocked.Exchange(ref _frameCount, next);
        }
        _decodedPosition = next;
        return count;
    }

    /// <summary>Creates per-operation cancellation while lifetime admission and CTS disposal are synchronized.</summary>
    /// <param name="token">The current caller token, which is not retained after its operation.</param>
    /// <returns>A linked source owned by the current operation.</returns>
    private CancellationTokenSource CreateOperationCancellation(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            return CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        }
    }

    /// <summary>Rejects unpublished or retired cursors after acquiring the serial operation gate.</summary>
    private void ValidateReady()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (!_ready)
            {
                throw new InvalidOperationException("VID1 audio preparation has not completed.");
            }
        }
    }

    /// <summary>Preserves the operation failure and its retry owner if ordered process retirement also fails.</summary>
    /// <param name="failure">The original producer/read/replay failure.</param>
    private async Task RetireAfterFailureAsync(Exception failure)
    {
        _faulted = true;
        try
        {
            await RetireCurrentAsync().ConfigureAwait(false);
            failure.Data.Remove(StreamingMediaProcess.RetirementDataKey);
        }
        catch (Exception cleanup)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = this;
            failure.Data["Vid1PreparedAudio.CleanupFailure"] = cleanup;
        }
    }

    /// <summary>Cancels and drains the process before forgetting its retry handle or opening another input cursor.</summary>
    private async Task RetireCurrentAsync()
    {
        if (_processCancellation is not null)
        {
            await _processCancellation.CancelAsync().ConfigureAwait(false);
        }
        if (_pcm is not null)
        {
            await _pcm.DisposeAsync().ConfigureAwait(false);
            _pcm = null;
        }
        if (_processOwner is not null)
        {
            await _processOwner.DisposeAsync().ConfigureAwait(false);
            _processOwner = null;
        }
        _processCancellation?.Dispose();
        _processCancellation = null;
        _pendingFrame = false;
    }

    /// <summary>Drains admitted work before the retryable process release and final lifetime-token retirement.</summary>
    private async Task RetireAsync()
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (_preparation is not null)
        {
            try
            {
                await _preparation.ConfigureAwait(false);
            }
            catch
            {
                // Preparation reports its original failure; the retained process below still requires retirement.
            }
        }
        await _operations.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await RetireCurrentAsync().ConfigureAwait(false);
            _lifetime.Dispose();
        }
        finally
        {
            _operations.Release();
        }
    }

    /// <summary>Preserves the caller's cancellation identity along with any required retry handle.</summary>
    /// <param name="failure">The operation failure, potentially carrying process-retirement data.</param>
    /// <param name="token">The original caller token.</param>
    private static void ThrowCallerCancellation(Exception failure, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            var canceled = new OperationCanceledException("VID1 audio operation was canceled.", failure, token);
            foreach (System.Collections.DictionaryEntry entry in failure.Data)
            {
                canceled.Data[entry.Key] = entry.Value;
            }
            throw canceled;
        }
    }
}
