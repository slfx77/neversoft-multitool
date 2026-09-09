using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class StandardMidiFileTests
{
    [Fact]
    public void TempoChangesIntegrateBeforeApplyingTheNewTempo()
    {
        var file = StandardMidiFile.Parse(File(0, 480,
            Convert.FromHexString("00FF510307A1208360903C648360FF51030F42408360803C0000FF2F00")), TestContext.Current.CancellationToken);
        Assert.Equal([new(0, 1), new(1, 2), new(1, 1), new(2, 1), new(2, 1)],
            file.Tracks[0].Events.Select(e => e.Seconds));
        Assert.Equal(88200, file.Timelines[0].Duration.FloorFrames(44100));
    }

    [Fact]
    public void RunningStatusRetainsOriginalEncodingAndOneBytePressure()
    {
        var file = StandardMidiFile.Parse(File(0, 120,
            Convert.FromHexString("00903C7F783D40783D0000D07F004000FF2F00")), TestContext.Current.CancellationToken);
        var events = file.Tracks[0].Events;
        Assert.Equal([false, true, true, false, true, false], events.Select(e => e.RunningStatus));
        Assert.Equal(new byte[] { 0x40 }, events[4].Payload);
        Assert.Equal(13, events[4].Message);
        Assert.Equal(new StandardMidiFile.Time(1, 1), events[4].Seconds);
        Assert.Equal(3, events[1].EncodedLength);
    }

    [Fact]
    public void ConductorTempoControlsSimultaneousTracksAndPreservesEqualTickOrder()
    {
        var file = StandardMidiFile.Parse(File(1, 480,
            Convert.FromHexString("00FF51030F42408360FF2F00"),
            Convert.FromHexString("00903C648360803C0000FF2F00")), TestContext.Current.CancellationToken);
        Assert.False(file.HasNonConductorTempo);
        Assert.Equal(new StandardMidiFile.Time(1, 1), file.Timelines[0].Duration);
        Assert.Equal([0, 1, 0, 1, 1], file.Timelines[0].Events.Select(e => e.Track));
    }

    [Fact]
    public void FormatTwoKeepsIndependentTempoAndSequenceDurations()
    {
        var file = StandardMidiFile.Parse(File(2, 480,
            Convert.FromHexString("8360FF2F00"),
            Convert.FromHexString("00FF51030F42408360FF2F00")), TestContext.Current.CancellationToken);
        Assert.Equal([new(1, 2), new(1, 1)], file.Timelines.Select(t => t.Duration));
    }

    [Fact]
    public void NonConductorTempoIsFlaggedAndEqualTickChangesKeepSourceTrackOrder()
    {
        var file = StandardMidiFile.Parse(File(1, 480,
            Convert.FromHexString("00FF51030F42408360FF2F00"),
            Convert.FromHexString("00FF510307A1208360FF2F00")), TestContext.Current.CancellationToken);
        Assert.True(file.HasNonConductorTempo);
        Assert.Equal(new StandardMidiFile.Time(1, 2), file.Timelines[0].Duration);
        Assert.Equal([0, 1], file.Timelines[0].Events.Where(e => e.MetaType == 0x51).Select(e => e.Track));
    }

    [Theory]
    [InlineData(0xe350, 1001, 30000)] // -29 uses 30000/1001 frames/second.
    [InlineData(0xe750, 1, 25)]
    [InlineData(0xe250, 1, 30)]
    [InlineData(0xe850, 1, 24)]
    public void SmpteTimingIgnoresQuarterNoteTempo(int division, long numerator, long denominator)
    {
        var file = StandardMidiFile.Parse(File(0, division, Convert.FromHexString("00FF51030F424050FF2F00")), TestContext.Current.CancellationToken);
        Assert.Equal(new StandardMidiFile.Time(numerator, denominator), file.Timelines[0].Duration);
    }

    [Theory]
    [InlineData("00903C4000FF0100003D4000FF2F00")]
    [InlineData("00903C4000F001F7003D4000FF2F00")]
    [InlineData("00903C4000F700003D4000FF2F00")]
    public void MetaAndBothSysExFormsCancelRunningStatus(string hex)
    {
        Assert.Throws<InvalidDataException>(() => StandardMidiFile.Parse(File(0, 480, Convert.FromHexString(hex)), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void HeaderExtensionsUnknownChunksAndMetaExtensionsAreRetained()
    {
        var source = File(0, 480, Convert.FromHexString("00FF510407A1209900FF7F03AABBCC00FF2F00"));
        using var output = new MemoryStream();
        output.Write(source.AsSpan(0, 4));
        Write32(output, 8);
        output.Write(source.AsSpan(8, 6));
        output.Write([0xca, 0xfe]);
        output.Write("JUNK"u8);
        Write32(output, 3);
        output.Write([1, 2, 3]);
        output.Write(source.AsSpan(14)); // Alien chunks have no even-byte padding.
        var file = StandardMidiFile.Parse(output.ToArray(), TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 0xca, 0xfe }, file.HeaderExtension);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(file.OtherChunks).Payload);
        Assert.Equal(new byte[] { 7, 0xa1, 0x20, 0x99 }, file.Tracks[0].Events[0].Payload);
        Assert.Equal(new byte[] { 0xaa, 0xbb, 0xcc }, file.Tracks[0].Events[1].Payload);
    }

    [Theory]
    [InlineData("00FF2F0000903C40")]
    [InlineData("00903C40")]
    [InlineData("00FF2F0100")]
    [InlineData("00FF510300000000FF2F00")]
    [InlineData("00FF5102000100FF2F00")]
    [InlineData("8080808000903C4000FF2F00")]
    [InlineData("00903C8000FF2F00")]
    [InlineData("00F10000FF2F00")]
    public void InvalidEventBoundariesAndValuesFail(string hex)
    {
        Assert.Throws<InvalidDataException>(() => StandardMidiFile.Parse(File(0, 480, Convert.FromHexString(hex)), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void EveryTruncationAndAnIncompleteTrailingChunkFails()
    {
        var source = File(0, 480, Convert.FromHexString("00903C408360803C0000FF2F00"));
        for (var i = 0; i < source.Length; i++)
        {
            Assert.Throws<InvalidDataException>(() => StandardMidiFile.Parse(source.AsSpan(0, i), TestContext.Current.CancellationToken));
        }

        Assert.Throws<InvalidDataException>(() => StandardMidiFile.Parse([.. source, 0], TestContext.Current.CancellationToken));
    }

    [Fact]
    public void LimitsRejectOversizedInputTrackCountAndTimelineWithoutAllocatingDeclaredPayloads()
    {
        Assert.Throws<InvalidDataException>(() => StandardMidiFile.Parse(new byte[StandardMidiFile.MaximumBytes + 1], TestContext.Current.CancellationToken));
        var source = File(0, 480, Convert.FromHexString("00FF2F00"));
        BinaryPrimitives.WriteUInt32BigEndian(source.AsSpan(18), uint.MaxValue);
        Assert.Throws<InvalidDataException>(() => StandardMidiFile.Parse(source, TestContext.Current.CancellationToken));
        source = File(1, 480, Convert.FromHexString("00FF2F00"));
        BinaryPrimitives.WriteUInt16BigEndian(source.AsSpan(10), 257);
        Assert.Throws<InvalidDataException>(() => StandardMidiFile.Parse(source, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() =>
            StandardMidiFile.Parse(File(0, 1, Convert.FromHexString("FFFFFF7FFF2F00")), TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => StandardMidiFile.Parse([], new CancellationToken(true)));
    }

    internal static byte[] File(int format, int division, params byte[][] tracks)
    {
        using var stream = new MemoryStream();
        stream.Write("MThd"u8);
        Write32(stream, 6);
        Span<byte> header = stackalloc byte[6];
        BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)format);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], (ushort)tracks.Length);
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], (ushort)division);
        stream.Write(header);
        foreach (var track in tracks)
        {
            stream.Write("MTrk"u8);
            Write32(stream, track.Length);
            stream.Write(track);
        }

        return stream.ToArray();
    }

    private static void Write32(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }
}