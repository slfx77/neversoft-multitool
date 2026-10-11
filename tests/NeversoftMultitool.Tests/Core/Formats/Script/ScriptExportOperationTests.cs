using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Trg;
using Slfx77.Multitool.Core.Operations;
using TrgCommand = NeversoftMultitool.CLI.TrgCommand;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Exercises script exports through the same portable operation used by GUI and CLI callers.</summary>
public sealed class ScriptExportOperationTests
{
    /// <summary>The registered item handler exports borrowed parsed sources without reopening their retired originals.</summary>
    /// <param name="qb">Whether the fixture is QB source rather than TRG JSON.</param>
    /// <returns>Completion after the exact existing serializer bytes and unchanged source-read count are verified.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Registry_ItemExportsBorrowedParsedSourceWithoutReopening(bool qb)
    {
        using var scratch = new ScratchDirectory();
        var source = new ObservedSource(qb ? "registered.qb" : "registered.trg", qb ? BuildQb() : BuildTrg());
        var request = new ScriptExportRequest(source, qb ? ScriptAssetKind.Qb : ScriptAssetKind.Trg,
            Path.Combine(scratch.Path, qb ? "registered.q" : "registered.json"))
        {
            ParsedQb = qb ? ScriptAssetParser.ParseQb(source, TestContext.Current.CancellationToken) : null,
            ParsedTrg = qb ? null : ScriptAssetParser.ParseTrg(source, TestContext.Current.CancellationToken)
        };
        var expected = qb ? QbDecompiler.Decompile(request.ParsedQb!) : request.ParsedTrg!.ToJson();
        source.OnRead = () => throw new ObjectDisposedException("retired original source");
        var registry = ApplicationOperations.Create();

        var outcome = await registry.ExecuteAsync<ScriptExportRequest, ScriptExportOutcome>(
            ScriptExportOperations.ExportId, request, TestContext.Current.CancellationToken);

        Assert.True(outcome.Success, outcome.ErrorMessage);
        Assert.Equal(1, source.ReadCount);
        Assert.Equal(Encoding.UTF8.GetBytes(expected),
            await File.ReadAllBytesAsync(request.OutputPath, TestContext.Current.CancellationToken));
    }

    /// <summary>The registered batch preserves failure continuation, observer order and unchanged QB/TRG serialization.</summary>
    /// <returns>Completion after failed prior output and both successful exports have been checked.</returns>
    [Fact]
    public async Task Registry_BatchContinuesAfterFailureAndPublishesBeforeOrderedCallbacks()
    {
        using var scratch = new ScratchDirectory();
        var previous = Path.Combine(scratch.Path, "broken.json");
        await File.WriteAllTextAsync(previous, "preserve prior output", TestContext.Current.CancellationToken);
        var qb = new ObservedSource("valid.qb", BuildQb());
        var trg = new ObservedSource("valid.trg", BuildTrg());
        ScriptExportRequest[] plans =
        [
            new(new ObservedSource("broken.trg", "NOPE"u8.ToArray()), ScriptAssetKind.Trg, previous),
            new(qb, ScriptAssetKind.Qb, Path.Combine(scratch.Path, "valid.q")),
            new(trg, ScriptAssetKind.Trg, Path.Combine(scratch.Path, "valid.json"))
        ];
        var observed = new List<SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome>>();
        var request = new SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>(plans, completed: item =>
        {
            observed.Add(item);
            if (item.Result.Success)
            {
                Assert.True(File.Exists(item.Input.OutputPath));
            }
        });
        var registry = ApplicationOperations.Create();

        var outcomes = await registry.ExecuteAsync<SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>,
            IReadOnlyList<SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome>>>(
            ScriptExportOperations.BatchId, request, TestContext.Current.CancellationToken);

        Assert.Equal(outcomes, observed);
        Assert.Equal([0, 1, 2], observed.Select(static item => item.Index).ToArray());
        Assert.Equal([false, true, true], outcomes.Select(static item => item.Result.Success).ToArray());
        Assert.Equal("preserve prior output", await File.ReadAllTextAsync(previous, TestContext.Current.CancellationToken));
        Assert.Equal(1, qb.ReadCount);
        Assert.Equal(1, trg.ReadCount);
        var expectedQb = QbDecompiler.Decompile(ScriptAssetParser.ParseQb(
            new ObservedSource("valid.qb", BuildQb()), TestContext.Current.CancellationToken));
        var expectedTrg = ScriptAssetParser.ParseTrg(new ObservedSource("valid.trg", BuildTrg()),
            TestContext.Current.CancellationToken).ToJson();
        Assert.Equal(Encoding.UTF8.GetBytes(expectedQb),
            await File.ReadAllBytesAsync(plans[1].OutputPath, TestContext.Current.CancellationToken));
        Assert.Equal(Encoding.UTF8.GetBytes(expectedTrg),
            await File.ReadAllBytesAsync(plans[2].OutputPath, TestContext.Current.CancellationToken));
    }

