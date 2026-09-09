using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;
using TempDirectory = NeversoftMultitool.Tests.Core.Formats.Audio.MobileAudioTempDirectory;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class MobileAudioTests
{
    [Theory]
    [InlineData(1, new short[] { 1, 4, 8, 15, 27, 47 })]
    [InlineData(2, new short[] { 1, 3, 5, 10, 13, 24 })]
    public void Kvag_DecodesHighNibbleFirstWithIndependentStereoState(int channels, short[] expected)
    {
        var data = Kvag([0x12, 0x34, 0x56], channels);
        Assert.Equal(expected, KvagAudio.Decode(data));
        var info = Assert.IsType<KvagAudio.Info>(KvagAudio.Probe(data));
        Assert.Equal(6 / channels, info.SampleFrames);
        Assert.Equal(11025, info.SampleRate);
    }

    [Fact]
    public void Kvag_RejectsMalformedPayloadAndNeverFallsThroughToSpu()
    {
        using var temp = new TempDirectory();
        var valid = Kvag([0x12, 0x34, 0x56]);
        var badCases = new[]
        {
            valid[..^1], [.. valid, 0], valid[..13],
            Kvag([1, 2], 3), Kvag([1, 2], rate: 0)
        };
        foreach (var data in badCases)
        {
            Assert.Null(KvagAudio.Probe(data));
            Assert.Null(VagDecoder.Probe(data));
            Assert.False(VagDecoder.ConvertToWav(data, "bad", temp.Path).Success);
        }

        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public void Kvag_CliWritesAuthoredRateAndExactPcm()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(input);
        var data = Kvag([0x12, 0x34, 0x56]);
        var file = Path.Combine(input, "music.vag");
        File.WriteAllBytes(file, data);
        Assert.Equal(FormatProbe.FormatSupport.Supported, FormatProbe.ProbeAudio(file).Support);
        Assert.Equal(0, AudioCommand.Execute(input, output, false, 0, cancellationToken: TestContext.Current.CancellationToken));
        var wave = File.ReadAllBytes(Path.Combine(output, "music.wav"));
        Assert.Equal(11025, BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)));
        Assert.Equal(new byte[] { 1, 0, 4, 0, 8, 0, 15, 0, 27, 0, 47, 0 }, wave[44..]);
        Assert.Equal(data, File.ReadAllBytes(file));
    }

    [Fact]
    public void Cli_MalformedOggFailsWithoutReplacingExistingOutput()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(input, "bad.ogg"), "OggS"u8.ToArray());
        var destination = Path.Combine(output, "bad.wav");
        File.WriteAllBytes(destination, [1, 2, 3]);
        Assert.Equal(1, AudioCommand.Execute(input, output, false, 0, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(destination));
        Assert.Single(Directory.GetFiles(output));
    }

    [Fact]
    public void Mp3_RecoversOnlyBoundedLeadingFragmentAndZeroTrailer()
    {
        var frame = Enumerable.Repeat((byte)0x45, 144).ToArray();
        new byte[] { 0xff, 0xf3, 0x48, 0x64 }.CopyTo(frame, 0);
        var stream = frame.Concat(frame).Concat(frame).ToArray();
        var raw = Assert.IsType<MobileAudioFormatSupport.Info>(MobileAudioFormatSupport.Probe(stream));
        Assert.Null(raw.RecoveryNote);
        var prefix = frame[..93];
        prefix[3] = 0xaa;
        var carrier = prefix.Concat(stream).Concat(new byte[3974]).ToArray();
        var recovered = Assert.IsType<MobileAudioFormatSupport.Info>(MobileAudioFormatSupport.Probe(carrier));
        Assert.Equal(93, recovered.PayloadOffset);
        Assert.Equal(stream.Length, recovered.PayloadLength);
        Assert.Equal(3974, recovered.TrailingPadding);
        Assert.Equal(16000, recovered.SampleRate);
        Assert.Equal(2, recovered.Channels);
        Assert.Equal(1728, recovered.SampleFrames);
        Assert.Contains("93 leading", recovered.RecoveryNote);
        Assert.Null(MobileAudioFormatSupport.Probe([.. carrier, 1]));
        Assert.Null(MobileAudioFormatSupport.Probe([.. prefix, .. stream, .. new byte[4097]]));
        Assert.Null(MobileAudioFormatSupport.Probe([.. prefix, .. stream[..^1]]));
        carrier[93 + 144] = 0;
        Assert.Null(MobileAudioFormatSupport.Probe(carrier));
        // A tiny header-like file cannot cause the bounded prefix scan to overrun.
        Assert.Null(MobileAudioFormatSupport.Probe(frame));
    }

    [Fact]
    public void Amr_ProbesCompleteFramesAndRejectsTruncationReservedTypesAndPadding()
    {
        var data = "#!AMR\n"u8.ToArray().Concat(new byte[] { 4 }).Concat(new byte[12]).ToArray();
        var info = Assert.IsType<MobileAudioFormatSupport.Info>(MobileAudioFormatSupport.Probe(data));
        Assert.Equal("AMR", info.Format);
        Assert.Equal(8000, info.SampleRate);
        Assert.Equal(0.02, info.DurationSeconds);
        Assert.Null(MobileAudioFormatSupport.Probe(data.AsSpan(..^1)));
        data[6] = 9 << 3;
        Assert.Null(MobileAudioFormatSupport.Probe(data));
        data[6] = 5;
        Assert.Null(MobileAudioFormatSupport.Probe(data));
    }

    [Fact]
    public void Ogg_RequiresVorbisHeadersCompletePagesChecksumsAndEndOfStream()
    {
        var id = new byte[30];
        id[0] = 1;
        "vorbis"u8.CopyTo(id.AsSpan(1));
        id[11] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(id.AsSpan(12), 8000);
        id[28] = 0x86;
        id[29] = 1;
        var data = OggPage(id, 0, 2, 0)
            .Concat(OggPage("\u0003vorbis"u8.ToArray(), 1, 0, 0))
            .Concat(OggPage("\u0005vorbis"u8.ToArray(), 2, 0, 0))
            .Concat(OggPage([0], 3, 4, 8000)).ToArray();
        var info = Assert.IsType<MobileAudioFormatSupport.Info>(MobileAudioFormatSupport.Probe(data));
        Assert.Equal("OGG", info.Format);
        Assert.Equal(1, info.DurationSeconds);
        Assert.Null(MobileAudioFormatSupport.Probe(data.AsSpan(..^1)));
        Assert.Null(MobileAudioFormatSupport.Probe([.. data, .. data]));
        data[^1] ^= 0x20;
        Assert.Null(MobileAudioFormatSupport.Probe(data));
        // An unrelated Ogg codec is not supported just because its container is Ogg.
        Assert.Null(MobileAudioFormatSupport.Probe(OggPage("OpusHead"u8.ToArray(), 0, 6, 100)));
    }

    private static byte[] OggPage(byte[] packet, uint sequence, byte flags, long granule)
    {
        var page = new byte[28 + packet.Length];
        "OggS"u8.CopyTo(page);
        page[5] = flags;
        BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), granule);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14), 123);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), sequence);
        page[26] = 1;
        page[27] = checked((byte)packet.Length);
        packet.CopyTo(page, 28);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), MobileAudioFormatSupport.PageCrc(page));
        return page;
    }

    [Fact]
    public void Dat_RoutingRequiresContentAndDoesNotAdmitZodiacOrGenericBinary()
    {
        using var temp = new TempDirectory();
        var audio = Path.Combine(temp.Path, "song.dat");
        var other = Path.Combine(temp.Path, "THSL.dat");
        File.WriteAllBytes(audio, Kvag([1, 2, 3]));
        File.WriteAllBytes(other, new byte[100]);
        Assert.Equal(new[] { audio }, AudioCommand.SelectNamedCandidatePaths([audio, other], cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(MobileAudioFormatSupport.Probe("OggS"u8));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("..\\outside")]
    [InlineData("C:outside")]
    public void Kvag_RejectsUnsafeOutputStem(string stem)
    {
        using var temp = new TempDirectory();
        Assert.False(KvagAudio.ConvertToWav(Kvag([1, 2]), stem, temp.Path).Success);
        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    internal static byte[] Kvag(byte[] payload, int channels = 1, int rate = 11025)
    {
        var data = new byte[14 + payload.Length];
        "KVAG"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), payload.Length);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), rate);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), (ushort)(channels - 1));
        payload.CopyTo(data, 14);
        return data;
    }
}

internal sealed class MobileAudioTempDirectory : IDisposable
{
    public MobileAudioTempDirectory()
    {
        Directory.CreateDirectory(Path);
    }

    public string Path { get; } =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nmt-mobile-audio-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, true);
        }
    }
}