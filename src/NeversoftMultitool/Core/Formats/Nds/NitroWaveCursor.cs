namespace NeversoftMultitool.Core.Formats.Nds;

/// <summary>Reads one bounded Nitro channel block while borrowing a serialized seekable source.</summary>
/// <remarks>Fixed encoded and decoded caches retain unused high nibbles across arbitrary sample windows.
/// Each refill seeks its own offset so two channel cursors may alternate over the same borrowed stream.</remarks>
internal sealed class NitroWaveCursor
{
    private readonly Stream _input;
    private readonly NitroWaveType _waveType;
    private readonly byte[] _encoded = new byte[4096];
    private readonly short[] _samples = new short[8192];
    private long _position;
    private int _remaining;
    private int _sampleAt;
    private int _sampleCount;
    private bool _initialized;
    private short _predictor;
    private int _index;

    /// <summary>Creates one reusable channel cursor without taking stream ownership or reading any bytes.</summary>
    /// <param name="input">Borrowed readable, seekable source; callers serialize access.</param>
    /// <param name="waveType">PCM8, PCM16 or Nintendo DS ADPCM.</param>
    internal NitroWaveCursor(Stream input, NitroWaveType waveType)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead || !input.CanSeek)
        {
            throw new ArgumentException("Nitro input must be readable and seekable.", nameof(input));
        }
        if (waveType is not (NitroWaveType.Pcm8 or NitroWaveType.Pcm16 or NitroWaveType.Adpcm))
        {
            throw new ArgumentOutOfRangeException(nameof(waveType));
        }
        _input = input;
        _waveType = waveType;
    }

    /// <summary>Selects one complete available encoded span and discards the previous block's state and cached samples.</summary>
    /// <param name="start">Absolute source byte offset, including the ADPCM header when present.</param>
    /// <param name="length">Available encoded bytes within the borrowed source.</param>
    internal void Reset(long start, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        var sourceLength = _input.Length;
        // Legacy channel slicing reports this late-start failure without a parameter name.
#pragma warning disable CA1512, CA2208, S3928 // Preserve the exact legacy AsSpan ErrorMessage pinned by the source-conversion regression.
        if (start > sourceLength)
        {
            throw new ArgumentOutOfRangeException();
        }
#pragma warning restore CA1512, CA2208, S3928
        if (length > sourceLength - start)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }
        _position = start;
        _remaining = length;
        _sampleAt = 0;
        _sampleCount = 0;
        _initialized = false;
        _predictor = 0;
        _index = 0;
    }

    /// <summary>Copies the next samples, preserving continuous ADPCM state and any unused decoded samples.</summary>
    /// <param name="destination">Caller-owned sample window, which may have an odd length.</param>
    /// <param name="token">Cancels before source access, between partial reads and before copying decoded samples.</param>
    /// <returns>Samples written, or zero after the selected span is exhausted.</returns>
    internal int Read(Span<short> destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var written = 0;
        while (written < destination.Length)
        {
            token.ThrowIfCancellationRequested();
            if (_sampleAt == _sampleCount && !Refill(token))
            {
                break;
            }
            token.ThrowIfCancellationRequested();
            var count = Math.Min(destination.Length - written, _sampleCount - _sampleAt);
            _samples.AsSpan(_sampleAt, count).CopyTo(destination[written..]);
            _sampleAt += count;
            written += count;
        }
        return written;
    }

    /// <summary>Decodes at most one fixed encoded window after initializing the current ADPCM block exactly once.</summary>
    private bool Refill(CancellationToken token)
    {
        if (_waveType == NitroWaveType.Adpcm && !_initialized)
        {
            if (_remaining <= NitroAdpcm.HeaderSize)
            {
                _remaining = 0;
                return false;
            }
            ReadEncoded(_encoded.AsSpan(0, NitroAdpcm.HeaderSize), token);
            NitroAdpcm.Initialize(_encoded, out _predictor, out _index);
            _initialized = true;
        }
        var count = Math.Min(_encoded.Length, _remaining);
        if (_waveType == NitroWaveType.Pcm16)
        {
            count &= ~1;
        }
        if (count == 0)
        {
            _remaining = 0;
            return false;
        }
        ReadEncoded(_encoded.AsSpan(0, count), token);
        _sampleCount = _waveType == NitroWaveType.Adpcm
            ? NitroAdpcm.DecodePayload(_encoded.AsSpan(0, count), _samples, ref _predictor, ref _index)
            : SwavFile.DecodePcm(_waveType, _encoded.AsSpan(0, count), _samples);
        _sampleAt = 0;
        return true;
    }

    /// <summary>Seeks the cursor's own position and completes one bounded encoded window without owning the stream.</summary>
    private void ReadEncoded(Span<byte> destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _input.Position = _position;
        var read = 0;
        while (read < destination.Length)
        {
            token.ThrowIfCancellationRequested();
            var count = _input.Read(destination[read..]);
            if (count == 0)
            {
                throw new EndOfStreamException("Nitro encoded data ended before its selected span.");
            }
            read += count;
        }
        token.ThrowIfCancellationRequested();
        _position += read;
        _remaining -= read;
    }
}