    /// <summary>Registered batch cancellation retains the original token and completed output without reading later inputs.</summary>
    /// <returns>Completion after cancellation, completed bytes and later-source exclusion are verified.</returns>
    [Fact]
    public async Task Registry_BatchCancellationPreservesTokenAndCompletedPublication()
    {
        using var scratch = new ScratchDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var first = new ObservedSource("first.qb", BuildQb());
        var later = new ObservedSource("later.trg", BuildTrg());
        ScriptExportRequest[] plans =
        [
            new(first, ScriptAssetKind.Qb, Path.Combine(scratch.Path, "first.q")),
            new(later, ScriptAssetKind.Trg, Path.Combine(scratch.Path, "later", "later.json"))
        ];
        byte[]? published = null;
        var callbacks = 0;
        var request = new SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>(plans, completed: item =>
        {
            Assert.True(item.Result.Success, item.Result.ErrorMessage);
            published = File.ReadAllBytes(item.Input.OutputPath);
            callbacks++;
            cancellation.Cancel();
        });
        var registry = ApplicationOperations.Create();

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            registry.ExecuteAsync<SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>,
                IReadOnlyList<SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome>>>(
                ScriptExportOperations.BatchId, request, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, callbacks);
        Assert.NotNull(published);
        Assert.NotEmpty(published);
        Assert.Equal(published, await File.ReadAllBytesAsync(plans[0].OutputPath, TestContext.Current.CancellationToken));
        Assert.Equal(1, first.ReadCount);
        Assert.Equal(0, later.ReadCount);
        Assert.False(Directory.Exists(Path.GetDirectoryName(plans[1].OutputPath)));
    }

