using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Trg;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Checks the actual script operation's staged publication against its original text writers and caller policies.</summary>
public sealed class ScriptStagedExportTests
{
    /// <summary>Both parsers and cached graphs overwrite successfully with exact prior writer bytes, statistics, names, and no BOM.</summary>
    /// <param name="qb">Selects QB source instead of TRG JSON.</param>
    /// <param name="cached">Whether the caller supplies a previously parsed graph.</param>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task SuccessfulExportMatchesOriginalWriterAndCapturedParsePolicies(bool qb, bool cached)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var entryName = qb ? "[caf\u00E9].qb.ps2" : "[caf\u00E9].trg.n64";
        var bytes = qb ? BuildQb() : ScriptSourceScannerFixture.BuildTerminatorTrg();
        var source = new ObservedSource(entryName, bytes);
        var parsedQb = qb ? QbFile.Parse(bytes, entryName) : null;
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var parsedTrg = qb ? null : TrgFile.Parse(reader, entryName);
        if (qb && cached)
        {
            // A real cached graph can contain Unicode even though legacy token strings use ASCII.
            parsedQb!.Tokens.Insert(parsedQb.Tokens.Count - 1,
                new QbToken { Type = QbTokenType.String, StringValue = "caf\u00E9 \u03BB" });
        }
        var referencePath = Path.Combine(directory.Path, qb ? "reference.q" : "reference.json");
        if (qb)
        {
            await File.WriteAllTextAsync(referencePath, QbDecompiler.Decompile(parsedQb!), token);
        }
        else
        {
            parsedTrg!.WriteJson(referencePath);
        }
        var outputPath = Path.Combine(directory.Path, qb ? "operation.q" : "operation.json");
        await File.WriteAllBytesAsync(outputPath, "previous output"u8.ToArray(), token);
        if (cached)
        {
            source.OnRead = () => throw new ObjectDisposedException("Original script catalog");
        }
        var request = new ScriptExportRequest(source, qb ? ScriptAssetKind.Qb : ScriptAssetKind.Trg,
            outputPath, RejectEmptyQbTokens: true, IncludeVerboseStatistics: true)
        {
            ParsedQb = cached ? parsedQb : null,
            ParsedTrg = cached ? parsedTrg : null
        };

        var result = await new ScriptExportOperation().ExecuteAsync(request, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(cached ? 0 : 1, source.ReadCount);
        Assert.Equal(entryName, source.EntryName);
        var actual = await File.ReadAllBytesAsync(outputPath, token);
        Assert.Equal(await File.ReadAllBytesAsync(referencePath, token), actual);
        Assert.False(actual.Length >= 3 && actual[0] == 0xEF && actual[1] == 0xBB && actual[2] == 0xBF);
        if (qb)
        {
            Assert.Equal(entryName, parsedQb!.FileName);
            Assert.Equal(new ScriptExportOutcome(true)
            {
                ScriptCount = 1, GlobalCount = 1, NameCount = 2, ResolvedNameCount = 2
            }, result);
            if (cached)
            {
                Assert.Contains("caf\u00E9 \u03BB", Encoding.UTF8.GetString(actual));
            }
        }
        else
        {
            Assert.Equal(entryName, parsedTrg!.FileName);
            Assert.Equal(new ScriptExportOutcome(true)
            {
                NodeCount = 1, VersionMajor = 2, VersionMinor = 1, NodeTypeSummary = "TERMINATOR:1"
            }, result);
        }
        AssertNoOwnedTemporaries(directory.Path);
    }

    /// <summary>Strict UTF-8 rejects the same invalid surrogate while staged generation preserves previous output and removes its temporary.</summary>
    [Fact]
    public async Task EncodingFailureMatchesOriginalWriterAndPreservesExistingOutput()
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var parsed = new QbFile
        {
            FileName = "invalid.qb",
            Tokens = [new QbToken { Type = QbTokenType.String, StringValue = "\uD800" }]
        };
        var referencePath = Path.Combine(directory.Path, "reference.q");
        var expected = Assert.Throws<EncoderFallbackException>(() =>
            File.WriteAllText(referencePath, QbDecompiler.Decompile(parsed)));
        var outputPath = Path.Combine(directory.Path, "operation.q");
        var previous = "preserve existing bytes"u8.ToArray();
        await File.WriteAllBytesAsync(outputPath, previous, token);
        var source = new ObservedSource("invalid.qb", [])
        {
            OnRead = () => throw new ObjectDisposedException("Original script catalog")
        };
        var request = new ScriptExportRequest(source, ScriptAssetKind.Qb, outputPath) { ParsedQb = parsed };

        var result = await new ScriptExportOperation().ExecuteAsync(request, token);

