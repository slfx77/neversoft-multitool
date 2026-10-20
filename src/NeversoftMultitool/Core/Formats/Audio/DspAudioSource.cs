using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>One independently positioned authored-pass DSP cursor for Shared playback and waveform analysis.</summary>
/// <remarks>Calls are serialized by the Shared session. The encoded input transfers on entry unless explicitly borrowed.</remarks>
internal sealed class DspAudioSource : ISeekableAudioSource, IAudioAnalysisIdentityProvider
{
    private static readonly object UnrecognizedInputMarker = new();
    private const string AnalysisRecipe = "nmt-dsp-mono-v1;96-byte-header;8-byte-frame;14-samples;wide-q11-half-up;authored-pass;float-divide-32768";
    private readonly Stream _input;
    private readonly MediaInputOwner? _inputOwner;
    private readonly WiiDspAudioProbeResult _profile;
    private readonly byte[] _header = new byte[WiiDspAudio.HeaderSize];
    private readonly byte[] _encoded = new byte[WiiDspAudio.PlaybackFrameSize];
    private readonly short[] _samples = new short[WiiDspAudio.PlaybackSamplesPerFrame];
    private readonly short[] _coefficients = new short[16];
    private int _history1;
    private int _history2;
    private int _sampleOffset;
    private int _pendingSamples;
    private bool _disposed;
    private bool _faulted;

    /// <summary>Checks the complete original encoded stream before exposing a known playable extent.</summary>
    /// <remarks>Failed construction retains a failed input close under the existing provider partial-retirement key.</remarks>
    internal DspAudioSource(Stream input, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        _input = input;
        _inputOwner = leaveOpen ? null : new MediaInputOwner(input);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!input.CanRead || !input.CanSeek)
            {
                throw new ArgumentException("DSP playback requires a readable, seekable input.", nameof(input));
            }
            _profile = WiiDspAudio.AdmitPlayback(input, _header, cancellationToken)
                ?? throw CreateUnrecognizedInput();
            WiiDspAudio.InitializePlaybackState(_header, _coefficients, out _history1, out _history2);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception failure)
        {
            try { DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch (Exception cleanup)
            {
                failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] = this;
                failure.Data["DspAudioSource.CleanupFailure"] = cleanup;
            }
            throw;
        }
    }

    /// <summary>Distinguishes this adapter's clean content decline from original input failures of the same exception type.</summary>
    internal static bool IsUnrecognizedInput(Exception failure) => failure.Data.Contains(UnrecognizedInputMarker);

    private static NotSupportedException CreateUnrecognizedInput()
    {
        var failure = new NotSupportedException("Input is not an admitted Nintendo DSP-ADPCM stream.");
        failure.Data[UnrecognizedInputMarker] = true;
        return failure;
    }

    /// <summary>The validated original mono rate.</summary>
    public int SampleRate => _profile.SampleRate;
    /// <summary>The implemented headered DSP interpretation is mono.</summary>
    public int Channels => 1;
    /// <summary>The exact authored extent; loop flags do not cause repetition.</summary>
    public long? FrameCount => _profile.SampleCount;
    /// <summary>Seeking replays the same predictor recurrence from the original header state.</summary>
    public DecodedMediaSeekKind SeekKind => DecodedMediaSeekKind.Replay;
    /// <summary>The next complete mono frame after a successful read or seek.</summary>
    public long FramePosition { get; private set; }

    /// <summary>Writes normalized PCM into caller-owned storage using one pending decoded frame.</summary>
    public ValueTask<int> ReadAsync(Memory<float> samples, CancellationToken cancellationToken = default)
    {
        Validate(cancellationToken);
        if (_faulted)
        {
            throw new InvalidOperationException("Seek the DSP source after an interrupted read or seek.");
        }
        var written = 0;
        try
        {
            while (written < samples.Length && EnsurePending(cancellationToken))
            {
                var count = Math.Min(samples.Length - written, _pendingSamples - _sampleOffset);
                for (var index = 0; index < count; index++)
                {
                    samples.Span[written + index] = _samples[_sampleOffset + index] / 32768f;
                }
                cancellationToken.ThrowIfCancellationRequested();
                _sampleOffset += count;
                FramePosition += count;
                written += count;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(written);
        }
        catch { _faulted = true; throw; }
    }

    /// <summary>Reconstructs exact source history to any complete sample, clamping requests at authored EOF.</summary>
    public ValueTask<long> SeekAsync(long frameIndex, CancellationToken cancellationToken = default)
    {
        Validate(cancellationToken);
        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        var target = Math.Min(frameIndex, _profile.SampleCount);
        _faulted = true;
        _input.Position = WiiDspAudio.HeaderSize;
        WiiDspAudio.InitializePlaybackState(_header, _coefficients, out _history1, out _history2);
        FramePosition = 0;
        _sampleOffset = 0;
        _pendingSamples = 0;
        while (FramePosition < target && EnsurePending(cancellationToken))
        {
            var count = (int)Math.Min(target - FramePosition, _pendingSamples - _sampleOffset);
            _sampleOffset += count;
            FramePosition += count;
        }
        cancellationToken.ThrowIfCancellationRequested();
        _faulted = false;
        return ValueTask.FromResult(FramePosition);
    }

    /// <summary>Returns the managed PCM recipe without reading or moving this cursor.</summary>
    public ValueTask<AudioWaveformCacheKey?> GetAnalysisIdentityAsync(CancellationToken cancellationToken = default)
    {
        Validate(cancellationToken);
        try
        {
            var identity = ManagedAudioAnalysisIdentity.Create(AnalysisRecipe);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<AudioWaveformCacheKey?>(identity);
        }
        catch (NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<AudioWaveformCacheKey?>(null);
        }
    }

    /// <summary>Closes admission permanently while retaining a failed input close for explicit retry.</summary>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _inputOwner?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    /// <summary>Rejects new decoder work after retirement or caller cancellation.</summary>
    private void Validate(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Decodes only the next needed frame, retaining its unused samples without interpreting padding.</summary>
    private bool EnsurePending(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_sampleOffset < _pendingSamples)
        {
            return true;
        }
        if (FramePosition >= _profile.SampleCount)
        {
            return false;
        }
        _pendingSamples = (int)Math.Min(_samples.Length, _profile.SampleCount - FramePosition);
        WiiDspAudio.ReadPlaybackFrame(_input, _encoded, _coefficients, ref _history1, ref _history2,
            _samples.AsSpan(0, _pendingSamples), cancellationToken);
        _sampleOffset = 0;
        return true;
    }
}
