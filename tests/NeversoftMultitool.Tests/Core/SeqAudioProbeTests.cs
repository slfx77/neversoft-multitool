using NeversoftMultitool.Core;

namespace NeversoftMultitool.Tests.Core;

public sealed class SeqAudioProbeTests(TestPaths paths)
{
    [Theory]
    [InlineData(".seq")]
    [InlineData(".SEQ")]
    public void ValidPsyQSong_IsAdmittedWithoutACompanionOrPcmConversion(string extension)
    {
        using var scratch = new ScratchDirectory();
        var data = ValidSong();
        var input = Path.Combine(scratch.Path, "song" + extension);
        File.WriteAllBytes(input, data);

        var result = FormatProbe.ProbeAudio(input);

        Assert.Equal(FormatProbe.FormatSupport.Supported, result.Support);
        Assert.Equal("PSY-Q SEQ song", result.FormatName);
        Assert.Null(result.UnsupportedReason);
        Assert.Equal(data, File.ReadAllBytes(input));
        Assert.Equal(input, Assert.Single(Directory.GetFiles(scratch.Path)));
    }

    [Theory]
    [InlineData(0, "Not a PSY-Q SEQ (pQES) song")]
    [InlineData(1, "Not a PSY-Q SEQ (pQES) song")]
    [InlineData(2, "Not a PSY-Q SEQ (pQES) song")]
    [InlineData(3, "Malformed PSY-Q SEQ event stream")]
    [InlineData(4, "Malformed PSY-Q SEQ event stream")]
    [InlineData(5, "Malformed PSY-Q SEQ event stream")]
    public void ForeignAndMalformedSequences_AreExcludedWithFormatSpecificReasons(int variant, string reason)
    {
        using var scratch = new ScratchDirectory();
        var data = ValidSong();
        switch (variant)
        {
            case 0: data = "\u0013\0\0\0Sequencer File V1.0\u001A\u0007"u8.ToArray(); break;
            case 1: data = data[..14]; break;
            case 2: data[7] = 2; break;
            case 3: data = [.. data[..15], 0, 0x90, 60]; break;
            case 4: data[8] = data[9] = 0; break;
            case 5: data[10] = data[11] = data[12] = 0; break;
        }

        var input = Path.Combine(scratch.Path, "lookalike.seq");
        File.WriteAllBytes(input, data);

        var result = FormatProbe.ProbeAudio(input);

        Assert.Equal(FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.Equal("PSY-Q SEQ song", result.FormatName);
        Assert.Equal(reason, result.UnsupportedReason);
        Assert.DoesNotContain("vab", result.UnsupportedReason!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(data, File.ReadAllBytes(input));
        Assert.Single(Directory.GetFiles(scratch.Path));
    }

    [Fact]
    public void MissingSequence_IsAnUnsupportedReadFailureNotAnAdmittedSong()
    {
        using var scratch = new ScratchDirectory();
        var result = FormatProbe.ProbeAudio(Path.Combine(scratch.Path, "absent.seq"));
        Assert.Equal(FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.StartsWith("Unable to read SEQ:", result.UnsupportedReason);
        Assert.Empty(Directory.GetFileSystemEntries(scratch.Path));
    }

    [Fact]
    public void FolderPartition_AdmitsPsyQAndRetainsTheForeignFormatReason()
    {
        using var scratch = new ScratchDirectory();
        var song = Path.Combine(scratch.Path, "song.seq");
        var foreign = Path.Combine(scratch.Path, "timeline.SEQ");
        File.WriteAllBytes(song, ValidSong());
        File.WriteAllBytes(foreign, "\u0013\0\0\0Sequencer File V1.0\u001A\u0007"u8.ToArray());

        var partition = FormatProbe.PartitionFiles([foreign, song], FormatProbe.ProbeAudio);

        Assert.Equal(song, Assert.Single(partition.Supported));
        var rejected = Assert.Single(partition.Unsupported);
        Assert.Equal("timeline.SEQ", rejected.FileName);
        Assert.Equal("Not a PSY-Q SEQ (pQES) song", rejected.Reason);
        Assert.Equal(2, Directory.GetFiles(scratch.Path).Length);
    }

    [Theory]
    [InlineData("Apocalypse (1998-11-17, PSX - Final)", "backwall.seq", true)]
    [InlineData("Spider-Man (2001-2-14, DC - Prototype)", "COST99.SEQ", false)]
    public void ExactRealPsyQAndDreamcastWitnesses_HaveDifferentFolderRoutes(string build, string name, bool supported)
    {
        var input = paths.FindSampleFile(build, name);
        Assert.SkipWhen(input == null, "Exact SEQ fixture is unavailable");
        var original = File.ReadAllBytes(input);
        var result = FormatProbe.ProbeAudio(input);
        Assert.Equal(supported ? FormatProbe.FormatSupport.Supported : FormatProbe.FormatSupport.Unsupported,
            result.Support);
        if (!supported)
        {
            Assert.Equal("Not a PSY-Q SEQ (pQES) song", result.UnsupportedReason);
        }

        Assert.Equal(original, File.ReadAllBytes(input));
    }

    private static byte[] ValidSong()
    {
        return
        [
            (byte)'p', (byte)'Q', (byte)'E', (byte)'S', 0, 0, 0, 1,
            0x01, 0xE0, 0x07, 0xA1, 0x20, 4, 2,
            0, 0x90, 60, 100, 48, 0x80, 60, 0, 0, 0xFF, 0x2F, 0
        ];
    }

    private sealed class ScratchDirectory : IDisposable
    {
        private readonly string _outputRoot;

        public ScratchDirectory()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
                 directory != null;
                 directory = directory.Parent)
            {
                if (!File.Exists(System.IO.Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
                {
                    continue;
                }

                _outputRoot = System.IO.Path.Combine(directory.FullName, "TestOutput");
                Path = System.IO.Path.Combine(_outputRoot, "seq-probe-tests-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
                return;
            }

            throw new DirectoryNotFoundException("Could not locate repository TestOutput.");
        }

        public string Path { get; }

        public void Dispose()
        {
            var target = System.IO.Path.GetFullPath(Path);
            Assert.Equal(_outputRoot, System.IO.Path.GetDirectoryName(target));
            Assert.StartsWith("seq-probe-tests-", System.IO.Path.GetFileName(target));
            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }
        }
    }
}