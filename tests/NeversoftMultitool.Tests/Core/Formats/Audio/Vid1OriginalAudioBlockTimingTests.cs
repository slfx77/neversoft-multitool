using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks the Ogg timeline and opaque packet framing from independently authored VID1 audio blocks.</summary>
public sealed class Vid1OriginalAudioBlockTimingTests
{
    /// <summary>Both entry points use stored block sample counts and end on the last block carrying packets.</summary>
    /// <param name="useValidatedTrack">Whether to replay a previously validated audio track.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OggUsesAuthoredGranulesAndPreservesPacketBoundaries(bool useValidatedTrack)
    {
        var first = new byte[255];
        first[0] = 0x60;
        first[^1] = 0x11;
        byte[] second = [0x62, 0x22, 0x23, 0x24];
        byte[] third = [0x64, 0x31, 0x32];
        var source = Fixture(Frame(8, 1600, first, second), Frame(0, 0), Frame(8, 2048, third), Frame(0, 0));

        var pages = ReadAudioPages(source, useValidatedTrack);

        Assert.Collection(pages,
            page => AssertPage(page, 1600, 0, [255, 0, 4], [.. first, .. second]),
            page => AssertPage(page, 3648, 4, [3], third));
    }

    /// <summary>Unrecognized timing on a later block retains the legacy page policy for the entire track.</summary>
    /// <param name="flags">The later block's original marker.</param>
    /// <param name="sampleCount">The later block's original decoded sample count.</param>
    [Theory]
    [InlineData(0, 2048)]
    [InlineData(8, 0)]
    public void InvalidLaterTimingRetainsLegacyGranules(int flags, int sampleCount)
    {
        byte[] first = [0x60, 0x11];
        byte[] second = [0x62, 0x22, 0x23];
        byte[] third = [0x64, 0x31, 0x32, 0x33];
        var source = Fixture(Frame(8, 1600, first, second), Frame((ushort)flags, (ushort)sampleCount, third));

        var pages = ReadAudioPages(source);

        Assert.Collection(pages,
            page => AssertPage(page, 1365, 0, [2], first),
            page => AssertPage(page, 2731, 0, [3], second),
            page => AssertPage(page, 4096, 4, [4], third));
    }

    /// <summary>Combining 256 laces falls back to two packet pages while preserving both complete payloads.</summary>
    [Fact]
    public void BlockLacingOverThePageLimitRetainsLegacyPages()
    {
        var first = new byte[255 * 254];
        first[0] = 0x60;
        first[^1] = 0x11;
        byte[] second = [0x62, 0x22];
        var source = Fixture(Frame(8, 1600, first, second));

        var pages = ReadAudioPages(source);

        var expectedLaces = new byte[255];
        expectedLaces.AsSpan(0, 254).Fill(255);
        Assert.Collection(pages,
            page => AssertPage(page, 2048, 0, expectedLaces, first),
            page => AssertPage(page, 4096, 4, [2], second));
    }

    private static byte[] Fixture(params byte[][] frames)
    {
        var original = Vid1TestBuilder.CreateMultiTrackVid1(1);
        var frameOffset = original.AsSpan().IndexOf("FRAM"u8);
        return [.. original.AsSpan(0, frameOffset), .. frames.SelectMany(static frame => frame)];
    }

    private static byte[] Frame(ushort flags, ushort sampleCount, params byte[][] packets)
    {
        const int frameHeaderSize = 0x20;
        const int audioHeaderSize = 0x14;
        var payload = packets.SelectMany(Vid1TestBuilder.EncodeVid1Packet).ToArray();
        var frame = new byte[frameHeaderSize + audioHeaderSize + payload.Length];
        "FRAM"u8.CopyTo(frame);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), (uint)frame.Length);
        var audio = frame.AsSpan(frameHeaderSize);
        "AUDD"u8.CopyTo(audio);
        BinaryPrimitives.WriteUInt32BigEndian(audio[4..], (uint)audio.Length);
        BinaryPrimitives.WriteUInt32BigEndian(audio[0x0C..], (uint)(payload.Length + 6));
        BinaryPrimitives.WriteUInt16BigEndian(audio[0x10..], flags);
        BinaryPrimitives.WriteUInt16BigEndian(audio[0x12..], sampleCount);
        payload.CopyTo(audio[audioHeaderSize..]);
        return frame;
    }

    private static List<AudioPage> ReadAudioPages(byte[] source, bool useValidatedTrack = false)
    {
        using var input = new MemoryStream(source, writable: false);
        using var output = new MemoryStream();
        var token = TestContext.Current.CancellationToken;
        if (useValidatedTrack)
        {
            Assert.True(Vid1AudioExtractor.TryReadTrackMetadata(input, out var tracks, out var error, token), error);
            Assert.True(Vid1AudioExtractor.TryWriteOggStream(input, Assert.Single(tracks), output, out error, token),
                error);
        }
        else
        {
            Assert.True(Vid1AudioExtractor.TryWriteOggStream(input, 0, output, out var error, token), error);
        }

        var pages = new List<AudioPage>();
        var bytes = output.ToArray();
        var offset = 0;
        for (uint sequence = 0; offset < bytes.Length; sequence++)
        {
            var remaining = bytes.AsSpan(offset);
            Assert.True(remaining.Length >= 27);
            Assert.True(remaining[..4].SequenceEqual("OggS"u8));
            Assert.Equal(0, remaining[4]);
            Assert.Equal(sequence, BinaryPrimitives.ReadUInt32LittleEndian(remaining[18..]));
            var flags = remaining[5];
            var granule = BinaryPrimitives.ReadUInt64LittleEndian(remaining[6..]);
            var laces = remaining.Slice(27, remaining[26]).ToArray();
            var headerLength = 27 + laces.Length;
            var pageLength = headerLength + laces.Sum(static lace => (int)lace);
            var page = remaining[..pageLength];
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(page[22..]);
            page.Slice(22, 4).Clear();
            Assert.Equal(crc, OggChecksum(page));

            if (sequence >= 3)
            {
                pages.Add(new AudioPage(granule, flags, laces, page[headerLength..].ToArray()));
            }

            offset += pageLength;
        }

        return pages;
    }

    private static void AssertPage(AudioPage page, ulong granule, byte flags, byte[] laces, byte[] payload)
    {
        Assert.Equal(granule, page.Granule);
        Assert.Equal(flags, page.Flags);
        Assert.Equal(laces, page.Laces);
        Assert.Equal(payload, page.Payload);
    }

    private static uint OggChecksum(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        foreach (var value in page)
        {
            crc ^= (uint)value << 24;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x80000000) != 0 ? (crc << 1) ^ 0x04C11DB7 : crc << 1;
            }
        }

        return crc;
    }

    private sealed record AudioPage(ulong Granule, byte Flags, byte[] Laces, byte[] Payload);
}
