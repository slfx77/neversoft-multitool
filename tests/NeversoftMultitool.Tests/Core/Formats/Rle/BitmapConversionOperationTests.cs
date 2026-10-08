using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Rle;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Rle;

/// <summary>Verifies bitmap adapter failures and cancellation through the shared sequential batch operation.</summary>
public sealed class BitmapConversionOperationTests
{
    /// <summary>Decode and source-read failures remain per-item outcomes, allowing a later valid bitmap to be written.</summary>
    [Fact]
    public async Task Batch_DecodeAndReadFailures_ContinueToValidOutput()
    {
        using var scratch = new ScratchDirectory();
        var malformed = new ObservedSource("broken.rle", "NOPE"u8.ToArray());
        var missing = new FileSystemAssetSource(Path.Combine(scratch.Path, "missing.bmr"));
        var valid = new ObservedSource("valid.bmr", BuildBmr());
        BitmapConversionRequest[] plans =
        [
            new(malformed, 1, Path.Combine(scratch.Path, "malformed", "broken.png")),
            new(missing, 1, Path.Combine(scratch.Path, "missing", "missing.png")),
            new(valid, 1, Path.Combine(scratch.Path, "successful", "valid.png"))
        ];
        var completed = new List<SequentialOperationItemResult<BitmapConversionRequest, BitmapConversionOutcome>>();
        var request = new SequentialOperationRequest<BitmapConversionRequest, BitmapConversionOutcome>(
            plans, completed: completed.Add);
        var operation = new SequentialOperation<BitmapConversionRequest, BitmapConversionOutcome>(
            new BitmapConversionOperation());

        var results = await operation.ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(3, results.Count);
        Assert.Equal(results, completed);
        for (var index = 0; index < results.Count; index++)
        {
            Assert.Equal(index, results[index].Index);
            Assert.Same(plans[index], results[index].Input);
        }

        Assert.False(results[0].Result.Success);
        Assert.Equal(0, results[0].Result.LevelsWritten);
        Assert.NotNull(results[0].Result.ErrorMessage);
        Assert.False(results[1].Result.Success);
        Assert.Equal(0, results[1].Result.LevelsWritten);
        Assert.NotNull(results[1].Result.ErrorMessage);
        Assert.True(results[2].Result.Success, results[2].Result.ErrorMessage);
        Assert.Equal(1, results[2].Result.LevelsWritten);
        Assert.Null(results[2].Result.ErrorMessage);
        Assert.Equal(1, malformed.OpenCount);
        Assert.Equal(1, valid.OpenCount);
        Assert.Equal(TestContext.Current.CancellationToken, valid.OpenToken);
        Assert.False(Directory.Exists(Path.GetDirectoryName(plans[0].OutputPath)));
        Assert.False(Directory.Exists(Path.GetDirectoryName(plans[1].OutputPath)));
        Assert.Equal(plans[2].OutputPath,
            Assert.Single(Directory.EnumerateFiles(scratch.Path, "*", SearchOption.AllDirectories)));
        using var png = await Image.LoadAsync<Rgb24>(plans[2].OutputPath, TestContext.Current.CancellationToken);
        Assert.Equal((1, 1), (png.Width, png.Height));
        Assert.Equal(new Rgb24(248, 0, 0), png[0, 0]);
    }

    /// <summary>Cancellation from the completion observer retains the completed PNG and prevents opening the next source.</summary>
    [Fact]
    public async Task Batch_CancellationAfterCompletion_PreservesOutputAndDoesNotReadLaterItem()
    {
        using var scratch = new ScratchDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var first = new ObservedSource("first.bmr", BuildBmr());
        var later = new ObservedSource("later.bmr", BuildBmr());
        BitmapConversionRequest[] plans =
        [
            new(first, 1, Path.Combine(scratch.Path, "completed", "first.png")),
            new(later, 1, Path.Combine(scratch.Path, "not-started", "later.png"))
        ];
        var completed = new List<SequentialOperationItemResult<BitmapConversionRequest, BitmapConversionOutcome>>();
        byte[]? completedBytes = null;
        var request = new SequentialOperationRequest<BitmapConversionRequest, BitmapConversionOutcome>(
            plans, completed: item =>
            {
                completed.Add(item);
                completedBytes = File.ReadAllBytes(item.Input.OutputPath);
                cancellation.Cancel();
            });
        var operation = new SequentialOperation<BitmapConversionRequest, BitmapConversionOutcome>(
            new BitmapConversionOperation());

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            operation.ExecuteAsync(request, cancellation.Token));

