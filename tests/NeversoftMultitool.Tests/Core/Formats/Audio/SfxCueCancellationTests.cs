// SPDX-License-Identifier: 0BSD
using System.Collections;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks cancellation through real cue resolution, managed sample writing and owned scratch retirement.</summary>
public sealed class SfxCueCancellationTests
{
    private static readonly byte[] _sentinel = [0xC1, 0xA0, 0x57];
    private static readonly byte[] _malformedSheet = [0x12];
    private static readonly int[] _firstProgram = [0];
    private static readonly int[] _twoPrograms = [0, 1];
    private static readonly int[] _vabPrograms = [0, 0];
    private static readonly int[] _katSampleValues = [0x1000, 0x2000];
    private static readonly int[] _katSampleSizes = [4, 4];
    private static readonly int[] _vabSampleSizes = [16, 16];

    /// <summary>A canceled byte request cannot prepare a directory or normalize cancellation into conversion failure.</summary>
    [Fact]
    public void PreCanceledByteExtractionDoesNotPrepareOutput()
    {
        WithOutputRoot(root =>
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            cancellation.Cancel();

            var error = Assert.ThrowsAny<OperationCanceledException>(() => SfxExtractor.ExtractToWav(
                SfxTestBuilder.CreateSfx(_firstProgram), "bank", CreateBank("KAT"), root, cancellation.Token));

            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.False(Directory.Exists(root));
        });
    }

    /// <summary>Both filesystem overloads observe cancellation before probing a missing input or creating output.</summary>
    /// <param name="explicitStem">Whether the caller supplies the collision-safe output stem.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreCanceledFilesystemExtractionDoesNotProbeOrPrepareOutput(bool explicitStem)
    {
        WithOutputRoot(root =>
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            cancellation.Cancel();
            var input = Path.Combine(root, "missing.sfx");

            var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            {
                if (explicitStem)
                {
                    SfxExtractor.ExtractToWav(input, "bank", root, cancellation.Token);
                }
                else
                {
                    SfxExtractor.ExtractToWav(input, root, cancellation.Token);
                }
            });

            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.False(Directory.Exists(root));
        });
    }

    /// <summary>A canceled batch cannot return the normal false result that authorizes raw-bank fallback.</summary>
    /// <param name="hasSheet">Whether the batch would otherwise resolve one true cue sheet.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreCanceledBatchDoesNotSelectRawFallback(bool hasSheet)
    {
        WithOutputRoot(root =>
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            cancellation.Cancel();
            SfxCueSheetBatchInput[] sheets = hasSheet
                ? [new("voice.sfx", "sounds/voice.sfx", SfxTestBuilder.CreateSfx(_firstProgram))] : [];

            var error = Assert.ThrowsAny<OperationCanceledException>(() => SfxCueSheetBatchExporter.TryExtractToWav(
                sheets, "bank", CreateBank("KAT"), root, out _, cancellation.Token));

            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.False(Directory.Exists(root));
        });
    }

    /// <summary>Cancellation during sheet enumeration escapes resolution instead of signaling raw fallback.</summary>
    [Fact]
    public void CancellationDuringSheetResolutionDoesNotSelectRawFallback()
    {
        WithOutputRoot(root =>
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            SfxCueSheetBatchInput[] inputs =
            [
                new("malformed.sfx", "sounds/malformed.sfx", _malformedSheet),
                new("voice.sfx", "sounds/voice.sfx", SfxTestBuilder.CreateSfx(_firstProgram))
            ];
            var sheets = new CancelingList<SfxCueSheetBatchInput>(inputs, cancellation, 1);

            var error = Assert.ThrowsAny<OperationCanceledException>(() => SfxCueSheetBatchExporter.TryExtractToWav(
                sheets, "bank", CreateBank("KAT"), root, out _, cancellation.Token));

            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.Equal(2, sheets.ItemsYielded);
            Assert.True(sheets.EnumerationDisposed);
            Assert.False(Directory.Exists(root));
        });
    }

    /// <summary>Actual first-cue publication survives cancellation before the next cue, without overwriting caller data.</summary>
    /// <param name="format">The existing managed KAT PCM or VAB SPU decoder exercised by the plan.</param>
    [Theory]
    [InlineData("KAT")]
    [InlineData("VAB")]
    public void CancellationBetweenPublishedCuesRetainsPriorOutputAndRetiresScratch(string format)
    {
        WithOutputRoot(root =>
        {
            var bank = CreateBank(format);
            var originalBank = bank.Data.ToArray();
            var cues = format == "VAB"
                ? SfxTestBuilder.CreateSfx(_vabPrograms, _twoPrograms) : SfxTestBuilder.CreateSfx(_twoPrograms);
            Assert.True(SfxByteBankResolver.TryResolvePlanFromBytes(cues, bank, out var original, out var resolutionError),
                resolutionError);
            Assert.Equal(2, original.Mappings.Count);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var mappings = new CancelingList<SfxCueMapping>(original.Mappings, cancellation, 1);
            var plan = original with { Mappings = mappings };
            var bankOutput = Path.Combine(root, "bank");
            var legacyScratch = Path.Combine(bankOutput, "__sfx_tmp");
            Directory.CreateDirectory(legacyScratch);
            var sentinelPath = Path.Combine(bankOutput, "001.wav");
            var legacySentinel = Path.Combine(legacyScratch, "keep.bin");
            File.WriteAllBytes(sentinelPath, _sentinel);
            File.WriteAllBytes(legacySentinel, _sentinel);

            var error = Assert.ThrowsAny<OperationCanceledException>(() =>
                SfxExtractor.ExtractToWavCore(plan, "bank", root, cancellation.Token));

            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.Equal(2, mappings.ItemsYielded);
            Assert.True(mappings.EnumerationDisposed);
            AssertWave(Path.Combine(bankOutput, "000.wav"));
            Assert.Equal(_sentinel, File.ReadAllBytes(sentinelPath));
            Assert.Equal(_sentinel, File.ReadAllBytes(legacySentinel));
            Assert.Empty(Directory.EnumerateDirectories(bankOutput, ".__sfx_tmp_*"));
            Assert.Equal(originalBank, bank.Data);
        });
    }

    /// <summary>Cancellation at the final enumeration boundary cannot return a successful batch after publication.</summary>
    [Fact]
    public void CancellationAtEndDoesNotReturnSuccess()
    {
        WithOutputRoot(root =>
        {
            Assert.True(SfxByteBankResolver.TryResolvePlanFromBytes(SfxTestBuilder.CreateSfx(_firstProgram), CreateBank("KAT"),
                out var original, out var resolutionError), resolutionError);
            Assert.Single(original.Mappings);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var mappings = new CancelingList<SfxCueMapping>(original.Mappings, cancellation, original.Mappings.Count);

            var error = Assert.ThrowsAny<OperationCanceledException>(() => SfxExtractor.ExtractToWavCore(
                original with { Mappings = mappings }, "bank", root, cancellation.Token));

            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.True(mappings.EnumerationDisposed);
            AssertWave(Path.Combine(root, "bank", "000.wav"));
            Assert.Empty(Directory.EnumerateDirectories(Path.Combine(root, "bank"), ".__sfx_tmp_*"));
        });
    }

    /// <summary>A live token still executes the public batch path with exact cue filenames and sample count.</summary>
    [Fact]
    public void LiveTokenPreservesResolvedCueOutput()
    {
        WithOutputRoot(root =>
        {
            SfxCueSheetBatchInput[] sheets =
                [new("effects.sfx", "sounds/effects.sfx", SfxTestBuilder.CreateSfx(_twoPrograms))];

            var handled = SfxCueSheetBatchExporter.TryExtractToWav(sheets, "bank", CreateBank("KAT"), root,
                out var result, TestContext.Current.CancellationToken);

            Assert.True(handled);
            var conversion = Assert.IsType<AudioConvertResult>(result);
            Assert.True(conversion.Success, conversion.ErrorMessage);
            Assert.Equal(2, conversion.SamplesWritten);
            AssertWave(Path.Combine(root, "bank", "000.wav"));
            AssertWave(Path.Combine(root, "bank", "001.wav"));
            Assert.Equal(2, Directory.GetFiles(root, "*.wav", SearchOption.AllDirectories).Length);
            Assert.Empty(Directory.EnumerateDirectories(Path.Combine(root, "bank"), ".__sfx_tmp_*"));
        });
    }

    /// <summary>Reuses the existing tiny bank fixtures with genuine supported sample encodings.</summary>
    /// <param name="format">The explicit companion-bank format.</param>
    /// <returns>Independent sample-bank bytes whose two samples resolve through production cue mapping.</returns>
    private static SfxExtractor.SfxBankBytes CreateBank(string format) => format switch
    {
        "KAT" => new(SfxTestBuilder.CreateKat(_katSampleValues, _katSampleSizes, 16000), "KAT"),
        "VAB" => new(SfxTestBuilder.CreateVab(_vabSampleSizes), "VAB"),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>Confirms the preceding production decoder actually wrote a nonempty RIFF/WAVE output.</summary>
    /// <param name="path">The exact published cue path.</param>
    private static void AssertWave(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 44);
        Assert.True(bytes.AsSpan().StartsWith("RIFF"u8));
        Assert.True(bytes.AsSpan(8).StartsWith("WAVE"u8));
    }

    /// <summary>Assigns a unique repository TestOutput child without pre-creating cancellation-test output.</summary>
    /// <param name="test">The synchronous test body that alone may create this owned child.</param>
    private static void WithOutputRoot([JetBrains.Annotations.InstantHandle] Action<string> test)
    {
        var testOutput = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "TestOutput"));
        var root = Path.Combine(testOutput, $"sfx-cue-cancellation-{Guid.NewGuid():N}");
        try
        {
            test(root);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    /// <summary>Supplies original fixture items and cancels only at a deterministic real enumeration boundary.</summary>
    /// <typeparam name="T">The actual cue-mapping or cue-sheet row.</typeparam>
    /// <param name="items">Original production-resolved or independently authored fixture rows.</param>
    /// <param name="cancellation">The original caller request to cancel.</param>
    /// <param name="cancelBeforeIndex">The next row index, or Count to cancel after the final yielded row.</param>
    private sealed class CancelingList<T>(IReadOnlyList<T> items, CancellationTokenSource cancellation,
        int cancelBeforeIndex) : IReadOnlyList<T>
    {
        /// <summary>The number of rows actually yielded to production.</summary>
        internal int ItemsYielded { get; private set; }

        /// <summary>Whether production retired the actual borrowed enumeration after cancellation.</summary>
        internal bool EnumerationDisposed { get; private set; }

        /// <inheritdoc />
        public int Count => items.Count;

        /// <inheritdoc />
        public T this[int index] => items[index];

        /// <summary>Yields unchanged rows and makes cancellation observable without timers or decoder substitution.</summary>
        /// <returns>The original rows, with cancellation at exactly the requested next-item boundary.</returns>
        public IEnumerator<T> GetEnumerator()
        {
            try
            {
                for (var index = 0; index < items.Count; index++)
                {
                    if (index == cancelBeforeIndex)
                    {
                        cancellation.Cancel();
                    }
                    ItemsYielded++;
                    yield return items[index];
                }
                if (cancelBeforeIndex == items.Count)
                {
                    cancellation.Cancel();
                }
            }
            finally
            {
                EnumerationDisposed = true;
            }
        }

        /// <inheritdoc />
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
