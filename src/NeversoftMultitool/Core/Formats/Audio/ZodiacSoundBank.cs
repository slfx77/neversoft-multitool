using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>The 53 runtime sound slots in Zodiac THPS4's sndefx.lvc bank.</summary>
public sealed class ZodiacSoundBank
{
    public const int SlotCount = 53;
    private readonly byte[] _data;

    private ZodiacSoundBank(byte[] data, IReadOnlyList<Entry> entries)
    {
        _data = data;
        Entries = entries;
    }

    public IReadOnlyList<Entry> Entries { get; }
    public int DistinctStreamCount => Entries.Select(entry => entry.Offset).Distinct().Count();
    public int UnplayedTailBytes => _data.Length - Entries[^1].Offset - Entries[^1].DeclaredSize;

    public static bool HasSupportedFileName(string path)
    {
        return Path.GetFileName(path).ToLowerInvariant()
            is "sndefx.lvc" or "sndefx.bin";
    }

    public static ZodiacSoundBank Parse(ReadOnlySpan<byte> source)
    {
        if (source.Length is < 4 or > 16 * 1024 * 1024)
        {
            throw new InvalidDataException("Invalid Zodiac sound bank size.");
        }

        var data = source[0] == 0x70 ? ZodiacLvc.Decompress(source) : source.ToArray();
        if (data.Length < SlotCount * 4 || BinaryPrimitives.ReadUInt32LittleEndian(data) != SlotCount * 4)
        {
            throw new InvalidDataException("Invalid Zodiac sound slot table.");
        }

        var offsets = new int[SlotCount];
        for (var i = 0; i < offsets.Length; i++)
        {
            var value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i * 4));
            if (value < SlotCount * 4 || value >= data.Length || value % 4 != 0
                || (i > 0 && value < offsets[i - 1]))
            {
                throw new InvalidDataException("Invalid Zodiac sound offset order or bounds.");
            }

            offsets[i] = (int)value;
        }

        var ends = offsets.Distinct().Append(data.Length).ToArray();
        var entries = new Entry[SlotCount];
        for (var i = 0; i < entries.Length; i++)
        {
            var offset = offsets[i];
            var end = ends[Array.IndexOf(ends, offset) + 1];
            if (end - offset < 14 || !KvagAudio.HasMagic(data.AsSpan(offset)))
            {
                throw new InvalidDataException($"Invalid KVAG header in Zodiac sound slot {i}.");
            }

            var declared = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4));
            if (declared <= 14 || declared > end - offset)
            {
                throw new InvalidDataException($"Invalid KVAG range in Zodiac sound slot {i}.");
            }

            var rate = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 8));
            var stereo = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 12));
            if (rate is < 1 or > 384000 || stereo > 1)
            {
                throw new InvalidDataException($"Invalid KVAG fields in Zodiac sound slot {i}.");
            }

            entries[i] = new Entry(i, offset, (int)declared, rate, stereo + 1);
        }

        return new ZodiacSoundBank(data, entries);
    }

    public static ZodiacSoundBank? Probe(ReadOnlySpan<byte> source)
    {
        try
        {
            return Parse(source);
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException)
        {
            return null;
        }
    }

    public static ZodiacSoundBank? Probe(string path)
    {
        try
        {
            return File.Exists(path) && new FileInfo(path).Length <= 16 * 1024 * 1024
                ? Probe(File.ReadAllBytes(path))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reframes the exact runtime window in memory for the shared SSI decoder.</summary>
    public byte[] ReadPlaybackCarrier(int index)
    {
        if ((uint)index >= Entries.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        var entry = Entries[index];
        var carrier = _data.AsSpan(entry.Offset, entry.DeclaredSize).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(carrier.AsSpan(4), entry.EncodedBytes);
        return carrier;
    }

    public static AudioConvertResult ConvertToWav(byte[] source, string stem, string directory)
    {
        try
        {
            var bank = Parse(source);
            MobileAudioFormatSupport.PrepareOutputPath(stem, directory);
            var count = 0;
            foreach (var index in bank.Entries.Select(entry => entry.Index))
            {
                var result = KvagAudio.ConvertToWav(bank.ReadPlaybackCarrier(index), $"{stem}_{index:D3}",
                    directory);
                if (!result.Success)
                {
                    return new AudioConvertResult { SamplesWritten = count, ErrorMessage = result.ErrorMessage };
                }

                count++;
            }

            return new AudioConvertResult
            {
                Success = true,
                SamplesWritten = count,
                Notice =
                    $"Zodiac playback windows: {count} slots, {bank.DistinctStreamCount} distinct streams; aliases preserved."
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException)
        {
            return new AudioConvertResult { ErrorMessage = ex.Message };
        }
    }

    public static string? ConvertSingleToWav(byte[] source, string stem, int index, string directory)
    {
        var bank = Parse(source);
        var name = $"{stem}_{index:D3}";
        var result = KvagAudio.ConvertToWav(bank.ReadPlaybackCarrier(index), name, directory);
        return result.Success ? Path.Combine(directory, name + ".wav") : null;
    }

    public sealed record Entry(int Index, int Offset, int DeclaredSize, int SampleRate, int Channels)
    {
        // ARM 0x72244/0x7225C subtracts the header from this field even though
        // a generic KVAG carrier treats that field as the encoded payload size.
        public int EncodedBytes => DeclaredSize - 14;
        public long SampleFrames => EncodedBytes * 2L / Channels;
        public double DurationSeconds => SampleFrames / (double)SampleRate;
    }
}