        Assert.Equal(cancellation.Token, exception.CancellationToken);
        var observed = Assert.Single(completed);
        Assert.Equal(0, observed.Index);
        Assert.Same(plans[0], observed.Input);
        Assert.True(observed.Result.Success, observed.Result.ErrorMessage);
        Assert.Equal(1, observed.Result.LevelsWritten);
        Assert.Equal(1, first.OpenCount);
        Assert.Equal(cancellation.Token, first.OpenToken);
        Assert.Equal(0, later.OpenCount);
        Assert.NotNull(completedBytes);
        Assert.Equal(completedBytes,
            await File.ReadAllBytesAsync(plans[0].OutputPath, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(plans[1].OutputPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(plans[1].OutputPath)));
        Assert.Equal(plans[0].OutputPath,
            Assert.Single(Directory.EnumerateFiles(scratch.Path, "*", SearchOption.AllDirectories)));
        using var png = await Image.LoadAsync<Rgb24>(plans[0].OutputPath, TestContext.Current.CancellationToken);
        Assert.Equal((1, 1), (png.Width, png.Height));
        Assert.Equal(new Rgb24(248, 0, 0), png[0, 0]);
    }

    /// <summary>Builds one red RGBA5551 pixel with the BMR format's required eight trailing padding bytes.</summary>
    private static byte[] BuildBmr() =>
        [0x1F, 0, 0, 0, 0, 0, 0, 0, 0, 0]; // Red RGBA5551 pixel and eight padding bytes.

    /// <summary>Provides synthetic archive-style input while recording cursor opens and rejecting legacy or companion reads.</summary>
    private sealed class ObservedSource(string name, byte[] data) : AssetSource
    {
        public int OpenCount { get; private set; }
        public CancellationToken OpenToken { get; private set; }
        public override string DisplayName => "synthetic.wad::" + name;
        public override string EntryName => name;

        /// <summary>Records the open request and supplies a new read-only cursor over the synthetic encoded bitmap.</summary>
        public override Stream OpenRead(CancellationToken cancellationToken = default)
        {
            OpenCount++;
            OpenToken = cancellationToken;
            return new MemoryStream(data, writable: false);
        }

        /// <summary>Rejects the legacy byte-array path so these tests require the conversion operation to open a cursor.</summary>
        public override byte[] ReadBytes() =>
            throw new InvalidOperationException("Conversion must use the source cursor.");

        /// <summary>Rejects companion probes because every bitmap fixture is self-contained.</summary>
        public override bool CompanionExists(string nameWithExtension) =>
            throw new InvalidOperationException("Bitmap conversion must not read companions.");

        /// <summary>Rejects exact-name companion reads that bitmap conversion must not request.</summary>
        public override byte[]? TryReadCompanion(string nameWithExtension) =>
            throw new InvalidOperationException("Bitmap conversion must not read companions.");

        /// <summary>Rejects broader companion searches that bitmap conversion must not request.</summary>
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) =>
            throw new InvalidOperationException("Bitmap conversion must not read companions.");
    }

    /// <summary>Owns an isolated directory under the repository's TestOutput root with guarded recursive cleanup.</summary>
    private sealed class ScratchDirectory : IDisposable
    {
        private const string Prefix = "bitmap-operation-tests-";
        private readonly string _outputRoot;

        /// <summary>Locates the repository from the test binary and creates a uniquely named output directory.</summary>
        public ScratchDirectory()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
                 directory != null;
                 directory = directory.Parent)
            {
                if (!Directory.Exists(System.IO.Path.Combine(directory.FullName, "src", "NeversoftMultitool"))
                    || !Directory.Exists(System.IO.Path.Combine(directory.FullName, "tests", "NeversoftMultitool.Tests")))
                {
                    continue;
                }

                _outputRoot = System.IO.Path.Combine(directory.FullName, "TestOutput");
                Path = System.IO.Path.Combine(_outputRoot, Prefix + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
                return;
            }

            throw new DirectoryNotFoundException("Could not locate repository TestOutput.");
        }

        public string Path { get; }

        /// <summary>Deletes this test's output only after the shared cleanup helper validates its parent and name.</summary>
        public void Dispose() => TestDirectoryCleanup.Delete(Path, _outputRoot, Prefix);
    }
}
