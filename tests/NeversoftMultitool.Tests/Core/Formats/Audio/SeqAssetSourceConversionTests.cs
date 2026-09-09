using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Executes the Core adapter used by the GUI, not WinUI itself. These tests pin
///     routing and existing-render byte parity, not new sequencer fidelity.
/// </summary>
public sealed class SeqAssetSourceConversionTests(TestPaths paths)
{
    [Theory]
    [InlineData(0)] // Dreamcast timeline, not PSY-Q audio.
    [InlineData(1)] // Empty input.
    [InlineData(2)] // Truncated magic.
    [InlineData(3)] // Fourteen-byte, incomplete header.
    [InlineData(4)] // Foreign magic.
    [InlineData(5)] // Unsupported version zero.
    [InlineData(6)] // Unsupported version two.
    [InlineData(7)] // Version one serialized in the wrong byte order.
    public void ForeignOrIncompleteHeader_SkipsBeforeCompanionIoAndLeavesOutputsUntouched(int variant)
    {
        using var scratch = new ScratchDirectory();
        var data = RejectedHeader(variant);
        var original = data.ToArray();
        var source = new ObservedSource("COST99.SEQ", _ =>
            throw new InvalidOperationException("Rejected header reached companion I/O"));
        var missingOutput = Path.Combine(scratch.Path, "not-created");

        AssertSkipped(SeqExtractor.ConvertToWav(source, data, "song", missingOutput, cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(missingOutput));
        Assert.Equal(0, source.CompanionReads);
        Assert.Equal(0, source.SourceReads);

        var existingOutput = Path.Combine(scratch.Path, "existing");
        Directory.CreateDirectory(existingOutput);
        var output = Path.Combine(existingOutput, "song.wav");
        byte[] sentinel = [0x51, 0xA7, 0xC3, 0x9D];
        File.WriteAllBytes(output, sentinel);
        AssertSkipped(SeqExtractor.ConvertToWav(source, data, "song", existingOutput, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(sentinel, File.ReadAllBytes(output));
        Assert.Single(Directory.GetFiles(existingOutput));
        Assert.Equal(0, source.CompanionReads);
        Assert.Equal(0, source.SourceReads);
        Assert.Equal(original, data);
    }

    [Fact]
    public void ValidSeqWithoutBank_FailsAfterOneSourceStemLookupInsteadOfSkipping()
    {
        using var scratch = new ScratchDirectory();
        var source = new ObservedSource("Song.With.Dots.SEQ", _ => null);
        var output = Path.Combine(scratch.Path, "not-created");

        var result = SeqExtractor.ConvertToWav(source, BuildSeq(), "renamed-output", output, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal("No same-stem .vab bank beside the SEQ", result.ErrorMessage);
        Assert.Equal("Song.With.Dots.vab", Assert.Single(source.CompanionNames));
        Assert.Equal(0, source.SourceReads);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void ValidSeqWithInvalidBank_PreservesExistingRendererFailure()
    {
        using var scratch = new ScratchDirectory();
        var source = new ObservedSource("song.seq", _ => [1, 2, 3]);
        var output = Path.Combine(scratch.Path, "not-created");

        var result = SeqExtractor.ConvertToWav(source, BuildSeq(), "song", output, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal("Companion bank is not a readable VAB (pBAV) file", result.ErrorMessage);
        Assert.Equal("song.vab", Assert.Single(source.CompanionNames));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void ValidSyntheticPair_MatchesByteAndPathConvertersWithoutChangingSources()
    {
        using var scratch = new ScratchDirectory();
        var seq = BuildSeq();
        var vab = BuildVab();
        var originalSeq = seq.ToArray();
        var originalVab = vab.ToArray();
        var source = new ObservedSource("Song.SEQ", name =>
        {
            Assert.Equal("Song.vab", name);
            return vab;
        });
        var adapterOutput = Path.Combine(scratch.Path, "adapter");
        var byteOutput = Path.Combine(scratch.Path, "bytes");
        var pathOutput = Path.Combine(scratch.Path, "path");
        var seqPath = Path.Combine(scratch.Path, "Song.SEQ");
        var vabPath = Path.Combine(scratch.Path, "Song.VAB");
        File.WriteAllBytes(seqPath, seq);
        File.WriteAllBytes(vabPath, vab);

        AssertConverted(SeqExtractor.ConvertToWav(source, seq, "renamed", adapterOutput, cancellationToken: TestContext.Current.CancellationToken));
        AssertConverted(SeqExtractor.ConvertToWav(seq, vab, "renamed", byteOutput, cancellationToken: TestContext.Current.CancellationToken));
        AssertConverted(SeqExtractor.ConvertToWav(seqPath, pathOutput, "renamed", cancellationToken: TestContext.Current.CancellationToken));

        var actual = File.ReadAllBytes(Path.Combine(adapterOutput, "renamed.wav"));
        Assert.Equal(File.ReadAllBytes(Path.Combine(byteOutput, "renamed.wav")), actual);
        Assert.Equal(File.ReadAllBytes(Path.Combine(pathOutput, "renamed.wav")), actual);
        Assert.True(actual.Length > 44);
        Assert.Equal("Song.vab", Assert.Single(source.CompanionNames));
        Assert.Equal(0, source.SourceReads);
        Assert.Equal(originalSeq, seq);
        Assert.Equal(originalVab, vab);
        Assert.Equal(originalSeq, File.ReadAllBytes(seqPath));
        Assert.Equal(originalVab, File.ReadAllBytes(vabPath));
    }

    [Fact]
    public void DreamcastCost99_PathAndGuiCoreAdapterSkipTheSameRealTimeline()
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Sample builds are unavailable");
        var input = Path.Combine(paths.SampleBuildsDir!,
            "Spider-Man (2001-2-14, DC - Prototype)", "COST99.SEQ");
        Assert.SkipWhen(!File.Exists(input), "The exact Dreamcast COST99.SEQ fixture is unavailable");
        var data = File.ReadAllBytes(input);
        var original = data.ToArray();
        Assert.Equal(1845, data.Length);
        Assert.True(data.AsSpan().StartsWith("\u0013\0\0\0Sequencer File V1.0\u001A\u0007"u8));
        var source = new ObservedSource("COST99.SEQ", _ =>
            throw new InvalidOperationException("Dreamcast timeline requested a VAB"));
        using var scratch = new ScratchDirectory();
        var adapterOutput = Path.Combine(scratch.Path, "adapter");
        var pathOutput = Path.Combine(scratch.Path, "path");

        var adapter = SeqExtractor.ConvertToWav(source, data, "cost99", adapterOutput, TestContext.Current.CancellationToken);
        var path = SeqExtractor.ConvertToWav(input, pathOutput, cancellationToken: TestContext.Current.CancellationToken);

        AssertSkipped(adapter);
        AssertSkipped(path);
        Assert.Equal(path.ErrorMessage, adapter.ErrorMessage);
        Assert.Equal(0, source.CompanionReads);
        Assert.Equal(0, source.SourceReads);
        Assert.False(Directory.Exists(adapterOutput));
        Assert.False(Directory.Exists(pathOutput));
        Assert.Equal(original, File.ReadAllBytes(input));
    }

    private static void AssertSkipped(AudioConvertResult result)
    {
        Assert.False(result.Success);
        Assert.True(result.Skipped);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal("Not a PSY-Q SEQ (pQES) song", result.ErrorMessage);
        Assert.DoesNotContain("vab", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertConverted(AudioConvertResult result)
    {
        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
    }

    private static byte[] RejectedHeader(int variant)
    {
        if (variant == 0)
        {
            return "\u0013\0\0\0Sequencer File V1.0\u001A\u0007"u8.ToArray();
        }

        if (variant == 1)
        {
            return [];
        }

        if (variant == 2)
        {
            return "pQE"u8.ToArray();
        }

        var data = BuildSeq();
        if (variant == 3)
        {
            return data[..14];
        }

        if (variant == 4)
        {
            data[0] = (byte)'x';
        }

        if (variant == 5)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), 0);
        }

        if (variant == 6)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), 2);
        }

        if (variant == 7)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 1);
        }

        return data;
    }

