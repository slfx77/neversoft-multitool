using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Decodes the legacy VAGp mono interpretation with one encoded block and one predictor/sample window.</summary>
/// <remarks>The immutable zero-based input is borrowed. The owner serializes calls and closes the input after decoder retirement.</remarks>
internal sealed class VagPcmCursor
{
    private readonly Stream _input;
    private readonly VagPlaybackProfile _profile;
    private readonly byte[] _encoded = new byte[SpuAdpcm.BlockSize];
    private readonly short[] _samples = new short[SpuAdpcm.SamplesPerBlock];
    private int _nextBlock;
    private int _sampleOffset = SpuAdpcm.SamplesPerBlock;
    private int _previous1;
    private int _previous2;
    private bool _ended;
    private bool _faulted;

    /// <summary>Admits the unchanged bounded header without scanning or allocating complete encoded or PCM payloads.</summary>
    /// <param name="input">The readable, seekable, borrowed original input whose complete range starts at zero.</param>
    /// <param name="cancellationToken">Cancels header admission before any codec block is read.</param>
    /// <exception cref="ArgumentException">The input cannot be read and sought.</exception>
    /// <exception cref="NotSupportedException">The legacy header or conservative playback profile is unsupported.</exception>
    /// <exception cref="InvalidDataException">A parsed declaration exceeds the retained input extent.</exception>
    /// <exception cref="IOException">Header reads or original cursor access fail.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    internal VagPcmCursor(Stream input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        if (!input.CanRead || !input.CanSeek)
        {
            throw new ArgumentException("VAGp playback requires a readable, seekable input.", nameof(input));
        }
        _input = input;
        var length = input.Length;
        Span<byte> prefix = stackalloc byte[VagPlaybackProfile.HeaderSize];
        var prefixLength = (int)Math.Min(length, prefix.Length);
        input.Position = 0;
        input.ReadExactly(prefix[..prefixLength]);
        cancellationToken.ThrowIfCancellationRequested();
        if (!VagPlaybackProfile.TryRead(prefix[..prefixLength], length, out _profile))
        {
            throw new NotSupportedException("Input is not an admitted legacy VAGp mono playback profile.");
        }
    }

    /// <summary>The exact accepted header rate; source channel/version semantics are not inferred.</summary>
    internal int SampleRate => _profile.SampleRate;

    /// <summary>The next complete mono frame after a successful read or seek.</summary>
    internal long FramePosition { get; private set; }

    /// <summary>Writes normalized PCM using the original signed-short kernel, retaining partial block output between reads.</summary>
    /// <param name="samples">Caller-owned mono PCM storage, which may be shorter than one block.</param>
    /// <param name="cancellationToken">Cancels each bounded read and kernel boundary.</param>
    /// <returns>The exact original starting frame, count and tick-based timestamp; zero count denotes EOF.</returns>
    /// <exception cref="InvalidOperationException">An interrupted operation requires a successful seek.</exception>
    /// <exception cref="IOException">The original encoded read fails or ends before an admitted complete block.</exception>
    /// <exception cref="OperationCanceledException">The original request was canceled; seek before another read.</exception>
    internal DecodedAudioReadResult Read(Span<float> samples, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_faulted)
        {
            throw new InvalidOperationException("Seek the VAGp PCM cursor after an interrupted read or seek.");
        }
        var start = FramePosition;
        var written = 0;
        try
        {
            while (written < samples.Length && EnsurePending(cancellationToken))
            {
                var count = Math.Min(samples.Length - written, _samples.Length - _sampleOffset);
                for (var index = 0; index < count; index++)
                {
                    samples[written + index] = _samples[_sampleOffset + index] / 32768f;
                }
                cancellationToken.ThrowIfCancellationRequested();
                _sampleOffset += count;
                FramePosition += count;
                written += count;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new DecodedAudioReadResult(start, written, MediaSampleTime.FromFrames(start, SampleRate));
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Reconstructs original predictor history to the requested frame, clamping at the actual first end or complete payload EOF.</summary>
    /// <param name="frameIndex">The requested nonnegative next mono frame.</param>
    /// <param name="cancellationToken">Cancels replay without publishing a readable partial position.</param>
    /// <exception cref="ArgumentOutOfRangeException">The requested frame is negative.</exception>
    /// <exception cref="IOException">Original input access or a complete block read fails.</exception>
    /// <exception cref="OperationCanceledException">Replay is canceled; another successful seek is required.</exception>
    internal void Seek(long frameIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        var target = Math.Min(frameIndex, (long)(_profile.DataSize / SpuAdpcm.BlockSize) * SpuAdpcm.SamplesPerBlock);
        _faulted = true;
        _nextBlock = 0;
        _sampleOffset = SpuAdpcm.SamplesPerBlock;
        _previous1 = 0;
        _previous2 = 0;
        _ended = false;
        FramePosition = 0;
        while (FramePosition < target && EnsurePending(cancellationToken))
        {
            var count = (int)Math.Min(target - FramePosition, _samples.Length - _sampleOffset);
            _sampleOffset += count;
            FramePosition += count;
        }
        cancellationToken.ThrowIfCancellationRequested();
        _faulted = false;
    }

    /// <summary>Reads only the next necessary complete block and includes the first end-marked block in the authored timeline.</summary>
    /// <param name="cancellationToken">Cancels before and after the sixteen-byte read and scalar decoder.</param>
    /// <returns>Whether pending samples remain; declared partial tails, post-end padding and post-declaration suffixes are ignored.</returns>
    /// <exception cref="IOException">The original complete block cannot be read.</exception>
    /// <exception cref="OperationCanceledException">The original operation was canceled after bounded work drained.</exception>
    private bool EnsurePending(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_sampleOffset < _samples.Length)
        {
            return true;
        }
        if (_ended || _nextBlock >= _profile.DataSize / SpuAdpcm.BlockSize)
        {
            return false;
        }
        _input.Position = VagPlaybackProfile.HeaderSize + (long)_nextBlock * SpuAdpcm.BlockSize;
        _input.ReadExactly(_encoded);
        cancellationToken.ThrowIfCancellationRequested();
        SpuAdpcm.DecodeBlock(_encoded, ref _previous1, ref _previous2, _samples);
        cancellationToken.ThrowIfCancellationRequested();
        _nextBlock++;
        _sampleOffset = 0;
        _ended = (_encoded[1] & SpuAdpcm.FlagEnd) != 0;
        return true;
    }
}
