namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>Runs the Neversoft LZSS grammar to a declared length or EOF over borrowed bounded storage.</summary>
/// <remarks>One instance serves one decode. It never disposes or flushes the caller's streams.</remarks>
internal ref struct LzssDecodeState
{
    private const int RingSize = 4096;
    private const int MatchLimit = 18;
    private const int BufferSize = 64 * 1024;
    private readonly ReadOnlySpan<byte> _compressed;
    private readonly Span<byte> _output;
    private readonly Stream? _inputStream;
    private readonly Stream? _outputStream;
    private readonly CancellationToken _cancellationToken;
    private byte[]? _inputBuffer;
    private byte[]? _outputBuffer;
    private int _inputPosition;
    private int _inputCount;
    private int _outputCount;
    private long _written;

    /// <summary>Borrows existing span storage for the original memory-returning API.</summary>
    /// <param name="compressed">The unchanged encoded input.</param>
    /// <param name="output">The caller's exact-size decoded buffer.</param>
    internal LzssDecodeState(ReadOnlySpan<byte> compressed, Span<byte> output)
    {
        this = default;
        _compressed = compressed;
        _output = output;
    }

    /// <summary>Borrows streams, allocating fixed I/O buffers only when bytes are needed.</summary>
    /// <param name="compressed">The readable input at its encoded payload start.</param>
    /// <param name="output">The writable output at its desired append position.</param>
    /// <param name="cancellationToken">Cancels before decoding and between bounded I/O operations.</param>
    internal LzssDecodeState(Stream compressed, Stream output, CancellationToken cancellationToken = default)
    {
        this = default;
        _inputStream = compressed;
        _outputStream = output;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Reuses the same EOF grammar for the existing array-returning API.</summary>
    /// <param name="compressed">The unchanged borrowed encoded bytes.</param>
    /// <param name="output">The existing growable array API destination.</param>
    internal LzssDecodeState(ReadOnlySpan<byte> compressed, Stream output)
    {
        this = default;
        _compressed = compressed;
        _outputStream = output;
    }

    /// <summary>Counts only encoded bytes used by the grammar, excluding buffered lookahead.</summary>
    internal long Consumed { get; private set; }

    /// <summary>Decodes exactly the requested size, retaining target-truncated matches and unused trailing input.</summary>
    /// <param name="decompressedSize">The nonnegative exact output size.</param>
    /// <exception cref="InvalidDataException">The encoded grammar ends before producing the declared size.</exception>
    internal void Decode(int decompressedSize)
    {
        DecodeCore(decompressedSize);
        if (_written != decompressedSize)
        {
            throw new InvalidDataException(
                $"LZSS stream ended after {_written} of {decompressedSize} decompressed bytes.");
        }
        WriteBufferedOutput();
    }

    /// <summary>Returns all complete tokens before EOF, tolerating an unfinished final token.</summary>
    /// <returns>The complete decoded byte count, which is not limited to an array-sized destination.</returns>
    internal long DecodeToEnd()
    {
        DecodeCore(null);
        WriteBufferedOutput();
        return _written;
    }

    /// <summary>Shares literal, match, overlapping-copy and ring-wrap behavior between both stopping policies.</summary>
    /// <param name="decompressedSize">The exact stopping target, or null to read through encoded EOF.</param>
    private void DecodeCore(long? decompressedSize)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        Span<byte> ring = stackalloc byte[RingSize];
        ring.Clear();
        ring[..(RingSize - MatchLimit)].Fill(0x20);
        var ringPosition = RingSize - MatchLimit;
        uint flags = 0;

        while (decompressedSize is null || _written < decompressedSize.Value)
        {
            flags >>= 1;
            if ((flags & 256) == 0)
            {
                var flagByte = ReadByte();
                if (flagByte < 0)
                {
                    break;
                }
                flags = (uint)flagByte | 0xFF00u;
            }
            if ((flags & 1) != 0)
            {
                var literal = ReadByte();
                if (literal < 0)
                {
                    break;
                }
                WriteByte((byte)literal);
                ring[ringPosition] = (byte)literal;
                ringPosition = (ringPosition + 1) & (RingSize - 1);
            }
            else
            {
                var low = ReadByte();
                if (low < 0)
                {
                    break;
                }
                var high = ReadByte();
                if (high < 0)
                {
                    break;
                }
                var offset = low | ((high & 0xF0) << 4);
                var length = (high & 0x0F) + 3;
                for (var index = 0;
                     index < length && (decompressedSize is null || _written < decompressedSize.Value);
                     index++)
                {
                    var value = ring[(offset + index) & (RingSize - 1)];
                    WriteByte(value);
                    ring[ringPosition] = value;
                    ringPosition = (ringPosition + 1) & (RingSize - 1);
                }
            }
        }
    }

    /// <summary>Reads one logical encoded byte while allowing bounded physical stream lookahead.</summary>
    /// <returns>The next byte, or -1 at encoded EOF.</returns>
    private int ReadByte()
    {
        if (_inputStream is null)
        {
            if (Consumed == _compressed.Length)
            {
                return -1;
            }
            return _compressed[(int)Consumed++];
        }
        if (_inputPosition == _inputCount)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _inputBuffer ??= new byte[BufferSize];
            _inputPosition = 0;
            _inputCount = _inputStream.Read(_inputBuffer.AsSpan());
            _cancellationToken.ThrowIfCancellationRequested();
            if (_inputCount == 0)
            {
                return -1;
            }
        }
        Consumed++;
        return _inputBuffer![_inputPosition++];
    }

    /// <summary>Stores one decoded byte in the borrowed span or bounded stream output buffer.</summary>
    /// <param name="value">The decoded byte, also inserted into the history ring by the caller.</param>
    private void WriteByte(byte value)
    {
        if (_outputStream is null)
        {
            _output[checked((int)_written)] = value;
            _written = checked(_written + 1);
            return;
        }
        _outputBuffer ??= new byte[BufferSize];
        _outputBuffer[_outputCount++] = value;
        _written = checked(_written + 1);
        if (_outputCount == BufferSize)
        {
            WriteBufferedOutput();
        }
    }

    /// <summary>Writes completed buffered bytes without closing or flushing the borrowed destination.</summary>
    private void WriteBufferedOutput()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_outputCount != 0)
        {
            _outputStream!.Write(_outputBuffer.AsSpan(0, _outputCount));
            _outputCount = 0;
            _cancellationToken.ThrowIfCancellationRequested();
        }
    }
}