    private static byte[] BuildSeq()
    {
        return
        [
            (byte)'p', (byte)'Q', (byte)'E', (byte)'S', 0, 0, 0, 1,
            0x01, 0xE0, 0x07, 0xA1, 0x20, 4, 2, // 480 PPQN, 500,000 us/quarter.
            0, 0xC0, 60, // Select the synthetic high-slot program.
            0, 0x90, 60, 0x7F,
            48, 0x80, 60, 0, // One twentieth of a second at unity pitch.
            0, 0xFF, 0x2F, 0
        ];
    }

    private static byte[] BuildVab()
    {
        // Same one-program/two-block shape as SeqSynthesizerTests, kept local
        // so this routing test does not change the existing renderer fixtures.
        const int sizeTable = 0xA20;
        var vab = new byte[sizeTable + 512 + 32];
        BinaryPrimitives.WriteUInt32LittleEndian(vab, 0x56414270);
        BinaryPrimitives.WriteUInt32LittleEndian(vab.AsSpan(4), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(vab.AsSpan(0x12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(vab.AsSpan(0x14), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(vab.AsSpan(0x16), 1);
        vab[0x20 + 60 * 16] = 1;
        vab[0x21 + 60 * 16] = 127;
        vab[0x822] = 127;
        vab[0x823] = 64;
        vab[0x824] = 60;
        vab[0x827] = 127;
        BinaryPrimitives.WriteUInt16LittleEndian(vab.AsSpan(0x830), 0x000F);
        BinaryPrimitives.WriteUInt16LittleEndian(vab.AsSpan(0x832), 0x0010);
        BinaryPrimitives.WriteInt16LittleEndian(vab.AsSpan(0x836), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(vab.AsSpan(sizeTable + 2), 4);
        var vag = vab.AsSpan(sizeTable + 512, 32);
        vag[1] = SpuAdpcm.FlagLoopStart;
        vag.Slice(2, 14).Fill(0x77);
        vag[17] = SpuAdpcm.FlagEnd | SpuAdpcm.FlagLoop;
        vag.Slice(18, 14).Fill(0x99);
        return vab;
    }

    private sealed class ObservedSource(string name, Func<string, byte[]?> readCompanion) : AssetSource
    {
        public int SourceReads { get; private set; }
        public int CompanionReads => CompanionNames.Count;
        public List<string> CompanionNames { get; } = [];
        public override string DisplayName => "fixture.pre::audio/" + name;
        public override string EntryName => name;

        public override byte[] ReadBytes()
        {
            SourceReads++;
            throw new InvalidOperationException("Adapter must use the supplied SEQ bytes");
        }

        public override byte[]? TryReadCompanion(string nameWithExtension)
        {
            CompanionNames.Add(nameWithExtension);
            return readCompanion(nameWithExtension);
        }

        public override byte[] TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            throw new InvalidOperationException("Adapter must not broaden companion discovery");
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            throw new InvalidOperationException("Adapter must make one direct companion lookup");
        }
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
                if (!Directory.Exists(System.IO.Path.Combine(directory.FullName, "src", "NeversoftMultitool"))
                    || !Directory.Exists(
                        System.IO.Path.Combine(directory.FullName, "tests", "NeversoftMultitool.Tests")))
                {
                    continue;
                }

                _outputRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory.FullName, "TestOutput"));
                Path = System.IO.Path.Combine(_outputRoot, "seq-asset-source-tests-" + Guid.NewGuid().ToString("N"));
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
            Assert.StartsWith("seq-asset-source-tests-", System.IO.Path.GetFileName(target));
            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }
        }
    }
}