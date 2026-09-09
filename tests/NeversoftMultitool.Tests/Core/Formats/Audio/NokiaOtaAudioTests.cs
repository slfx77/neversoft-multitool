using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class NokiaOtaAudioTests
{
    [Fact]
    public void DefaultsAre880HzNatural63BpmAndVolume7()
    {
        var timeline = NokiaOtaAudio.ReadTimeline(Tone(Note(10, 2)));
        var note = Assert.Single(timeline.Notes);
        Assert.Equal(880, note.FrequencyHz);
        Assert.Equal(63, note.Tempo);
        Assert.Equal(7, note.Volume);
        Assert.Equal(0, note.Style);
        Assert.Equal(21000, note.FrameCount);
        Assert.Equal(18375, note.AudibleFrames);
        Assert.Equal(21000, timeline.FrameCount);
    }

    [Theory]
    [InlineData(0, 10584)]
    [InlineData(1, 15876)]
    [InlineData(2, 18522)]
    [InlineData(3, 7056)]
    public void DottedDoubleDottedAndTripletNotesKeepMusicalDuration(int modifier, int frames)
    {
        var timeline = NokiaOtaAudio.ReadTimeline(Tone(Value(4, 14, 5), Note(10, 2, modifier)));
        Assert.Equal(frames, timeline.FrameCount);
        Assert.Equal(125, Assert.Single(timeline.Notes).Tempo);
    }

    [Fact]
    public void FractionalNotesRoundCumulativeBoundariesWithoutSampleDrift()
    {
        var commands = new[] { Value(4, 15, 5) }.Concat(Enumerable.Repeat(Note(1, 5, 3), 12)).ToArray();
        var timeline = NokiaOtaAudio.ReadTimeline(Tone(commands));
        Assert.Equal(9450, timeline.FrameCount); // twelve triplet 32nds = one quarter at 140 BPM
        Assert.Equal([788, 787, 788, 787], timeline.Notes.Take(4).Select(note => note.FrameCount));
        Assert.Equal(9450, timeline.Notes.Sum(note => note.FrameCount));
    }

    [Fact]
    public void PatternReferencesRepeatTheLatestDefinitionAndPreserveControllerState()
    {
        var data = Patterns(
            (0, 1, [Value(4, 14, 5), Note(1, 2)]),
            (1, 0, [Value(2, 0, 2)]),
            (0, 0, []),
            (0, 0, [Note(10, 2)]),
            (0, 1, []));
        var timeline = NokiaOtaAudio.ReadTimeline(data);
        Assert.Equal(6, timeline.Notes.Length);
        Assert.Equal([1, 1, 0, 0, 0, 0], timeline.Notes.Select(note => note.Scale));
        Assert.Equal([1, 1, 1, 10, 10, 10], timeline.Notes.Select(note => note.Pitch));
        Assert.Equal(6 * 10584, timeline.FrameCount);
    }

    [Fact]
    public void PcmHasExpectedPitchSilenceVolumeAndArticulation()
    {
        var data = Tone(Value(4, 14, 5), Value(2, 0, 2), Value(5, 15, 4), Value(3, 1, 2),
            Note(10, 2), Note(0, 2), Value(5, 0, 4), Note(10, 2),
            Value(5, 15, 4), Value(3, 2, 2), Note(10, 2), Value(3, 0, 2), Note(10, 2));
        var timeline = NokiaOtaAudio.ReadTimeline(data);
        var pcm = NokiaOtaAudio.Synthesize(timeline);
        Assert.Equal(5 * 10584, pcm.Length);
        Assert.All(pcm[10584..(3 * 10584)], sample => Assert.Equal((short)0, sample));
        var first = pcm.AsSpan(0, 10584);
        var positiveCrossings = 0;
        for (var i = 1; i < first.Length; i++)
        {
            if (first[i - 1] <= 0 && first[i] > 0)
            {
                positiveCrossings++;
            }
        }

        Assert.InRange(positiveCrossings, 211, 212); // 440 Hz for 0.48 seconds
        Assert.InRange(first.ToArray().Max(), (short)11990, (short)12000);
        Assert.Equal(5292, timeline.Notes[3].AudibleFrames);
        Assert.Equal(9261, timeline.Notes[4].AudibleFrames);
        foreach (var note in timeline.Notes)
        {
            Assert.All(pcm[(note.StartFrame + note.AudibleFrames)..(note.StartFrame + note.FrameCount)],
                sample => Assert.Equal((short)0, sample));
        }

        Assert.Equal((short)0, pcm[0]);
        Assert.Equal((short)0, pcm[10583]);
    }

    [Fact]
    public void MalformedAndReservedCommandsNeverProduceOutput()
    {
        var valid = Tone(Note(10, 2));
        var badPadding = (byte[])valid.Clone();
        badPadding[1] |= 1;
        var badCases = new[]
        {
            valid[..^1], [.. valid, 0], badPadding,
            Tone(Note(13, 2)), Tone(Note(1, 6)), Tone(Value(3, 3, 2)), Tone("110"),
            Patterns((0, 0, [])), Tone(Value(4, 8, 5))
        };
        using var temp = new MobileAudioTempDirectory();
        foreach (var data in badCases)
        {
            Assert.Null(NokiaOtaAudio.Probe(data));
            Assert.False(NokiaOtaAudio.ConvertToWav(data, "bad", temp.Path).Success);
        }

        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public void InfinitePatternsRemainParsedButAreNotSilentlyTruncatedForWav()
    {
        var data = Patterns((0, 15, [Note(10, 2)]));
        Assert.Equal(15, Assert.Single(NokiaOtaAudio.Parse(data).Patterns).Repeats);
        Assert.Null(NokiaOtaAudio.Probe(data));
        var ex = Assert.Throws<InvalidDataException>(() => NokiaOtaAudio.ReadTimeline(data));
        Assert.Contains("Infinite", ex.Message);
    }

    [Fact]
    public void PlaybackBudgetRejectsLongExpandedScoresBeforePcmAllocation()
    {
        var data = Patterns((0, 14, [Value(4, 0, 5), .. Enumerable.Repeat(Note(1, 0), 5)]));
        Assert.Throws<InvalidDataException>(() => NokiaOtaAudio.ReadTimeline(data));
    }

    [Fact]
    public void CliAndDurationRouteOtaWithSynthesisNoticeAndRetainOriginal()
    {
        using var temp = new MobileAudioTempDirectory();
        var input = Path.Combine(temp.Path, "in");
        var output = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(input);
        var data = Tone(Value(4, 14, 5), Note(10, 2));
        var source = Path.Combine(input, "tone.ott");
        File.WriteAllBytes(source, data);
        Assert.Equal(FormatProbe.FormatSupport.Supported, FormatProbe.ProbeAudio(source).Support);
        Assert.Equal(0.48, AudioDurationProbe.Probe("OTA", data));
        Assert.Equal(NokiaOtaAudio.SynthesisNotice, MobileAudioFormatSupport.Probe(data)?.RecoveryNote);
        Assert.Equal(0, AudioCommand.Execute(input, output, false, 0, cancellationToken: TestContext.Current.CancellationToken));
        var wav = File.ReadAllBytes(Path.Combine(output, "tone.wav"));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(10584 * 2, wav.Length - 44);
        Assert.Equal(data, File.ReadAllBytes(source));
    }

    [Theory]
    [InlineData(".ott")]
    [InlineData(".dat")]
    [InlineData(".ogg")]
    public void CliPreflightsEveryToneDestinationBeforeWritingAny(string extension)
    {
        using var temp = new MobileAudioTempDirectory();
        var input = Path.Combine(temp.Path, "in");
        var output = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        var data = Tone(Note(10, 2));
        File.WriteAllBytes(Path.Combine(input, "a" + extension), data);
        File.WriteAllBytes(Path.Combine(input, "z" + extension), data);
        File.WriteAllBytes(Path.Combine(output, "z.wav"), data);
        Assert.Equal(1, AudioCommand.Execute(input, output, false, 0, cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(output, "a.wav")));
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(output, "z.wav")));
    }

    [Fact]
    public void SharedGuiPreflightProtectsUnselectedAdjacentOriginals()
    {
        using var temp = new MobileAudioTempDirectory();
        var input = Path.Combine(temp.Path, "in");
        var output = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        var path = Path.Combine(input, "tone.ott");
        File.WriteAllBytes(path, Tone(Note(10, 2)));
        var adjacent = Path.Combine(input, "original.bin");
        File.WriteAllBytes(adjacent, [1, 2, 3, 4]);
        var destination = Path.Combine(output, "tone.wav");
        File.Copy(adjacent, destination);
        Assert.Throws<InvalidDataException>(() => NokiaOtaOutputProtection.Preflight([new FileSystemAssetSource(path)], [Path.Combine(output, "first.wav"), destination], TestContext.Current.CancellationToken));
        Assert.Single(Directory.GetFiles(output));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(destination));
    }

    [Fact]
    public void SharedGuiPreflightProtectsOriginalArchiveCarrier()
    {
        using var temp = new MobileAudioTempDirectory();
        var source = Path.Combine(temp.Path, "source.jar");
        using (var archive = ZipFile.Open(source, ZipArchiveMode.Create))
        {
            using (var manifest = new StreamWriter(archive.CreateEntry("META-INF/MANIFEST.MF").Open()))
            {
                manifest.Write("Manifest-Version: 1.0\r\nMIDlet-Name: Tone\r\n\r\n");
            }

            using var stream = archive.CreateEntry("tone.ott").Open();
            stream.Write(Tone(Note(10, 2)));
        }

        var backend = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(source));
        using (backend.FileSystem)
        {
            var entry = new ArchiveAssetSource(backend,
                Assert.Single(backend.Entries, item => item.Name == "tone.ott"));
            var destination = Path.Combine(temp.Path, "out", "tone.wav");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination);
            Assert.Throws<InvalidDataException>(() => NokiaOtaOutputProtection.Preflight([entry], [destination], TestContext.Current.CancellationToken));
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(destination));
        }
    }

    [Fact]
    public void MalformedToneCannotFallThroughToHeaderlessAudioOrReplaceDestination()
    {
        using var temp = new MobileAudioTempDirectory();
        var input = Path.Combine(temp.Path, "in");
        var output = Path.Combine(temp.Path, "out");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        var source = Path.Combine(input, "bad.ott");
        File.WriteAllBytes(source, Tone(Note(10, 2))[..^1]);
        File.WriteAllBytes(Path.Combine(output, "bad.wav"), [1, 2, 3]);
        Assert.Equal(FormatProbe.FormatSupport.Unsupported, FormatProbe.ProbeAudio(source).Support);
        Assert.Equal(1, AudioCommand.Execute(input, output, false, 0, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(output, "bad.wav")));
    }

    private static string Value(int op, int value, int width)
    {
        return B(op, 3) + B(value, width);
    }

    private static string Note(int note, int duration, int modifier = 0)
    {
        return B(1, 3) + B(note, 4) + B(duration, 3) + B(modifier, 2);
    }

    private static string B(int value, int width)
    {
        return Convert.ToString(value, 2).PadLeft(width, '0');
    }

    private static byte[] Tone(params string[] instructions)
    {
        return Patterns((0, 0, instructions));
    }

    private static byte[] Patterns(params (int Id, int Repeats, string[] Instructions)[] patterns)
    {
        var bits = B(2, 8) + B(0x25, 7) + "0" + B(0x1d, 7) + B(1, 3) + B(0, 4) + B(patterns.Length, 8);
        foreach (var (id, repeats, instructions) in patterns)
        {
            bits += B(0, 3) + B(id, 2) + B(repeats, 4) + B(instructions.Length, 8) + string.Concat(instructions);
        }

        bits = bits.PadRight((bits.Length + 7) / 8 * 8, '0') + B(0, 8);
        return Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
    }
}