        Assert.False(result.Success);
        Assert.Equal(expected.Message, result.ErrorMessage);
        Assert.Equal(0, source.ReadCount);
        Assert.Equal(previous, await File.ReadAllBytesAsync(outputPath, token));
        AssertNoOwnedTemporaries(directory.Path);
    }

    /// <summary>An occupied final directory prevents publication without replacing its contents or leaving a staged file.</summary>
    [Fact]
    public async Task OccupiedFinalDirectoryKeepsSentinelAndRemovesOwnedTemporary()
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "occupied.q");
        Directory.CreateDirectory(destination);
        var sentinel = Path.Combine(destination, "sentinel.txt");
        var previous = "directory remains owned by caller"u8.ToArray();
        try
        {
            await File.WriteAllBytesAsync(sentinel, previous, token);
            var source = new ObservedSource("menu.qb", BuildQb());
            var result = await new ScriptExportOperation().ExecuteAsync(
                new ScriptExportRequest(source, ScriptAssetKind.Qb, destination), token);

            Assert.False(result.Success);
            Assert.NotEmpty(result.ErrorMessage!);
            Assert.Equal(1, source.ReadCount);
            Assert.True(Directory.Exists(destination));
            Assert.Equal(previous, await File.ReadAllBytesAsync(sentinel, token));
            AssertNoOwnedTemporaries(directory.Path);
        }
        finally
        {
            File.Delete(sentinel);
            Directory.Delete(destination, recursive: false);
        }
    }

    /// <summary>Windows publication honors an existing file's exclusive share lock without changing its bytes.</summary>
    [Fact]
    public async Task LockedExistingWindowsDestinationRetainsBytesAndRemovesOwnedTemporary()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows FileShare.None replacement semantics require Windows.");
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var outputPath = Path.Combine(directory.Path, "locked.q");
        var previous = "preserve locked file"u8.ToArray();
        await File.WriteAllBytesAsync(outputPath, previous, token);
        var source = new ObservedSource("menu.qb", BuildQb());
        using (var locked = new FileStream(outputPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = await new ScriptExportOperation().ExecuteAsync(
                new ScriptExportRequest(source, ScriptAssetKind.Qb, outputPath), token);
            Assert.False(result.Success);
            Assert.NotEmpty(result.ErrorMessage!);
            Assert.Equal(1, source.ReadCount);
            Assert.Equal((long)previous.Length, locked.Length);
            AssertNoOwnedTemporaries(directory.Path);
        }
        Assert.Equal(previous, await File.ReadAllBytesAsync(outputPath, token));
    }

    /// <summary>Pre-cancellation never reads or stages a source and leaves the previous destination intact with the caller token.</summary>
    [Fact]
    public async Task PreCanceledOperationPreservesOriginalTokenAndOutput()
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var outputPath = Path.Combine(directory.Path, "cancel.q");
        var previous = "preserve before start"u8.ToArray();
        await File.WriteAllBytesAsync(outputPath, previous, token);
        var source = new ObservedSource("menu.qb", BuildQb());
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        await canceled.CancelAsync();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ScriptExportOperation().ExecuteAsync(new ScriptExportRequest(source, ScriptAssetKind.Qb, outputPath), canceled.Token));
        Assert.Equal(canceled.Token, error.CancellationToken);
        Assert.Equal(0, source.ReadCount);
        Assert.Equal(previous, await File.ReadAllBytesAsync(outputPath, token));
        AssertNoOwnedTemporaries(directory.Path);
    }

    /// <summary>Cancellation during source access retains the job token even if that access also throws an ordinary failure.</summary>
    /// <param name="failRead">Whether source access additionally fails after requesting cancellation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceReadCancellationPreservesCallerTokenAndPreviousOutput(bool failRead)
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var outputPath = Path.Combine(directory.Path, "cancel.q");
        var previous = "preserve during source read"u8.ToArray();
        await File.WriteAllBytesAsync(outputPath, previous, token);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var source = new ObservedSource("menu.qb", BuildQb())
        {
            OnRead = () =>
            {
                canceled.Cancel(); // The original source API is synchronous.
                if (failRead)
                {
                    throw new IOException("Source read failed after requesting cancellation.");
                }
            }
        };
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ScriptExportOperation().ExecuteAsync(new ScriptExportRequest(source, ScriptAssetKind.Qb, outputPath), canceled.Token));
        Assert.Equal(canceled.Token, error.CancellationToken);
        Assert.Equal(1, source.ReadCount);
        Assert.Equal(previous, await File.ReadAllBytesAsync(outputPath, token));
        AssertNoOwnedTemporaries(directory.Path);
    }

    /// <summary>An independent source cancellation remains the original exception and token, rather than an item failure.</summary>
    [Fact]
    public async Task SourceCancellationExceptionPreservesIdentityTokenAndPreviousOutput()
    {
        using var directory = new VideoConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var outputPath = Path.Combine(directory.Path, "cancel.q");
        var previous = "preserve independent source cancellation"u8.ToArray();
        await File.WriteAllBytesAsync(outputPath, previous, token);
        using var sourceCancellation = new CancellationTokenSource();
        await sourceCancellation.CancelAsync();
        var original = new OperationCanceledException("Original source cancellation.", sourceCancellation.Token);
        var source = new ObservedSource("menu.qb", BuildQb()) { OnRead = () => throw original };
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ScriptExportOperation().ExecuteAsync(new ScriptExportRequest(source, ScriptAssetKind.Qb, outputPath), token));
        Assert.Same(original, error);
        Assert.Equal(sourceCancellation.Token, error.CancellationToken);
        Assert.Equal(1, source.ReadCount);
        Assert.Equal(previous, await File.ReadAllBytesAsync(outputPath, token));
        AssertNoOwnedTemporaries(directory.Path);
    }

    /// <summary>Checks only the exact test-owned directory for unretired Shared publication temporaries.</summary>
    /// <param name="directory">The small flat directory owned by the current test.</param>
    private static void AssertNoOwnedTemporaries(string directory)
        => Assert.Empty(Directory.EnumerateFiles(directory, ".multitool-export-*.tmp", SearchOption.TopDirectoryOnly));

    /// <summary>Constructs an independent minimal legacy QB with one named global and one named script.</summary>
    /// <returns>The exact small input bytes, without a production writer.</returns>
    private static byte[] BuildQb()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)QbTokenType.Name);
        writer.Write(1u);
        writer.Write((byte)QbTokenType.Equals);
        writer.Write((byte)QbTokenType.Integer);
        writer.Write(42);
        writer.Write((byte)QbTokenType.EndOfLine);
        writer.Write((byte)QbTokenType.KeywordScript);
        writer.Write((byte)QbTokenType.Name);
        writer.Write(2u);
        writer.Write((byte)QbTokenType.EndOfLine);
        writer.Write((byte)QbTokenType.KeywordEndScript);
        writer.Write((byte)QbTokenType.EndOfLine);
        writer.Write((byte)QbTokenType.ChecksumName);
        writer.Write(1u);
        writer.Write("answer\0"u8);
        writer.Write((byte)QbTokenType.ChecksumName);
        writer.Write(2u);
        writer.Write("main\0"u8);
        writer.Write((byte)QbTokenType.EndOfFile);
        return stream.ToArray();
    }

    /// <summary>Observes the existing byte-source fallback while allowing caller-authored read failure or cancellation.</summary>
    /// <param name="name">The original script basename retained through parsing.</param>
    /// <param name="bytes">The independent small input bytes.</param>
    private sealed class ObservedSource(string name, byte[] bytes) : AssetSource
    {
        /// <summary>Gets the number of original source accesses.</summary>
        internal int ReadCount { get; private set; }

        /// <summary>Gets or sets an optional synchronous source-access observer.</summary>
        internal Action? OnRead { get; set; }

        /// <summary>Gets the stable source display identity.</summary>
        public override string DisplayName => "synthetic.wad::scripts/" + name;

        /// <summary>Gets the original entry basename used by the parser.</summary>
        public override string EntryName => name;

        /// <summary>Returns the fixture bytes once the original synchronous observer succeeds.</summary>
        /// <returns>The unchanged small input bytes.</returns>
        public override byte[] ReadBytes()
        {
            ReadCount++;
            OnRead?.Invoke();
            return bytes;
        }

        /// <summary>Reports that script export has no companion requirement.</summary>
        /// <param name="nameWithExtension">The unused companion name.</param>
        /// <returns>False for this synthetic script source.</returns>
        public override bool CompanionExists(string nameWithExtension) => false;

        /// <summary>Rejects unexpected companion reads during the actual script operation.</summary>
        /// <param name="nameWithExtension">The unsupported companion name.</param>
        /// <returns>No result because companions are unsupported.</returns>
        public override byte[]? TryReadCompanion(string nameWithExtension) => throw new NotSupportedException();

        /// <summary>Rejects unexpected companion searches during the actual script operation.</summary>
        /// <param name="stem">The unsupported companion stem.</param>
        /// <param name="extensions">The unsupported extension order.</param>
        /// <param name="subdirs">The unsupported directory policy.</param>
        /// <returns>No result because companions are unsupported.</returns>
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => throw new NotSupportedException();
    }
}
