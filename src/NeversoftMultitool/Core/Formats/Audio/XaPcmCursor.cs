using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Reads one prepared XA channel or raw sound-group stream with bounded PCM and predictor storage.</summary>
/// <remarks>The input is borrowed, immutable, zero-based and seekable. Its caller serializes reads and seeks.
/// Sectored playback supports one fixed four-bit coding throughout the selected original channel.</remarks>
internal sealed class XaPcmCursor
{
    private readonly Stream _input;
    private readonly long _length;
    private readonly byte[] _encoded = new byte[XaDecoder.SectorSize];
    private readonly List<short> _samples = new(XaDecoder.SamplesPerSector);
    private readonly double[,] _history;
    private readonly byte _coding;
    private long _nextOffset;
    private int _sampleOffset;
    private bool _faulted;

    /// <summary>Admits complete headers and verified four-bit coding before any existing kernel can run.</summary>
    /// <param name="input">The borrowed readable, seekable input whose complete range begins at zero.</param>
    /// <param name="cancellationToken">Cancels bounded header admission.</param>
    /// <exception cref="ArgumentException">The input cannot be read and sought.</exception>
    /// <exception cref="InvalidDataException">An identifiable sectored input has an invalid complete layout.</exception>
    /// <exception cref="NotSupportedException">The layout is unrecognized, has multiple channels or uses unsupported coding.</exception>
    /// <exception cref="OperationCanceledException">The original request is canceled.</exception>
    /// <remarks>Valid sectored input must contain one original channel. Raw fallback keeps the legacy integral
    /// 128-byte discriminator and stereo 37800 Hz interpretation, including malformed aligned sector input.</remarks>
    internal XaPcmCursor(Stream input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        if (!input.CanRead || !input.CanSeek)
        {
            throw new ArgumentException("XA playback requires a readable, seekable input.", nameof(input));
        }

        _input = input;
        _length = input.Length;
        var descriptions = XaStreamConverter.ReadChannels(input, _length, cancellationToken);
        if (descriptions is not null)
        {
            if (descriptions.Count != 1)
            {
                throw new NotSupportedException("XA playback requires one prepared original channel.");
            }

            var selected = descriptions.Single();
            ChannelNumber = selected.Key;
            _coding = selected.Value.Coding;
            ValidateCoding(cancellationToken);
            SampleRate = (selected.Value.Coding & 0x04) != 0 ? 18900 : 37800;
            Channels = (selected.Value.Coding & 0x01) != 0 ? 2 : 1;
            FrameCount = checked(selected.Value.Sectors * (XaDecoder.SamplesPerSector / Channels));
        }
        else if (_length >= XaDecoder.SoundGroupSize && _length % XaDecoder.SoundGroupSize == 0)
        {
            SampleRate = 37800;
            Channels = 2;
            FrameCount = checked(_length / XaDecoder.SoundGroupSize * (XaDecoder.SamplesPerSoundGroup / Channels));
        }
        else
        {
            RejectUnrecognized(cancellationToken);
            throw new NotSupportedException("Input is not a recognized XA audio layout.");
        }

        _history = new double[Channels, 2];
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>The original channel byte, or null for the raw stereo interpretation.</summary>
    internal byte? ChannelNumber { get; }

    /// <summary>The first selected sector's rate, or 37800 for raw groups.</summary>
    internal int SampleRate { get; }

    /// <summary>The first selected sector's interleaving, or stereo for raw groups.</summary>
    internal int Channels { get; }

    /// <summary>The exact complete PCM frame count without a decoded-array size limit.</summary>
    internal long FrameCount { get; }

    /// <summary>The next complete frame after a successful read or seek.</summary>
    internal long FramePosition { get; private set; }

    /// <summary>Reads complete normalized PCM frames while retaining at most one decoded sector.</summary>
    /// <param name="samples">Caller-owned interleaved storage aligned to the selected channel count.</param>
    /// <param name="cancellationToken">Cancels source reads and bounded decoding.</param>
    /// <returns>The original starting frame, complete frame count and exact tick-based timestamp.</returns>
    /// <exception cref="ArgumentException">The destination cannot hold complete channel frames.</exception>
    /// <exception cref="InvalidOperationException">A previous interrupted operation requires a successful seek.</exception>
    /// <exception cref="OperationCanceledException">Decoding is canceled; partially updated cursor state must be reset.</exception>
    internal DecodedAudioReadResult Read(Span<float> samples, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (samples.Length % Channels != 0)
        {
            throw new ArgumentException("The PCM destination must contain complete channel frames.", nameof(samples));
        }
        if (_faulted)
        {
            throw new InvalidOperationException("Seek the XA PCM cursor after an interrupted read or seek.");
        }

        var start = FramePosition;
        var written = 0;
        try
        {
            while (written < samples.Length && FramePosition < FrameCount)
            {
                EnsurePending(cancellationToken);
                var count = Math.Min(samples.Length - written, _samples.Count - _sampleOffset);
                for (var index = 0; index < count; index++)
                {
                    samples[written + index] = _samples[_sampleOffset + index] / 32768f;
                }
                cancellationToken.ThrowIfCancellationRequested();
                _sampleOffset += count;
                FramePosition += count / Channels;
                written += count;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new DecodedAudioReadResult(start, written / Channels, MediaSampleTime.FromFrames(start, SampleRate));
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Replays original predictor history to an exact complete frame, including exclusive EOF.</summary>
    /// <param name="frameIndex">The desired next frame from zero through FrameCount.</param>
    /// <param name="cancellationToken">Cancels replay before the cursor becomes readable again.</param>
    /// <exception cref="ArgumentOutOfRangeException">The requested frame is outside the admitted timeline.</exception>
    /// <exception cref="OperationCanceledException">Replay is canceled; another successful seek is required.</exception>
    internal void Seek(long frameIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frameIndex, FrameCount);
        _faulted = true;
        _nextOffset = 0;
        _sampleOffset = 0;
        _samples.Clear();
        Array.Clear(_history);
        FramePosition = 0;
        while (FramePosition < frameIndex)
        {
            EnsurePending(cancellationToken);
            var frames = (int)Math.Min(frameIndex - FramePosition, (_samples.Count - _sampleOffset) / Channels);
            _sampleOffset += frames * Channels;
            FramePosition += frames;
        }
        cancellationToken.ThrowIfCancellationRequested();
        _faulted = false;
    }

    /// <summary>Requires the same supported coding in every selected sector before publishing the decoder.</summary>
    /// <param name="cancellationToken">Cancels each eight-byte header read.</param>
    /// <exception cref="NotSupportedException">A selected sector uses unsupported or changing coding.</exception>
    private void ValidateCoding(CancellationToken cancellationToken)
    {
        Span<byte> header = stackalloc byte[XaDecoder.SubheaderSize];
        for (long offset = 0; offset < _length; offset += XaDecoder.SectorSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _input.Position = offset;
            _input.ReadExactly(header);
            cancellationToken.ThrowIfCancellationRequested();
            if ((header[2] & XaDecoder.SubmodeAudio) != 0 && header[1] == ChannelNumber)
            {
                RequireSupportedCoding(header[3]);
                if (header[3] != _coding)
                {
                    throw new NotSupportedException("XA playback requires fixed coding throughout the selected channel.");
                }
            }
        }
    }

    /// <summary>Distinguishes an identifiable broken sector layout from unrelated bytes after raw fallback declines.</summary>
    /// <param name="cancellationToken">Cancels the bounded prefix read.</param>
    /// <exception cref="InvalidDataException">The original audio-sector marker identifies a malformed complete layout.</exception>
    private void RejectUnrecognized(CancellationToken cancellationToken)
    {
        if (_length < XaDecoder.SubheaderSize)
        {
            return;
        }
        Span<byte> header = stackalloc byte[XaDecoder.SubheaderSize];
        _input.Position = 0;
        _input.ReadExactly(header);
        cancellationToken.ThrowIfCancellationRequested();
        if ((header[2] & XaDecoder.SubmodeAudio) != 0 && header[..4].SequenceEqual(header[4..]))
        {
            throw new InvalidDataException("Recognized XA input has an incomplete or invalid sector layout.");
        }
    }

    /// <summary>Decodes only the next needed group or matching sector with continuous predictor history.</summary>
    /// <param name="cancellationToken">Cancels encoded reads and the existing sound-group kernel boundaries.</param>
    /// <exception cref="InvalidDataException">The immutable input no longer matches its admitted headers or sample count.</exception>
    private void EnsurePending(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_sampleOffset < _samples.Count)
        {
            return;
        }
        _samples.Clear();
        _sampleOffset = 0;
        if (ChannelNumber is null && _nextOffset < _length)
        {
            _input.Position = _nextOffset;
            _input.ReadExactly(_encoded.AsSpan(0, XaDecoder.SoundGroupSize));
            cancellationToken.ThrowIfCancellationRequested();
            XaDecoder.DecodeSoundGroup(_encoded, 0, _history, true, _samples);
            cancellationToken.ThrowIfCancellationRequested();
            _nextOffset += XaDecoder.SoundGroupSize;
            return;
        }
        while (_nextOffset < _length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _input.Position = _nextOffset;
            _input.ReadExactly(_encoded.AsSpan(0, XaDecoder.SubheaderSize));
            cancellationToken.ThrowIfCancellationRequested();
            _nextOffset += XaDecoder.SectorSize;
            if (!_encoded.AsSpan(0, 4).SequenceEqual(_encoded.AsSpan(4, 4)))
            {
                throw new InvalidDataException("Prepared XA sector headers changed after admission.");
            }
            if ((_encoded[2] & XaDecoder.SubmodeAudio) == 0 || _encoded[1] != ChannelNumber)
            {
                continue;
            }
            RequireSupportedCoding(_encoded[3]);
            if (_encoded[3] != _coding)
            {
                throw new InvalidDataException("Prepared XA sector coding changed after admission.");
            }
            _input.ReadExactly(_encoded.AsSpan(XaDecoder.SubheaderSize));
            cancellationToken.ThrowIfCancellationRequested();
            XaDecoder.DecodeSector(_encoded, _history, Channels == 2, _samples, cancellationToken);
            return;
        }
        throw new InvalidDataException("XA input ended before its admitted PCM frame count.");
    }

    /// <summary>Admits only the four-bit mono/stereo and 37800/18900 modes implemented by the current kernel.</summary>
    /// <param name="coding">The exact selected-sector coding byte, without masking unsupported flags.</param>
    /// <exception cref="NotSupportedException">Eight-bit, emphasis or reserved coding is not implemented.</exception>
    private static void RequireSupportedCoding(byte coding)
    {
        if (coding is not (0x00 or 0x01 or 0x04 or 0x05))
        {
            throw new NotSupportedException($"XA coding byte 0x{coding:X2} is not supported by the four-bit decoder.");
        }
    }
}
