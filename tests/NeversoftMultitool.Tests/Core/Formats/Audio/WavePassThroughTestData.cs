using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Authors PCM WAVE bytes independently of production readers and exporters, including metadata and an opaque suffix.</summary>
internal static class WavePassThroughTestData
{
    /// <summary>The byte offset of the PCM format tag, following the padded odd-sized unknown chunk.</summary>
    internal const int FormatOffset = 32;

    /// <summary>The byte offset of the first data chunk's declared payload length.</summary>
    internal const int DataSizeOffset = 156;

    /// <summary>The byte offset of the first PCM sample, after the cue point and sampler loop metadata.</summary>
    internal const int DataOffset = 160;

    /// <summary>The number of opaque bytes appended outside the declared RIFF extent.</summary>
    internal const int SuffixLength = 21;

    /// <summary>Builds mono 8 kHz PCM16 with deterministic samples, valid authored metadata and an untouched opaque tail.</summary>
    /// <param name="dataBytes">A positive even number of PCM bytes; the default contains four complete samples.</param>
    /// <returns>A new RIFF/WAVE array whose RIFF extent ends exactly after the first data payload.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The payload length is not positive.</exception>
    /// <exception cref="ArgumentException">The payload ends within a 16-bit PCM sample.</exception>
    /// <exception cref="OverflowException">The complete fixture length cannot be represented by an array length.</exception>
    internal static byte[] Build(int dataBytes = 8)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dataBytes);
        if ((dataBytes & 1) != 0)
        {
            throw new ArgumentException("PCM16 fixture data must contain complete two-byte samples.", nameof(dataBytes));
        }

        var bytes = new byte[checked(DataOffset + dataBytes + SuffixLength)];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), checked((uint)(DataOffset + dataBytes - 8)));
        "WAVE"u8.CopyTo(bytes.AsSpan(8));

        // Three unknown payload bytes plus the required fourth alignment byte precede fmt.
        "JUNK"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 3);
        bytes[20] = 0x91;
        bytes[21] = 0x82;
        bytes[22] = 0x73;

        "fmt "u8.CopyTo(bytes.AsSpan(24));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(FormatOffset), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(FormatOffset + 2), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(FormatOffset + 4), 8000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(FormatOffset + 8), 16000);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(FormatOffset + 12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(FormatOffset + 14), 16);

        // One cue point identifies the first sample of the first data chunk.
        "cue "u8.CopyTo(bytes.AsSpan(48));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(52), 28);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(56), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), 1);
        "data"u8.CopyTo(bytes.AsSpan(68));

        // The matching sampler loop spans all complete PCM samples, with an inclusive end.
        "smpl"u8.CopyTo(bytes.AsSpan(84));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(88), 60);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(100), 125000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(104), 60);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(120), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(128), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(140), (uint)(dataBytes / 2 - 1));

        "data"u8.CopyTo(bytes.AsSpan(DataOffset - 8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(DataSizeOffset), (uint)dataBytes);
        for (var index = 0; index < dataBytes; index++)
        {
            bytes[DataOffset + index] = (byte)(index % 251 + 1);
        }

        // These impossible chunk lengths are outside RIFF and must remain opaque pass-through bytes.
        var suffix = bytes.AsSpan(DataOffset + dataBytes);
        "data"u8.CopyTo(suffix);
        BinaryPrimitives.WriteUInt32LittleEndian(suffix[4..], uint.MaxValue);
        "fmt "u8.CopyTo(suffix[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(suffix[12..], uint.MaxValue);
        suffix[16] = 0xDE;
        suffix[17] = 0xAD;
        suffix[18] = 0xBE;
        suffix[19] = 0xEF;
        suffix[20] = 0x01;
        return bytes;
    }
}
