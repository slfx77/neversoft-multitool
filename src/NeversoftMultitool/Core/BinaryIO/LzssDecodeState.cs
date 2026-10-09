namespace NeversoftMultitool.Core.BinaryIO;

/// <summary>Runs the declared-length Neversoft LZSS grammar over borrowed spans or bounded stream buffers.</summary>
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
    private byte[]? _inputBuffer;
    private byte[]? _outputBuffer;
    private int _inputPosition;
    private int _inputCount;
    private int _outputCount;
    private int _written;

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
    internal LzssDecodeState(Stream compressed, Stream output)
    {
        this = default;
        _inputStream = compressed;
        _outputStream = output;
    }

    /// <summary>Counts only encoded bytes used by the grammar, excluding buffered lookahead.</summary>
    internal long Consumed { get; private set; }

    /// <summary>Decodes exactly the requested size, retaining target-truncated matches and unused trailing input.</summary>
    /// <param name="decompressedSize">The nonnegative exact output size.</param>
    /// <exception cref="InvalidDataException">The encoded grammar ends before producing the declared size.</exception>
    internal void Decode(int decompressedSize)
    {
        Span<byte> ring = stackalloc byte[RingSize];
        ring.Clear();
        ring[..(RingSize - MatchLimit)].Fill(0x20);
        var ringPosition = RingSize - MatchLimit;
        uint flags = 0;

        while (_written < decompressedSize)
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
                for (var index = 0; index < length && _written < decompressedSize; index++)
                {
                    var value = ring[(offset + index) & (RingSize - 1)];
                    WriteByte(value);
                    ring[ringPosition] = value;
                    ringPosition = (ringPosition + 1) & (RingSize - 1);
                }
            }
        }
        if (_written != decompressedSize)
        {
            throw new InvalidDataException(
                $"LZSS stream ended after {_written} of {decompressedSize} decompressed bytes.");
        }
        WriteBufferedOutput();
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
            _inputBuffer ??= new byte[BufferSize];
            _inputPosition = 0;
            _inputCount = _inputStream.Read(_inputBuffer.AsSpan());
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
            _output[_written++] = value;
            return;
        }
        _outputBuffer ??= new byte[BufferSize];
        _outputBuffer[_outputCount++] = value;
        _written++;
        if (_outputCount == BufferSize)
        {
            WriteBufferedOutput();
        }
    }

    /// <summary>Writes completed buffered bytes without closing or flushing the borrowed destination.</summary>
    private void WriteBufferedOutput()
    {
        if (_outputCount != 0)
        {
            _outputStream!.Write(_outputBuffer.AsSpan(0, _outputCount));
            _outputCount = 0;
        }
    }
}
