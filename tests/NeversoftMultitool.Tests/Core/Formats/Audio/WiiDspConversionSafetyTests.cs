using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class WiiDspConversionSafetyTests(ITestOutputHelper outputLog)
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Convert_AllOverloadsPublishExactPcmAndPreserveSource(int overload)
    {
        using var scratch = new WiiDspSafetyDirectory();
        var encoded = WiiDspStreamingFixture.BuildTransitions(out var expectedPcm);
        var original = encoded.ToArray();
        var input = scratch.Write("source", encoded);
        var output = WriteExistingWave(scratch.Path);

        var result = Convert(overload, encoded, input, "protected", scratch.Path, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten); // WAV files, not PCM frames.
        Assert.Equal(WiiDspStreamingFixture.ExpectedWave(expectedPcm), File.ReadAllBytes(output));
        Assert.Equal(original, encoded);
        Assert.Equal(original, File.ReadAllBytes(input));
        Assert.Equal(2, Directory.GetFiles(scratch.Path).Length);
        AssertNoTemporaryFiles(scratch.Path);
        Assert.Equal(WiiDspAudio.Probe(encoded, cancellationToken: TestContext.Current.CancellationToken), WiiDspAudio.Probe(input, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void PreCanceled_AllConversionOverloadsPreserveOutputsAndSources(int overload)
    {
        using var scratch = new WiiDspSafetyDirectory();
        var encoded = WiiDspStreamingFixture.BuildRepeated(31);
        var input = scratch.Write("source", encoded);
        var output = WriteExistingWave(scratch.Path);
        var originalOutput = File.ReadAllBytes(output);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            Convert(overload, encoded, input, "protected", scratch.Path, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(encoded, File.ReadAllBytes(input));
        Assert.Equal(originalOutput, File.ReadAllBytes(output));
        Assert.Equal(2, Directory.GetFiles(scratch.Path).Length);
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void PreCanceled_PrecedesNullArgumentsMissingPathAndAssetReads()
    {
        using var scratch = new WiiDspSafetyDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var source = new WiiDspObservedSource([], () => throw new InvalidOperationException("Unexpected source read"));

        Assert.ThrowsAny<OperationCanceledException>(() => WiiDspAudio.ConvertToWav(
            (byte[])null!, "protected", scratch.Path, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => WiiDspAudio.ConvertToWav(
            Path.Combine(scratch.Path, "absent"), "protected", scratch.Path, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => WiiDspAudio.ConvertToWav(
            (AssetSource)null!, "protected", scratch.Path, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => WiiDspAudio.ConvertToWav(
            source, "protected", scratch.Path, cancellation.Token));

        Assert.Equal(0, source.Reads);
        Assert.Empty(Directory.GetFileSystemEntries(scratch.Path));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void MalformedPreflight_AllOverloadsRemainSkippedAndPreserveValidOutput(int variant)
    {
        using var scratch = new WiiDspSafetyDirectory();
        var valid = WiiDspStreamingFixture.BuildTransitions(out _);
        var encoded = variant switch
        {
            0 => [],
            1 => valid[..^1],
            2 => [.. valid, 0],
            _ => valid.ToArray()
        };
        if (variant == 3)
        {
            encoded[0x70] = 0x80;
        }

        var original = encoded.ToArray();
        var input = scratch.Write("source", encoded);
        var output = WriteExistingWave(scratch.Path);
        var originalOutput = File.ReadAllBytes(output);

        for (var overload = 0; overload < 3; overload++)
        {
            var result = Convert(overload, encoded, input, "protected", scratch.Path, TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.True(result.Skipped);
            Assert.Equal(0, result.SamplesWritten);
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
            Assert.Equal(originalOutput, File.ReadAllBytes(output));
        }

        Assert.Equal(original, encoded);
        Assert.Equal(original, File.ReadAllBytes(input));
        Assert.Null(WiiDspAudio.Probe(input, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(2, Directory.GetFiles(scratch.Path).Length);
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../escaped")]
    [InlineData("..\\escaped")]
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
    public void UnsafeStem_CreatesNoOutputAndPreservesInputBytes(string stem)
    {
        using var scratch = new WiiDspSafetyDirectory();
        var encoded = WiiDspStreamingFixture.BuildRepeated(31);
        var original = encoded.ToArray();
        var outputDirectory = Path.Combine(scratch.Path, "not-created");

        var result = WiiDspAudio.ConvertToWav(encoded, stem, outputDirectory, TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.False(Directory.Exists(outputDirectory));
        Assert.Empty(Directory.GetFileSystemEntries(scratch.Path));
        Assert.Equal(original, encoded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ExistingEncodedSourceCopy_IsProtectedAcrossConversionOverloads(int overload)
    {
        using var scratch = new WiiDspSafetyDirectory();
        // More than 64 KiB exercises multiple source-copy comparison chunks.
        var encoded = WiiDspStreamingFixture.BuildRepeated(150000);
        var original = encoded.ToArray();
        var input = scratch.Write("source", encoded);
        var output = scratch.Write("protected.wav", encoded);

        var result = Convert(overload, encoded, input, "protected", scratch.Path, TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.Equal(original, File.ReadAllBytes(input));
        Assert.Equal(original, File.ReadAllBytes(output));
        Assert.Equal(original, encoded);
        Assert.Equal(2, Directory.GetFiles(scratch.Path).Length);
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceNamedWav_CannotBeReplacedThroughPathOrFilesystemAsset(bool assetAdapter)
    {
        using var scratch = new WiiDspSafetyDirectory();
        var encoded = WiiDspStreamingFixture.BuildRepeated(31);
        var input = scratch.Write("protected.wav", encoded);
        // The /./ component tests canonical rather than textual path comparison.
        var aliasedDirectory = Path.Combine(scratch.Path, ".");

        var result = assetAdapter
            ? WiiDspAudio.ConvertToWav(new FileSystemAssetSource(input), "protected", aliasedDirectory, TestContext.Current.CancellationToken) : WiiDspAudio.ConvertToWav(input, "protected", aliasedDirectory, TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.Equal(encoded, File.ReadAllBytes(input));
        Assert.Equal(input, Assert.Single(Directory.GetFiles(scratch.Path)));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void ParentDirectoryLink_CannotRedirectOutputOntoSource()
    {
        using var scratch = new WiiDspSafetyDirectory();
        var sourceDirectory = Path.Combine(scratch.Path, "source-directory");
        Directory.CreateDirectory(sourceDirectory);
        var encoded = WiiDspStreamingFixture.BuildRepeated(31);
        var source = Path.Combine(sourceDirectory, "protected.wav");
        File.WriteAllBytes(source, encoded);
        var linkPath = Path.Combine(scratch.Path, "source-alias");
        try
        {
            try
            {
                Directory.CreateSymbolicLink(linkPath, sourceDirectory);
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException
                                              or PlatformNotSupportedException)
            {
                Assert.Skip("Directory symbolic links are unavailable to this test process: " + error.Message);
            }

            var result = WiiDspAudio.ConvertToWav(source, "protected", linkPath, TestContext.Current.CancellationToken);

            AssertFailure(result);
            Assert.Equal(encoded, File.ReadAllBytes(source));
            Assert.Equal(source, Assert.Single(Directory.GetFiles(sourceDirectory)));
        }
        finally
        {
            // Delete only this owned link entry, never its target recursively.
            if (new DirectoryInfo(linkPath).LinkTarget != null)
            {
                Directory.Delete(linkPath);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArchiveAndNestedArchiveSources_ProtectOuterCarrierCopies(bool nested)
    {
        using var scratch = new WiiDspSafetyDirectory();
        var encoded = WiiDspStreamingFixture.BuildTransitions(out _);
        var innerBytes = JarArchiveTests.Package(("audio/source", encoded));
        var carrierBytes = nested ? JarArchiveTests.Package(("nested/inner.jar", innerBytes)) : innerBytes;
        var carrierPath = scratch.Write("carrier.jar", carrierBytes);
        var output = scratch.Write("protected.wav", carrierBytes);
        var backend = ArchiveAssetBackend.TryOpen(carrierPath);
        Assert.NotNull(backend);
        using var outerFileSystem = backend.FileSystem;
        var inner = nested ? backend.TryOpenNested(backend.FindByPath("nested/inner.jar")!, TestContext.Current.CancellationToken) : null;
        if (nested)
        {
            Assert.NotNull(inner);
        }

        using var innerFileSystem = inner?.FileSystem;
        var selected = inner ?? backend;
        Assert.Equal(carrierPath, selected.ArchivePath);
        var entry = selected.FindByPath("audio/source");
        Assert.NotNull(entry);
        var source = new ArchiveAssetSource(selected, entry);

        var result = WiiDspAudio.ConvertToWav(source, "protected", scratch.Path, TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.Equal(carrierBytes, File.ReadAllBytes(carrierPath));
        Assert.Equal(carrierBytes, File.ReadAllBytes(output));
        Assert.Equal(encoded, source.ReadBytes());
        Assert.Equal(2, Directory.GetFiles(scratch.Path).Length);
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void ArchiveSource_ConvertsExactEntryWithoutCompanionsOrTemporaryExtraction()
    {
        using var scratch = new WiiDspSafetyDirectory();
        var encoded = WiiDspStreamingFixture.BuildTransitions(out var expected);
        var package = JarArchiveTests.Package(("audio/source", encoded));
        var carrier = scratch.Write("carrier.jar", package);
        var backend = ArchiveAssetBackend.TryOpen(carrier);
        Assert.NotNull(backend);
        using var fileSystem = backend.FileSystem;
        var entry = backend.FindByPath("audio/source");
        Assert.NotNull(entry);

        var result = WiiDspAudio.ConvertToWav(new ArchiveAssetSource(backend, entry), "sound", scratch.Path, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(WiiDspStreamingFixture.ExpectedWave(expected),
            File.ReadAllBytes(Path.Combine(scratch.Path, "sound.wav")));
        Assert.Equal(package, File.ReadAllBytes(carrier));
        Assert.Equal(2, Directory.GetFiles(scratch.Path).Length);
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AssetReadCancellation_PropagatesEvenIfReadAlsoThrowsIo(bool throwIo)
    {
        using var scratch = new WiiDspSafetyDirectory();
        var encoded = WiiDspStreamingFixture.BuildRepeated(31);
        var original = encoded.ToArray();
        var output = WriteExistingWave(scratch.Path);
        var originalOutput = File.ReadAllBytes(output);
        using var cancellation = new CancellationTokenSource();
        var source = new WiiDspObservedSource(encoded, () =>
        {
            cancellation.Cancel();
            if (throwIo)
            {
                throw new IOException("synthetic canceled source read");
            }
        });

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            WiiDspAudio.ConvertToWav(source, "protected", scratch.Path, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, source.Reads);
        Assert.Equal(originalOutput, File.ReadAllBytes(output));
        Assert.Equal(original, encoded);
        Assert.Equal(output, Assert.Single(Directory.GetFiles(scratch.Path)));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void OrdinarySourceIoFailure_IsNotSkippedAndPreservesExistingOutput()
    {
        using var scratch = new WiiDspSafetyDirectory();
        var output = WriteExistingWave(scratch.Path);
        var original = File.ReadAllBytes(output);
        var source = new WiiDspObservedSource([], () => throw new IOException("synthetic DSP source failure"));

        var result = WiiDspAudio.ConvertToWav(source, "protected", scratch.Path, TestContext.Current.CancellationToken);

        AssertFailure(result);
        Assert.Contains("synthetic DSP source failure", result.ErrorMessage!, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllBytes(output));
        Assert.Equal(output, Assert.Single(Directory.GetFiles(scratch.Path)));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Theory]
    [InlineData(0)] // Invalid predictor after earlier frames have produced staged PCM.
    [InlineData(1)] // Cancellation during a middle PCM block.
    [InlineData(2)] // Cancellation during the final PCM block.
    [InlineData(3)] // Ordinary destination write failure.
    [InlineData(4)] // Cancellation plus destination write failure.
    [InlineData(5)] // Unexpected byte after otherwise complete authored payload.
    public void TransactionalWriter_FailuresAfterRenderingNeverPublishAndRemoveStage(int variant)
    {
        using var scratch = new WiiDspSafetyDirectory();
        var encoded = WiiDspStreamingFixture.BuildRepeated(variant == 2 ? 3 : 200000);
        if (variant == 0)
        {
            encoded[^8] = 0x80;
        }

        if (variant == 5)
        {
            encoded = [.. encoded, 0];
        }

        var source = scratch.Write("source", encoded);
        var output = WriteExistingWave(scratch.Path);
        var originalOutput = File.ReadAllBytes(output);
        using var cancellation = new CancellationTokenSource();
        long stagedPcmBytes = 0;

        var error = Record.Exception(() => TransactionalOutputFile.WriteTransactionally(output, [source], stage =>
        {
            using var input = new WiiDspObservedInput(encoded);
            using var file = new FileStream(stage, FileMode.CreateNew, FileAccess.Write);
            using var observed = new WiiDspObservedOutput(file, () =>
            {
                if (variant is 1 or 2 or 4)
                {
                    cancellation.Cancel();
                }

                if (variant is 3 or 4)
                {
                    throw new IOException("synthetic staged write failure");
                }
            });
            try
            {
                WiiDspAudio.WriteWave(observed, input, cancellation.Token);
            }
            finally
            {
                stagedPcmBytes = Math.Max(0, observed.BytesWritten - 44);
            }
        }, cancellation.Token));

        Assert.NotNull(error);
        if (variant is 1 or 2 or 4)
        {
            Assert.IsAssignableFrom<OperationCanceledException>(error);
        }
        else if (variant == 3)
        {
            Assert.IsType<IOException>(error);
        }
        else
        {
            WiiDspStreamingTests.AssertMalformed(error);
        }

        Assert.True(stagedPcmBytes > 0, "Failure witness must follow actual staged PCM writes");
        Assert.Equal(originalOutput, File.ReadAllBytes(output));
        Assert.Equal(encoded, File.ReadAllBytes(source));
        Assert.Equal(2, Directory.GetFiles(scratch.Path).Length);
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void TransactionalWriter_RiffOverflowPreservesExistingWaveWithoutPayloadAllocation()
    {
        using var scratch = new WiiDspSafetyDirectory();
        var output = WriteExistingWave(scratch.Path);
        var original = File.ReadAllBytes(output);
        using var input = new WiiDspVirtualInput(checked((int)((uint.MaxValue - 36L) / 2 + 1)),
            forbidPayloadReads: true);

        var error = Record.Exception(() => TransactionalOutputFile.WriteTransactionally(output, [], stage =>
        {
            using var destination = new FileStream(stage, FileMode.CreateNew, FileAccess.Write);
            WiiDspAudio.WriteWave(destination, input);
        }, TestContext.Current.CancellationToken));

        Assert.NotNull(error);
        Assert.Contains("RIFF", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(WiiDspAudio.HeaderSize, input.BytesRead);
        Assert.Equal(original, File.ReadAllBytes(output));
        Assert.Equal(output, Assert.Single(Directory.GetFiles(scratch.Path)));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void PhysicalPathConversion_DoesNotMaterializeEncodedOrPcmSizedArrays()
    {
        using var scratch = new WiiDspSafetyDirectory();
        var warm = scratch.Write("warm", WiiDspStreamingFixture.BuildRepeated(14));
        Assert.True(WiiDspAudio.ConvertToWav(warm, "warm-output", scratch.Path, TestContext.Current.CancellationToken).Success);
        const int sampleCount = 4_000_003;
        var encoded = WiiDspStreamingFixture.BuildRepeated(sampleCount);
        var source = scratch.Write("source", encoded);
        var allocationStart = GC.GetAllocatedBytesForCurrentThread();

        var result = WiiDspAudio.ConvertToWav(source, "sound", scratch.Path, TestContext.Current.CancellationToken);

        var allocation = GC.GetAllocatedBytesForCurrentThread() - allocationStart;
        outputLog.WriteLine($"DSP physical conversion: samples={sampleCount}, allocatedBytes={allocation}, " +
                            $"encodedBytes={encoded.Length}, expectedWavBytes={44L + sampleCount * 2L}");
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.InRange(allocation, 0, 2_000_000);
        Assert.Equal(44L + sampleCount * 2L, new FileInfo(Path.Combine(scratch.Path, "sound.wav")).Length);
        Assert.Equal(encoded, File.ReadAllBytes(source));
        AssertNoTemporaryFiles(scratch.Path);
    }

    private static AudioConvertResult Convert(int overload, byte[] bytes, string path, string stem,
        string directory, CancellationToken cancellationToken = default)
    {
        return overload switch
        {
            0 => WiiDspAudio.ConvertToWav(bytes, stem, directory, cancellationToken),
            1 => WiiDspAudio.ConvertToWav(path, stem, directory, cancellationToken),
            _ => WiiDspAudio.ConvertToWav(new FileSystemAssetSource(path), stem, directory, cancellationToken)
        };
    }

    private static void AssertFailure(AudioConvertResult result)
    {
        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(0, result.SamplesWritten);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    private static string WriteExistingWave(string directory)
    {
        var output = Path.Combine(directory, "protected.wav");
        File.WriteAllBytes(output, WiiDspStreamingFixture.ExpectedWave([123, -456, 789]));
        return output;
    }

    private static void AssertNoTemporaryFiles(string directory)
    {
        Assert.Empty(Directory.GetFiles(directory, "*.tmp", SearchOption.AllDirectories));
    }

    private sealed class WiiDspObservedSource(byte[] bytes, Action? afterRead = null) : AssetSource
    {
        public int Reads { get; private set; }
        public override string DisplayName => "synthetic.jar::audio/source";
        public override string EntryName => "source";

        public override byte[] ReadBytes()
        {
            Reads++;
            afterRead?.Invoke();
            return bytes;
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            throw new InvalidOperationException("DSP conversion requires no companion lookup");
        }

        public override byte[] TryReadCompanion(string nameWithExtension)
        {
            throw new InvalidOperationException("DSP conversion requires no companion lookup");
        }

        public override byte[] TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            throw new InvalidOperationException("DSP conversion requires no companion lookup");
        }
    }
}

internal sealed class WiiDspSafetyDirectory : IDisposable
{
    private const string Prefix = "wii-dsp-streaming-safety-";
    private readonly string _outputRoot;

    public WiiDspSafetyDirectory()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (!File.Exists(System.IO.Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                continue;
            }

            _outputRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(directory.FullName, "TestOutput"));
            Path = System.IO.Path.Combine(_outputRoot, Prefix + Guid.NewGuid().ToString("N"));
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
        Assert.StartsWith(Prefix, System.IO.Path.GetFileName(target));
        if (Directory.Exists(target))
        {
            Directory.Delete(target, true);
        }
    }

    public string Write(string name, byte[] bytes)
    {
        var target = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, name));
        Assert.Equal(Path, System.IO.Path.GetDirectoryName(target));
        File.WriteAllBytes(target, bytes);
        return target;
    }
}