    /// <summary>Filesystem requests retain basename metadata and produce the original path-based parsers' exact bytes.</summary>
    [Fact]
    public async Task Execute_FilesystemSourcesMatchPathBasedParsersAndWriters()
    {
        using var scratch = new ScratchDirectory();
        var inputDirectory = Path.Combine(scratch.Path, "nested [inputs]");
        Directory.CreateDirectory(inputDirectory);
        var qbPath = Path.Combine(inputDirectory, "[menu].qb.ps2");
        var trgPath = Path.Combine(inputDirectory, "[start].trg.n64");
        await File.WriteAllBytesAsync(qbPath, BuildQb(), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(trgPath, BuildTrg(), TestContext.Current.CancellationToken);
        var qb = QbFile.Parse(qbPath);
        var trg = TrgFile.Parse(trgPath);
        Assert.Equal("[menu].qb.ps2", qb.FileName);
        Assert.Equal("[start].trg.n64", trg.FileName);
        var originalQbPath = Path.Combine(scratch.Path, "original.q");
        var originalTrgPath = Path.Combine(scratch.Path, "original.json");
        await File.WriteAllTextAsync(originalQbPath, QbDecompiler.Decompile(qb), TestContext.Current.CancellationToken);
        trg.WriteJson(originalTrgPath);
        var operation = new ScriptExportOperation();
        var qbPlan = new ScriptExportRequest(new FileSystemAssetSource(qbPath), ScriptAssetKind.Qb,
            Path.Combine(scratch.Path, "operation.q"), RejectEmptyQbTokens: true);
        var trgPlan = new ScriptExportRequest(new FileSystemAssetSource(trgPath), ScriptAssetKind.Trg,
            Path.Combine(scratch.Path, "operation.json"));

        var qbResult = await operation.ExecuteAsync(qbPlan, TestContext.Current.CancellationToken);
        var trgResult = await operation.ExecuteAsync(trgPlan, TestContext.Current.CancellationToken);

        Assert.True(qbResult.Success, qbResult.ErrorMessage);
        Assert.True(trgResult.Success, trgResult.ErrorMessage);
        Assert.Equal(await File.ReadAllBytesAsync(originalQbPath, TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(qbPlan.OutputPath, TestContext.Current.CancellationToken));
        Assert.Equal(await File.ReadAllBytesAsync(originalTrgPath, TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(trgPlan.OutputPath, TestContext.Current.CancellationToken));
    }

    /// <summary>Parse, source-read and destination failures remain local while later QB and TRG exports succeed.</summary>
    [Fact]
    public async Task Batch_FailuresContinueAndSuccessfulBytesMatchExistingWriters()
    {
        using var scratch = new ScratchDirectory();
        var qbSource = new ObservedSource("menu.qb.ps2", BuildQb());
        var trgSource = new ObservedSource("start.trg.n64", BuildTrg());
        var occupied = Path.Combine(scratch.Path, "occupied");
        await File.WriteAllTextAsync(occupied, "preserve", TestContext.Current.CancellationToken);
        ScriptExportRequest[] plans =
        [
            new(new ObservedSource("broken.trg", "NOPE"u8.ToArray()), ScriptAssetKind.Trg,
                Path.Combine(scratch.Path, "bad-parse", "broken.json")),
            new(new FileSystemAssetSource(Path.Combine(scratch.Path, "missing.qb")), ScriptAssetKind.Qb,
                Path.Combine(scratch.Path, "bad-read", "missing.q")),
            new(qbSource, ScriptAssetKind.Qb, Path.Combine(occupied, "blocked.q")),
            new(qbSource, ScriptAssetKind.Qb, Path.Combine(scratch.Path, "good", "menu.q"),
                RejectEmptyQbTokens: true, IncludeVerboseStatistics: true),
            new(trgSource, ScriptAssetKind.Trg, Path.Combine(scratch.Path, "good", "start.json"),
                IncludeVerboseStatistics: true)
        ];
        var observed = new List<SequentialOperationItemResult<ScriptExportRequest, ScriptExportOutcome>>();
        var batch = new SequentialOperation<ScriptExportRequest, ScriptExportOutcome>(new ScriptExportOperation());

        var results = await batch.ExecuteAsync(
            new SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>(plans, completed: observed.Add),
            TestContext.Current.CancellationToken);

        Assert.Equal(5, results.Count);
        Assert.Equal(results, observed);
        Assert.All(results.Take(3), item =>
        {
            Assert.False(item.Result.Success);
            Assert.NotEmpty(item.Result.ErrorMessage!);
            Assert.False(File.Exists(item.Input.OutputPath));
        });
        Assert.False(Directory.Exists(Path.Combine(scratch.Path, "bad-parse")));
        Assert.False(Directory.Exists(Path.Combine(scratch.Path, "bad-read")));
        Assert.Equal("preserve", await File.ReadAllTextAsync(occupied, TestContext.Current.CancellationToken));
        Assert.True(results[3].Result.Success, results[3].Result.ErrorMessage);
        Assert.Equal(1, results[3].Result.ScriptCount);
        Assert.Equal(1, results[3].Result.GlobalCount);
        Assert.Equal(2, results[3].Result.NameCount);
        Assert.Equal(2, results[3].Result.ResolvedNameCount);
        Assert.True(results[4].Result.Success, results[4].Result.ErrorMessage);
        Assert.Equal(1, results[4].Result.NodeCount);
        Assert.Equal((2, 1), (results[4].Result.VersionMajor, results[4].Result.VersionMinor));
        Assert.Equal("TERMINATOR:1", results[4].Result.NodeTypeSummary);
        Assert.Equal(2, qbSource.ReadCount);
        Assert.Equal(1, trgSource.ReadCount);
        Assert.Equal(Encoding.UTF8.GetBytes(QbDecompiler.Decompile(ScriptAssetParser.ParseQb(qbSource, TestContext.Current.CancellationToken))),
            await File.ReadAllBytesAsync(plans[3].OutputPath, TestContext.Current.CancellationToken));
        var originalJson = Path.Combine(scratch.Path, "original.json");
        ScriptAssetParser.ParseTrg(trgSource, TestContext.Current.CancellationToken).WriteJson(originalJson);
        Assert.Equal(await File.ReadAllBytesAsync(originalJson, TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(plans[4].OutputPath, TestContext.Current.CancellationToken));
    }

    /// <summary>Captured parsed files are borrowed without rereading their original, potentially retired source.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Execute_CapturedParseDoesNotReadSource(bool qb)
    {
        using var scratch = new ScratchDirectory();
        var source = new ObservedSource(qb ? "cached.qb" : "cached.trg", qb ? BuildQb() : BuildTrg());
        var request = new ScriptExportRequest(source, qb ? ScriptAssetKind.Qb : ScriptAssetKind.Trg,
            Path.Combine(scratch.Path, qb ? "cached.q" : "cached.json"))
        {
            ParsedQb = qb ? ScriptAssetParser.ParseQb(source, TestContext.Current.CancellationToken) : null,
            ParsedTrg = qb ? null : ScriptAssetParser.ParseTrg(source, TestContext.Current.CancellationToken)
        };
        source.OnRead = () => throw new ObjectDisposedException("original catalog");

        var result = await new ScriptExportOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, source.ReadCount);
        Assert.NotEmpty(await File.ReadAllTextAsync(request.OutputPath, TestContext.Current.CancellationToken));
        Assert.Equal(0, result.NameCount);
        Assert.Empty(result.NodeTypeSummary);
    }

    /// <summary>The GUI's historical empty parse acceptance and CLI's explicit rejection are independent policies.</summary>
    [Fact]
    public async Task Execute_EmptyQbPolicyPreservesGuiAndCliBehavior()
    {
        using var scratch = new ScratchDirectory();
        var source = new ObservedSource("empty.qb", []);
        var allowed = new ScriptExportRequest(source, ScriptAssetKind.Qb, Path.Combine(scratch.Path, "allowed.q"));
        var rejected = allowed with { OutputPath = Path.Combine(scratch.Path, "rejected.q"), RejectEmptyQbTokens = true };
        var operation = new ScriptExportOperation();

        var allowedResult = await operation.ExecuteAsync(allowed, TestContext.Current.CancellationToken);
        var rejectedResult = await operation.ExecuteAsync(rejected, TestContext.Current.CancellationToken);

        Assert.True(allowedResult.Success, allowedResult.ErrorMessage);
        Assert.Empty(await File.ReadAllBytesAsync(allowed.OutputPath, TestContext.Current.CancellationToken));
        Assert.False(rejectedResult.Success);
        Assert.Equal("QB contains no recognized tokens.", rejectedResult.ErrorMessage);
        Assert.False(File.Exists(rejected.OutputPath));
    }

    /// <summary>Cancellation before parsing never opens a source or creates an output directory.</summary>
    [Fact]
    public async Task Execute_PreCancelledDoesNotReadOrWrite()
    {
        using var scratch = new ScratchDirectory();
        var source = new ObservedSource("cancel.qb", BuildQb());
        var request = new ScriptExportRequest(source, ScriptAssetKind.Qb,
            Path.Combine(scratch.Path, "cancelled", "cancel.q"));
        var token = new CancellationToken(true);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ScriptExportOperation().ExecuteAsync(request, token));

        Assert.Equal(token, error.CancellationToken);
        Assert.Equal(0, source.ReadCount);
        Assert.False(Directory.Exists(Path.GetDirectoryName(request.OutputPath)));
    }

    /// <summary>Cancellation during source access wins over an ordinary source failure and prevents output.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Execute_CancelledDuringReadPropagates(bool failRead)
    {
        using var scratch = new ScratchDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var source = new ObservedSource("cancel.qb", BuildQb())
        {
            OnRead = () =>
            {
                cancellation.Cancel();
                if (failRead)
                {
                    throw new IOException("Read failed after cancellation.");
                }
            }
        };
        var request = new ScriptExportRequest(source, ScriptAssetKind.Qb,
            Path.Combine(scratch.Path, "cancelled", "cancel.q"));

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ScriptExportOperation().ExecuteAsync(request, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, source.ReadCount);
        Assert.False(Directory.Exists(Path.GetDirectoryName(request.OutputPath)));
    }

    /// <summary>A cancellation exception from the source is never converted into a recoverable item failure.</summary>
    [Fact]
    public async Task Execute_SourceCancellationExceptionPropagates()
    {
        using var scratch = new ScratchDirectory();
        var source = new ObservedSource("cancel.trg", BuildTrg())
        {
            OnRead = () => throw new OperationCanceledException("Source cancelled.")
        };
        var request = new ScriptExportRequest(source, ScriptAssetKind.Trg, Path.Combine(scratch.Path, "cancel.json"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ScriptExportOperation().ExecuteAsync(request, TestContext.Current.CancellationToken));

        Assert.False(File.Exists(request.OutputPath));
    }

    /// <summary>The common export action passes its own cancellation into forward TRG staging before publishing output.</summary>
    [Fact]
    public async Task Execute_ForwardTrgStagingCancellationPreservesDestination()
    {
        using var scratch = new ScratchDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = new byte[200_003];
        ScriptSourceScannerFixture.BuildTerminatorTrg().CopyTo(bytes, 0);
        using var stream = new ScriptParserObservedStream(bytes, seekable: false);
        stream.AfterRead = cancellation.Cancel;
        var source = new ScriptParserStreamSource(stream);
        var output = Path.Combine(scratch.Path, "existing.json");
        await File.WriteAllTextAsync(output, "preserve original", TestContext.Current.CancellationToken);
        var request = new ScriptExportRequest(source, ScriptAssetKind.Trg, output);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ScriptExportOperation().ExecuteAsync(request, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, stream.ReadCalls);
        Assert.Equal(64 * 1024, stream.Consumed);
        Assert.True(stream.IsDisposed);
        Assert.Equal("preserve original", await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
    }

    /// <summary>Cancellation after completion retains the written script and prevents any access to the next source.</summary>
    [Fact]
    public async Task Batch_CancellationAfterCompletionRetainsOutputAndSkipsLaterSource()
    {
        using var scratch = new ScratchDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var first = new ObservedSource("first.qb", BuildQb());
        var later = new ObservedSource("later.trg", BuildTrg());
        ScriptExportRequest[] plans =
        [
            new(first, ScriptAssetKind.Qb, Path.Combine(scratch.Path, "first.q")),
            new(later, ScriptAssetKind.Trg, Path.Combine(scratch.Path, "later", "later.json"))
        ];
        byte[]? completedBytes = null;
        var request = new SequentialOperationRequest<ScriptExportRequest, ScriptExportOutcome>(plans,
            completed: item =>
            {
                Assert.True(item.Result.Success, item.Result.ErrorMessage);
                completedBytes = File.ReadAllBytes(item.Input.OutputPath);
                cancellation.Cancel();
            });
        var operation = new SequentialOperation<ScriptExportRequest, ScriptExportOutcome>(new ScriptExportOperation());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.ExecuteAsync(request, cancellation.Token));

        Assert.NotNull(completedBytes);
        Assert.NotEmpty(completedBytes);
        Assert.Equal(completedBytes,
            await File.ReadAllBytesAsync(plans[0].OutputPath, TestContext.Current.CancellationToken));
        Assert.Equal(1, first.ReadCount);
        Assert.Equal(0, later.ReadCount);
        Assert.False(Directory.Exists(Path.GetDirectoryName(plans[1].OutputPath)));
    }

    /// <summary>Archive materialization retains each occurrence after catalog disposal, with byte-identical CLI output.</summary>
    [Fact]
    public async Task Execute_MaterializedArchiveSourcesSurviveCatalogDisposalAndMatchCli()
    {
        using var scratch = new ScratchDirectory();
        var archivePath = Path.Combine(scratch.Path, "scripts.zip");
        (string Name, byte[] Bytes)[] inputs = [("menu.qb.ps2", BuildQb()), ("start.trg.n64", BuildTrg())];
        await using (var archive = await ZipFile.OpenAsync(archivePath, ZipArchiveMode.Create,
                         TestContext.Current.CancellationToken))
        {
            foreach (var input in inputs)
            {
                await using var stream = await archive.CreateEntry("scripts/" + input.Name)
                    .OpenAsync(TestContext.Current.CancellationToken);
                await stream.WriteAsync(input.Bytes, TestContext.Current.CancellationToken);
            }
        }

        ScriptExportRequest[] plans;
        using (var catalog = ScriptArchiveCatalog.Open(archivePath, TestContext.Current.CancellationToken))
        {
            plans = catalog.Candidates.Select(candidate => new ScriptExportRequest(
                    ScriptAssetParser.Materialize(candidate.Source), candidate.Kind,
                    Path.Combine(scratch.Path, "archive", Path.ChangeExtension(candidate.Source.EntryName,
                        candidate.Kind == ScriptAssetKind.Qb ? ".q" : ".json"))))
                .ToArray();
        }

        File.Delete(archivePath);
        Assert.Equal(2, plans.Length);
        foreach (var plan in plans)
        {
            var result = await new ScriptExportOperation().ExecuteAsync(plan, TestContext.Current.CancellationToken);
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Null(plan.Source.FileSystemPath);
            var input = Assert.Single(inputs, candidate => candidate.Name == plan.Source.EntryName);
            var loosePath = Path.Combine(scratch.Path, input.Name);
            await File.WriteAllBytesAsync(loosePath, input.Bytes, TestContext.Current.CancellationToken);
            var cliOutput = Path.Combine(scratch.Path, "cli");
            Assert.Equal(0, plan.Kind == ScriptAssetKind.Qb
                ? QbCommand.Execute(loosePath, cliOutput, true, TestContext.Current.CancellationToken)
                : TrgCommand.Execute(loosePath, cliOutput, true, TestContext.Current.CancellationToken));
            Assert.Equal(await File.ReadAllBytesAsync(plan.OutputPath, TestContext.Current.CancellationToken),
                await File.ReadAllBytesAsync(Path.Combine(cliOutput, Path.GetFileName(plan.OutputPath)),
                    TestContext.Current.CancellationToken));
        }
    }

    /// <summary>Builds a legacy QB containing one integer global, one empty script and two file-local name mappings.</summary>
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

    /// <summary>Builds a little-endian version 2.1 TRG with one terminator node and an exact offset table.</summary>
    private static byte[] BuildTrg()
    {
        var bytes = new byte[18];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x4752545F);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 0x00010002);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(16), 255);
        return bytes;
    }

