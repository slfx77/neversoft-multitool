// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Validates one fragmented private ATRAC stream using one header and fixed counters.</summary>
/// <remarks>Output is borrowed and optional. A caller validates the complete source before a second pass writes
/// frame bodies. Track-local errors remain deferred so container and multiple-track error precedence stays intact.</remarks>
internal sealed class PsmfAudioFrameAccumulator
{
    private const int HeaderSize = 8;
    private const int SamplesPerFrame = 2048;
    private static readonly int[] SampleRates = [32000, 44100, 48000, 88200, 96000];
    private static readonly int[] ChannelCounts = [1, 2, 3, 4, 6, 7, 8];
    private readonly byte[] _header = new byte[HeaderSize];
    private readonly Stream? _output;
    private readonly Action<PsmfAudioAccessUnit>? _accessUnitObserver;
    private readonly byte _privateStreamId;
    private long _bytes;
    private long _frameOffset;
    private int _headerBytes;
    private int _remainingBody;
    private int _frameSize;
    private int _frameCount;
    private int _sampleRate;
    private int _channels;
    private ushort _codecParameters;
    private bool _prefixKnown;
    private bool _layoutKnown;
    private string? _error;
    private string? _pendingFrameError;

    /// <summary>Starts one bounded validation or body-copy pass without owning the optional destination.</summary>
    /// <param name="output">The borrowed frame-body destination, or null for metadata validation only.</param>
    /// <param name="accessUnitObserver">An optional synchronous observer of complete validated frames, without retained payload.</param>
    /// <param name="privateStreamId">The original channel identity included in frame observations.</param>
    internal PsmfAudioFrameAccumulator(Stream? output = null,
        Action<PsmfAudioAccessUnit>? accessUnitObserver = null, byte privateStreamId = 0)
    {
        _output = output;
        _accessUnitObserver = accessUnitObserver;
        _privateStreamId = privateStreamId;
    }

    /// <summary>Whether the original elementary stream starts with the ATRAC sync word, even if later framing fails.</summary>
    internal bool IsAtracCandidate { get; private set; }

    /// <summary>The original framed elementary byte count consumed from this channel, including malformed trailing data.</summary>
    internal long BytesReceived => _bytes;

    /// <summary>Consumes arbitrary packet fragments without accumulating an elementary stream or complete frame.</summary>
    /// <param name="payload">The next borrowed private payload in original order.</param>
    /// <param name="cancellationToken">Cancels between bounded header and body operations.</param>
    /// <exception cref="IOException">The borrowed output fails while copying an admitted body segment.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels validation or copying.</exception>
    internal void Append(ReadOnlySpan<byte> payload, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var elementaryOffset = _bytes;
        _bytes = checked(_bytes + payload.Length);
        if (_error is not null || (_prefixKnown && !IsAtracCandidate))
        {
            return;
        }
        while (!payload.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_remainingBody != 0)
            {
                var count = Math.Min(_remainingBody, payload.Length);
                _output?.Write(payload[..count]);
                payload = payload[count..];
                elementaryOffset += count;
                _remainingBody -= count;
                if (_remainingBody == 0)
                {
                    _frameCount = checked(_frameCount + 1);
                    _headerBytes = 0;
                    if (_pendingFrameError is not null)
                    {
                        _error = _pendingFrameError;
                        return;
                    }
                    _accessUnitObserver?.Invoke(new PsmfAudioAccessUnit(_privateStreamId, _frameCount - 1,
                        _frameOffset, _frameSize));
                }
                continue;
            }
            if (_headerBytes == 0)
            {
                _frameOffset = elementaryOffset;
            }
            var headerCount = Math.Min(HeaderSize - _headerBytes, payload.Length);
            payload[..headerCount].CopyTo(_header.AsSpan(_headerBytes));
            _headerBytes += headerCount;
            payload = payload[headerCount..];
            elementaryOffset += headerCount;
            if (!_prefixKnown && _headerBytes >= 2)
            {
                _prefixKnown = true;
                IsAtracCandidate = _header[0] == 0x0F && _header[1] == 0xD0;
                if (!IsAtracCandidate)
                {
                    return;
                }
            }
            if (_headerBytes < HeaderSize)
            {
                continue;
            }
            if (!_layoutKnown && !ReadInitialLayout())
            {
                return;
            }
            _pendingFrameError = null;
            if (_header[0] != 0x0F || _header[1] != 0xD0)
            {
                _pendingFrameError = $"PSMF ATRAC3+ sync is missing at frame {_frameCount}";
            }
            else if (BinaryPrimitives.ReadUInt16BigEndian(_header.AsSpan(2)) != _codecParameters)
            {
                _pendingFrameError = $"PSMF ATRAC3+ codec parameters change at frame {_frameCount}";
            }
            _remainingBody = _frameSize - HeaderSize;
        }
    }

    /// <summary>Publishes complete original framing facts after the container has selected its sole ATRAC candidate.</summary>
    /// <param name="privateStreamId">The original selected channel byte.</param>
    /// <param name="packetCount">The complete number of selected private PES packets.</param>
    /// <param name="audio">Validated metadata without owned payload, or the established empty result on failure.</param>
    /// <param name="error">The existing ordered framing diagnostic, or empty on success.</param>
    /// <returns>Whether the selected stream has a supported layout and only complete frames.</returns>
    internal bool TryComplete(byte privateStreamId, int packetCount, out PsmfAudioStream audio, out string error)
    {
        audio = PsmfAudioStream.Empty;
        if (_bytes < HeaderSize)
        {
            error = "PSMF ATRAC3+ stream is truncated";
            return false;
        }
        if (_error is not null)
        {
            error = _error;
            return false;
        }
        if (_headerBytes != 0 || _remainingBody != 0)
        {
            error = "PSMF ATRAC3+ stream ends in a partial frame";
            return false;
        }
        if (_frameCount == 0)
        {
            error = "PSMF ATRAC3+ stream contains no complete frames";
            return false;
        }
        var metadata = new PsmfAudioProbeResult(true, privateStreamId, packetCount, _frameCount, _frameSize,
            _sampleRate, _channels, (double)_frameCount * SamplesPerFrame / _sampleRate);
        audio = new PsmfAudioStream(metadata, _codecParameters);
        error = "";
        return true;
    }

    /// <summary>Admits the first complete header's layout before any complete-frame extent diagnostic.</summary>
    /// <returns>Whether channel layout, sample rate and frame size are supported.</returns>
    private bool ReadInitialLayout()
    {
        _codecParameters = BinaryPrimitives.ReadUInt16BigEndian(_header.AsSpan(2));
        var channelId = (_codecParameters >> 10) & 0x07;
        var sampleRateIndex = (_codecParameters >> 13) & 0x07;
        if (channelId < 1 || channelId > ChannelCounts.Length || sampleRateIndex >= SampleRates.Length)
        {
            _error = "PSMF ATRAC3+ frame declares an unsupported channel layout or sample rate";
            return false;
        }
        _frameSize = (_codecParameters & 0x03FF) * 8 + 16;
        if (_frameSize <= HeaderSize)
        {
            _error = "PSMF ATRAC3+ frame size is invalid";
            return false;
        }
        _sampleRate = SampleRates[sampleRateIndex];
        _channels = ChannelCounts[channelId - 1];
        _layoutKnown = true;
        return true;
    }
}
