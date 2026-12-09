using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>
///     Decodes an STR soundtrack with one sector of pending PCM and continuous XA history: the sectors of the lowest XA
///     channel byte, the channel the conversion muxes (StrConverter.PrepareAudio), so preview and conversion play the
///     same sound.
/// </summary>
/// <remarks>The source is borrowed, immutable and serialized with video by the shared decoded-media session.</remarks>
internal sealed class StrPcmCursor
{
    private readonly StrSectorReader _sectors;
    private readonly byte _channel;
    private readonly byte[] _sector = new byte[StrSectorReader.SectorBytes];
    private readonly List<short> _samples = new(2 * XaDecoder.SamplesPerSector);
    private readonly double[,] _history = new double[2, 2];
    private long _nextSector;
    private int _sampleOffset;
    private bool _faulted;

    /// <summary>
    ///     Validates every audio subheader and counts the played channel's complete PCM frames without reading
    ///     compressed payloads.
    /// </summary>
    /// <param name="input">The borrowed readable, seekable STR input.</param>
    /// <param name="cancellationToken">Cancels bounded header reads before the cursor is published.</param>
    /// <exception cref="NotSupportedException">
    ///     The played channel changes sample rate between sectors; the other channels' rates do not matter.
    /// </exception>
    internal StrPcmCursor(Stream input, CancellationToken cancellationToken)
    {
        _sectors = new StrSectorReader(input, cancellationToken);
        Dictionary<byte, XaChannelLayout> channels = [];
        Span<byte> header = stackalloc byte[8];
        for (long sector = 0; sector < _sectors.SectorCount; sector++)
        {
            _sectors.Read(sector, header, cancellationToken);
            if ((header[2] & 0x04) == 0)
            {
                continue;
            }

            ValidateSubheader(header);
            channels[header[1]] = channels.TryGetValue(header[1], out var known)
                ? known.Add(header[3])
                : XaChannelLayout.First(header[3]);
        }

        if (channels.Count == 0)
        {
            throw new InvalidDataException("Recognized STR soundtrack produced no PCM samples.");
        }

        _channel = channels.Keys.Min();
        var layout = channels[_channel];
        layout.RequireSingleRate("STR soundtrack");
        SampleRate = layout.SampleRate;
        Channels = layout.Channels;
        FrameCount = layout.Frames;
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>The soundtrack's sample rate, the same in every sector of the played channel.</summary>
    internal int SampleRate { get; }

    /// <summary>Two when a sector of the played channel is stereo (mono ones go to both sides), else one.</summary>
    internal int Channels { get; }

    /// <summary>The complete PCM frame count across every audio sector, without an array-size limit.</summary>
    internal long FrameCount { get; }

    /// <summary>The next complete PCM frame after a successful read or seek.</summary>
    internal long FramePosition { get; private set; }

    /// <summary>Fills caller-owned memory with complete frames, retaining at most the current decoded sector.</summary>
    /// <param name="samples">An interleaved destination aligned to the original channel count.</param>
    /// <param name="cancellationToken">Cancels reads and decoding; an interrupted cursor requires a successful seek.</param>
    /// <returns>The actual frame range and original sample-rate-derived timestamp.</returns>
    internal DecodedAudioReadResult Read(Span<float> samples, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (samples.Length % Channels != 0)
        {
            throw new ArgumentException("The PCM destination must contain complete channel frames.", nameof(samples));
        }
        if (_faulted)
        {
            throw new InvalidOperationException("Seek the STR PCM cursor after an interrupted read or seek.");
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
            return new DecodedAudioReadResult(start, written / Channels,
                TimeSpan.FromSeconds((double)start / SampleRate));
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>Rebuilds the original continuous predictor history and skips to an exact complete PCM frame.</summary>
    /// <param name="frameIndex">The requested frame from zero through the exclusive soundtrack end.</param>
    /// <param name="cancellationToken">Cancels replay; partial predictor state is unavailable until another seek succeeds.</param>
    internal void Seek(long frameIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(frameIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frameIndex, FrameCount);
        _faulted = true;
        _nextSector = 0;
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

    /// <summary>Decodes only the played channel's next audio sector, preserving its continuous history.</summary>
    /// <param name="cancellationToken">Cancels sector reads and existing XA sound-group decoding.</param>
    private void EnsurePending(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_sampleOffset < _samples.Count)
        {
            return;
        }

        _samples.Clear();
        _sampleOffset = 0;
        while (_nextSector < _sectors.SectorCount)
        {
            _sectors.Read(_nextSector, _sector.AsSpan(0, 8), cancellationToken);
            if ((_sector[2] & 0x04) == 0 || _sector[1] != _channel)
            {
                _nextSector++;
                continue;
            }

            _sectors.Read(_nextSector, _sector, cancellationToken);
            ValidateSubheader(_sector);
            XaDecoder.DecodeChannelSector(_sector, _history, Channels == 2, _samples, cancellationToken);
            _nextSector++;
            return;
        }

        throw new InvalidDataException("STR soundtrack ended before its scanned PCM frame count.");
    }

    /// <summary>Preserves the complete soundtrack's duplicated-subheader validation before decoding any sector.</summary>
    /// <param name="header">At least the eight bytes of a normalized audio-sector subheader.</param>
    private static void ValidateSubheader(ReadOnlySpan<byte> header)
    {
        if (!header[..4].SequenceEqual(header.Slice(4, 4)))
        {
            throw new InvalidDataException("Recognized STR soundtrack has invalid XA sector headers.");
        }
    }
}