    /// <summary>Provides archive-style bytes while observing reads and injecting deterministic failure or cancellation.</summary>
    /// <param name="name">The entry basename retained by both parsers.</param>
    /// <param name="bytes">The synthetic payload returned after any read callback succeeds.</param>
    private sealed class ObservedSource(string name, byte[] bytes) : AssetSource
    {
        /// <summary>Counts attempted source reads, including reads interrupted by the callback.</summary>
        public int ReadCount { get; private set; }

        /// <summary>Runs immediately before returning bytes so tests can cancel or throw during source access.</summary>
        public Action? OnRead { get; set; }

        /// <summary>An archive-qualified identity deliberately distinct from the parser's basename metadata.</summary>
        public override string DisplayName => "synthetic.zip::" + name;

        /// <summary>The unchanged script basename supplied to the parser.</summary>
        public override string EntryName => name;

        /// <summary>Records access, invokes the optional failure/cancellation hook, and returns the synthetic payload.</summary>
        public override byte[] ReadBytes()
        {
            ReadCount++;
            OnRead?.Invoke();
            return bytes;
        }

        /// <summary>Rejects companion probes because script exports must be self-contained.</summary>
        public override bool CompanionExists(string nameWithExtension) => throw new NotSupportedException();

        /// <summary>Rejects exact-name companion reads that script export must not request.</summary>
        public override byte[]? TryReadCompanion(string nameWithExtension) => throw new NotSupportedException();

        /// <summary>Rejects companion searches that script export must not request.</summary>
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) => throw new NotSupportedException();
    }

    /// <summary>Owns one isolated repository TestOutput directory with guarded cleanup.</summary>
    private sealed class ScratchDirectory : IDisposable
    {
        private const string Prefix = "script-operation-tests-";
        private readonly string _outputRoot;

        /// <summary>Locates the repository from the test binary and creates this test's unique output directory.</summary>
        public ScratchDirectory()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            {
                if (!Directory.Exists(System.IO.Path.Combine(directory.FullName, "src", "NeversoftMultitool")) ||
                    !Directory.Exists(System.IO.Path.Combine(directory.FullName, "tests", "NeversoftMultitool.Tests")))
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

        /// <summary>The uniquely named directory owned by this test instance.</summary>
        public string Path { get; }

        /// <summary>Deletes only this instance's output after validating its expected parent and name prefix.</summary>
        public void Dispose() => TestDirectoryCleanup.Delete(Path, _outputRoot, Prefix);
    }
}
