using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class SeqConversionSafetyTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void PreCanceled_AllOverloadsPreserveExistingWaveAndInputs(int overload)
    {
        using var scratch = new ScratchDirectory();
        var seq = BuildSong();
        var vab = BuildBank();
        var input = scratch.Write("Song.SEQ", seq);
        var bank = scratch.Write("Song.vab", vab);
        var outputDirectory = Path.Combine(scratch.Path, "out");
        var output = WriteExistingWave(outputDirectory);
        var originalWave = File.ReadAllBytes(output);
        var source = new ObservedSource(vab) { ForbidCompanions = true };
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => overload switch
        {
            0 => SeqExtractor.ConvertToWav(input, outputDirectory, "protected", cancellation.Token),
            1 => SeqExtractor.ConvertToWav(seq, vab, "protected", outputDirectory, cancellation.Token),
            _ => SeqExtractor.ConvertToWav(source, seq, "protected", outputDirectory, cancellation.Token)
        });

        Assert.Equal(originalWave, File.ReadAllBytes(output));
        Assert.Equal(seq, File.ReadAllBytes(input));
        Assert.Equal(vab, File.ReadAllBytes(bank));
        Assert.Equal(0, source.CompanionReads);
        Assert.Equal(0, source.CompanionResolutions);
        Assert.Equal(0, source.SourceReads);
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void PreCanceled_PrecedesMissingPathAndNullArgumentValidation()
    {
        using var scratch = new ScratchDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => SeqExtractor.ConvertToWav(
            Path.Combine(scratch.Path, "absent.seq"), scratch.Path, cancellationToken: cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => SeqExtractor.ConvertToWav(
            (byte[])null!, null!, "protected", scratch.Path, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => SeqExtractor.ConvertToWav(
            (AssetSource)null!, null!, "protected", scratch.Path, cancellation.Token));
        Assert.Empty(Directory.GetFileSystemEntries(scratch.Path));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RecognizedMalformedEvents_FailBeforeCompanionIoAndPreserveExistingOutput(int variant)
    {
        using var scratch = new ScratchDirectory();
        var seq = MalformedSong(variant);
        var original = seq.ToArray();
        Assert.True(SeqFile.IsSeq(seq));
        Assert.Null(SeqFile.Parse(seq, cancellationToken: TestContext.Current.CancellationToken));
        var input = scratch.Write("Song.SEQ", seq); // Deliberately no companion on disk.
        var outputDirectory = Path.Combine(scratch.Path, "out");
        var output = WriteExistingWave(outputDirectory);
        var originalWave = File.ReadAllBytes(output);
        var source = new ObservedSource(BuildBank()) { ForbidCompanions = true };

        var sourceResult = SeqExtractor.ConvertToWav(source, seq, "protected", outputDirectory, TestContext.Current.CancellationToken);
        var pathResult = SeqExtractor.ConvertToWav(input, outputDirectory, "protected", TestContext.Current.CancellationToken);
        var bytesResult = SeqExtractor.ConvertToWav(seq, [], "protected", outputDirectory, TestContext.Current.CancellationToken);

        foreach (var result in new[] { sourceResult, pathResult, bytesResult })
        {
            AssertFailure(result);
            Assert.Equal("Malformed PSY-Q SEQ (pQES) event stream", result.ErrorMessage);
        }

        Assert.Equal(0, source.CompanionReads);
        Assert.Equal(0, source.CompanionResolutions);
        Assert.Equal(0, source.SourceReads);
        Assert.Equal(original, seq);
        Assert.Equal(original, File.ReadAllBytes(input));
        Assert.Equal(originalWave, File.ReadAllBytes(output));
        Assert.Equal(output, Assert.Single(Directory.GetFiles(outputDirectory)));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../escape")]
    [InlineData("..\\escape")]
    [InlineData("folder/song")]
    [InlineData("folder\\song")]
    [InlineData("C:escaped")]
    [InlineData("name:stream")]
    [InlineData("name\"quoted")]
    [InlineData("name<less")]
    [InlineData("name>more")]
    [InlineData("name|pipe")]
    [InlineData("name*wildcard")]
    [InlineData("name?wildcard")]
    [InlineData("name\0null")]
    public void UnsafeStem_IsRejectedBeforeCreatingAnyOutput(string stem)
    {
        using var scratch = new ScratchDirectory();
        var seq = BuildSong();
        var vab = BuildBank();
        var originalSeq = seq.ToArray();
        var originalVab = vab.ToArray();
        var outputDirectory = Path.Combine(scratch.Path, "not-created");

        var result = SeqExtractor.ConvertToWav(seq, vab, stem, outputDirectory, TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.Contains("safe filename", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.False(Directory.Exists(outputDirectory));
        Assert.Empty(Directory.GetFileSystemEntries(scratch.Path));
        Assert.Equal(originalSeq, seq);
        Assert.Equal(originalVab, vab);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MalformedOrOversizePlanFailure_PreservesExistingValidWaveAndRemovesStage(bool oversize)
    {
        using var scratch = new ScratchDirectory();
        var seq = oversize
            ? WithEvents([0xFF, 0xFF, 0xFF, 0x7F, 0xFF, 0x2F, 0])
            : MalformedSong(0);
        var vab = BuildBank();
        var originalSeq = seq.ToArray();
        var originalVab = vab.ToArray();
        if (oversize)
        {
            Assert.NotNull(SeqFile.Parse(seq, cancellationToken: TestContext.Current.CancellationToken));
        }

        var output = WriteExistingWave(scratch.Path);
        var originalWave = File.ReadAllBytes(output);

        var result = SeqExtractor.ConvertToWav(seq, vab, "protected", scratch.Path, TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.Contains(oversize ? "RIFF size limit" : "Malformed PSY-Q SEQ", result.ErrorMessage!,
            StringComparison.Ordinal);
        Assert.Equal(originalWave, File.ReadAllBytes(output));
        Assert.Equal(output, Assert.Single(Directory.GetFiles(scratch.Path)));
        Assert.Equal(originalSeq, seq);
        Assert.Equal(originalVab, vab);
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void CancellationAfterCompanionRead_PropagatesWithoutPublishingOrChangingInputs()
    {
        using var scratch = new ScratchDirectory();
        var seq = BuildSong();
        var vab = BuildBank();
        var originalSeq = seq.ToArray();
        var originalVab = vab.ToArray();
        var output = WriteExistingWave(scratch.Path);
        var originalWave = File.ReadAllBytes(output);
        using var cancellation = new CancellationTokenSource();
        var source = new ObservedSource(vab, cancellation.Cancel);

        Assert.ThrowsAny<OperationCanceledException>(() => SeqExtractor.ConvertToWav(
            source, seq, "protected", scratch.Path, cancellation.Token));

        Assert.Equal(1, source.CompanionReads);
        Assert.Equal(1, source.CompanionResolutions);
        Assert.Equal(0, source.SourceReads);
        Assert.Equal(originalWave, File.ReadAllBytes(output));
        Assert.Equal(originalSeq, seq);
        Assert.Equal(originalVab, vab);
        Assert.Equal(output, Assert.Single(Directory.GetFiles(scratch.Path)));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void CompanionReadIoError_IsAnOrdinaryFailureAndPreservesOutput()
    {
        using var scratch = new ScratchDirectory();
        var output = WriteExistingWave(scratch.Path);
        var originalWave = File.ReadAllBytes(output);
        var source = new ObservedSource(BuildBank(), () => throw new IOException("synthetic companion read failure"));

        var result = SeqExtractor.ConvertToWav(source, BuildSong(), "protected", scratch.Path, TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.Contains("synthetic companion read failure", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(originalWave, File.ReadAllBytes(output));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ByteApi_RejectsDestinationCopyOfEitherInput(bool bankCopy)
    {
        using var scratch = new ScratchDirectory();
        var seq = BuildSong();
        var vab = BuildBank();
        var originalSeq = seq.ToArray();
        var originalVab = vab.ToArray();
        var protectedBytes = bankCopy ? vab : seq;
        var output = scratch.Write("protected.wav", protectedBytes);

        var result = SeqExtractor.ConvertToWav(seq, vab, "protected", scratch.Path, TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.Contains("input song or companion bank byte copy", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(protectedBytes, File.ReadAllBytes(output));
        Assert.Equal(originalSeq, seq);
        Assert.Equal(originalVab, vab);
        Assert.Equal(output, Assert.Single(Directory.GetFiles(scratch.Path)));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LooseSourceNamedWav_CannotBeReplacedByItsOwnConversion(bool assetAdapter)
    {
        using var scratch = new ScratchDirectory();
        var seq = BuildSong();
        var vab = BuildBank();
        var input = scratch.Write("protected.wav", seq);
        var bank = scratch.Write("protected.vab", vab);

        var result = assetAdapter
            ? SeqExtractor.ConvertToWav(new FileSystemAssetSource(input), seq, "protected", scratch.Path, TestContext.Current.CancellationToken) : SeqExtractor.ConvertToWav(input, scratch.Path, "protected", TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.Contains("aliases", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(seq, File.ReadAllBytes(input));
        Assert.Equal(vab, File.ReadAllBytes(bank));
        Assert.Equal(2, Directory.GetFiles(scratch.Path).Length);
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LooseConversion_RejectsDestinationCopyOfCompanionBank(bool assetAdapter)
    {
        using var scratch = new ScratchDirectory();
        var seq = BuildSong();
        var vab = BuildBank();
        var input = scratch.Write("Song.SEQ", seq);
        var bank = scratch.Write("Song.vab", vab);
        var output = scratch.Write("protected.wav", vab);

        var result = assetAdapter
            ? SeqExtractor.ConvertToWav(new FileSystemAssetSource(input), seq, "protected", scratch.Path, TestContext.Current.CancellationToken) : SeqExtractor.ConvertToWav(input, scratch.Path, "protected", TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.Equal(seq, File.ReadAllBytes(input));
        Assert.Equal(vab, File.ReadAllBytes(bank));
        Assert.Equal(vab, File.ReadAllBytes(output));
        Assert.Equal(3, Directory.GetFiles(scratch.Path).Length);
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RealArchiveSource_ProtectsOuterCarrierCopyIncludingNestedJar(bool nested)
    {
        using var scratch = new ScratchDirectory();
        var seq = BuildSong();
        var vab = BuildBank();
        var songPackage = JarArchiveTests.Package(
            ("other/Song.vab", [0x41]),
            ("audio/Song.SEQ", seq),
            ("audio/Song.VAB", vab));
        var outerBytes = nested ? JarArchiveTests.Package(("nested/inner.jar", songPackage)) : songPackage;
        var carrier = scratch.Write("carrier.jar", outerBytes);
        // TryOpen is extension-routed; an exact .wav destination copy exercises
        // physical-carrier protection without inventing a .wav archive route.
        var destination = scratch.Write("protected.wav", outerBytes);
        var backend = ArchiveAssetBackend.TryOpen(carrier);
        Assert.NotNull(backend);
        using var outerFileSystem = backend.FileSystem;
        var inner = nested ? backend.TryOpenNested(backend.FindByPath("nested/inner.jar")!, TestContext.Current.CancellationToken) : null;
        if (nested)
        {
            Assert.NotNull(inner);
        }

        using var innerFileSystem = inner?.FileSystem;
        var selectedBackend = inner ?? backend;
        Assert.Equal(carrier, selectedBackend.ArchivePath);
        var entry = selectedBackend.FindByPath("audio/Song.SEQ");
        Assert.NotNull(entry);
        var source = new ArchiveAssetSource(selectedBackend, entry);
        Assert.Null(source.FileSystemPath);
        Assert.Equal(seq, source.ReadBytes());
        Assert.Equal(vab, source.TryReadCompanion("Song.vab"));

        var result = SeqExtractor.ConvertToWav(source, seq, "protected", scratch.Path, TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.Contains("protected source file", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(outerBytes, File.ReadAllBytes(carrier));
        Assert.Equal(outerBytes, File.ReadAllBytes(destination));
        Assert.Equal(seq, source.ReadBytes());
        Assert.Equal(vab, source.TryReadCompanion("Song.vab"));
        Assert.Equal(2, Directory.GetFiles(scratch.Path).Length);
        AssertNoTemporaryFiles(scratch.Path);
    }

    private static void AssertFailure(AudioConvertResult result)
    {
        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(0, result.SamplesWritten);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    private static void AssertNoTemporaryFiles(string directory)
    {
        Assert.Empty(Directory.GetFiles(directory, "*.tmp", SearchOption.AllDirectories));
    }

    private static string WriteExistingWave(string directory)
    {
        var path = Path.Combine(directory, "protected.wav");
        WavWriter.WritePcm16(path, 22050, 1, [123, -456, 789, -1234]);
        return path;
    }

    private static byte[] BuildSong()
    {
        return WithEvents(
            [0, 0x90, 60, 127, 48, 0x80, 60, 0, 0, 0xFF, 0x2F, 0]);
    }

    private static byte[] MalformedSong(int variant)
    {
        return WithEvents(variant switch
        {
            0 => [0, 0x90, 60, 127], // Missing EOT despite valid recognition header.
            1 => [0, 0x90, 60, 128, 0, 0xFF, 0x2F, 0],
            2 => [0, 0xFF, 0x51, 3, 0, 0, 0, 0, 0xFF, 0x2F, 0],
            _ => [0, 0xFF, 0x2F, 1, 0]
        });
    }

    private static byte[] WithEvents(byte[] events)
    {
        return
        [
            (byte)'p', (byte)'Q', (byte)'E', (byte)'S', 0, 0, 0, 1,
            0x01, 0xE0, 0x07, 0xA1, 0x20, 4, 2,
            .. events
        ];
    }

    private static byte[] BuildBank()
    {
        const int sizeTable = 0xA20;
        var data = new byte[sizeTable + 512 + 32];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x56414270);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x14), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x16), 1);
        data[0x20] = 1;
        data[0x21] = 127;
        data[0x822] = 127;
        data[0x823] = 64;
        data[0x824] = 60;
        data[0x827] = 127;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x830), 0x000F);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x832), 0x0010);
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(0x836), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(sizeTable + 2), 4);
        var samples = data.AsSpan(sizeTable + 512);
        samples[1] = SpuAdpcm.FlagLoopStart;
        samples.Slice(2, 14).Fill(0x77);
        samples[17] = SpuAdpcm.FlagEnd | SpuAdpcm.FlagLoop;
        samples.Slice(18, 14).Fill(0x99);
        return data;
    }

    private sealed class ObservedSource(byte[] bank, Action? afterRead = null) : AssetSource
    {
        public bool ForbidCompanions { get; init; }
        public int SourceReads { get; private set; }
        public int CompanionReads { get; private set; }
        public int CompanionResolutions { get; private set; }
        public override string DisplayName => "synthetic.jar::audio/Song.SEQ";
        public override string EntryName => "Song.SEQ";

        public override byte[] ReadBytes()
        {
            SourceReads++;
            throw new InvalidOperationException("Converter must use the supplied SEQ bytes");
        }

        public override string? TryResolveCompanionPath(string nameWithExtension)
        {
            CompanionResolutions++;
            if (ForbidCompanions)
            {
                throw new InvalidOperationException("Unexpected companion path lookup");
            }

            Assert.Equal("Song.vab", nameWithExtension);
            return null;
        }

        public override byte[] TryReadCompanion(string nameWithExtension)
        {
            CompanionReads++;
            if (ForbidCompanions)
            {
                throw new InvalidOperationException("Unexpected companion read");
            }

            Assert.Equal("Song.vab", nameWithExtension);
            afterRead?.Invoke();
            return bank;
        }

        public override byte[] TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            throw new InvalidOperationException("Unexpected broader companion lookup");
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            throw new InvalidOperationException("Unexpected separate companion existence probe");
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
                if (!File.Exists(System.IO.Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
                {
                    continue;
                }

                _outputRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory.FullName, "TestOutput"));
                Path = System.IO.Path.Combine(_outputRoot, "seq-conversion-safety-" + Guid.NewGuid().ToString("N"));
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
            Assert.StartsWith("seq-conversion-safety-", System.IO.Path.GetFileName(target));
            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }
        }

        public string Write(string name, byte[] bytes)
        {
            var path = System.IO.Path.Combine(Path, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }
    }
}