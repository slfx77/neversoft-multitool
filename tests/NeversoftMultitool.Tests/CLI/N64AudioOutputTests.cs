using System.Collections;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.CLI;

public sealed class N64AudioOutputTests
{
    private static readonly byte[] Sentinel = [0x51, 0x52, 0x53, 0x54];
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void WriteRender_PublishesExactWavAndPreservesProtectedInput()
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: TestContext.Current.CancellationToken);
        var rendered = catalog.Render(catalog.GetEffect(0, Token).Id, Token);
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        var output = Path.Combine(scratch.Path, "result.wav");
        var reference = Path.Combine(scratch.Path, "reference.wav");
        File.WriteAllBytes(output, Sentinel);
        WavWriter.WritePcm16(reference, rendered.Rendered.SampleRateHz, rendered.Rendered.ChannelCount,
            rendered.Rendered.InterleavedPcm16, rendered.WavLoop);
        N64AudioOutput.WriteRender(rendered, output, [source], Token);
        Assert.Equal(File.ReadAllBytes(reference), File.ReadAllBytes(output));
        Assert.Equal("protected ROM input", File.ReadAllText(source));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void WriteRender_InvalidPcmPreservesExistingDestinationAndSource()
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: TestContext.Current.CancellationToken);
        var rendered = catalog.Render(catalog.GetEffect(0, Token).Id, Token);
        rendered = rendered with { Rendered = rendered.Rendered with { ChannelCount = 0 } };
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        var output = Path.Combine(scratch.Path, "result.wav");
        File.WriteAllBytes(output, Sentinel);
        Assert.ThrowsAny<ArgumentException>(() => N64AudioOutput.WriteRender(rendered, output, [source], Token));
        Assert.Equal(Sentinel, File.ReadAllBytes(output));
        Assert.Equal("protected ROM input", File.ReadAllText(source));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void WriteRender_CancellationDuringFinalSourceRecheckDoesNotPublishStagedWav()
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: TestContext.Current.CancellationToken);
        var rendered = catalog.Render(catalog.GetEffect(0, Token).Id, Token);
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        var output = Path.Combine(scratch.Path, "result.wav");
        File.WriteAllBytes(output, Sentinel);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var sourceReads = 0;
        var sources = new ObservedSourceList(source, () =>
        {
            if (++sourceReads != 2)
            {
                return;
            }

            var stage = Assert.Single(Directory.GetFiles(scratch.Path, ".result.wav.*.tmp"));
            Assert.True(File.ReadAllBytes(stage).AsSpan(0, 4).SequenceEqual("RIFF"u8));
            Assert.Equal(Sentinel, File.ReadAllBytes(output));
            cancellation.Cancel();
        });
        Assert.ThrowsAny<OperationCanceledException>(() =>
            N64AudioOutput.WriteRender(rendered, output, sources, cancellation.Token));
        Assert.Equal(2, sourceReads);
        Assert.Equal(Sentinel, File.ReadAllBytes(output));
        Assert.Equal("protected ROM input", File.ReadAllText(source));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void WriteRender_PreCancelledAndCanonicalSourceAliasDoNotMutateFiles()
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: TestContext.Current.CancellationToken);
        var rendered = catalog.Render(catalog.GetEffect(0, Token).Id, Token);
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        var output = Path.Combine(scratch.Path, "result.wav");
        File.WriteAllBytes(output, Sentinel);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            N64AudioOutput.WriteRender(rendered, output, [source], cancellation.Token));
        Assert.Equal(Sentinel, File.ReadAllBytes(output));
        Assert.Throws<InvalidDataException>(() => N64AudioOutput.WriteRender(rendered,
            Path.Combine(scratch.Path, ".", "source.z64"), [source], Token));
        Assert.Equal("protected ROM input", File.ReadAllText(source));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void ExportAll_SeparatesEffectsAndDuplicateBasenameCuesAndReportsEveryUnavailableRow()
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: TestContext.Current.CancellationToken);
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        using var session = CreateSession(source, catalog);
        var output = Path.Combine(scratch.Path, "export");
        var result = N64AudioOutput.ExportAll(session, output, [source], Token);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(4, result.SamplesWritten);
        Assert.Contains("reference", result.Notice!, StringComparison.OrdinalIgnoreCase);
        var entries = catalog.Enumerate(Token);
        foreach (var entry in entries)
        {
            var destination = N64AudioOutput.ResolveOutputPath(output, entry.OutputRelativePath);
            Assert.Equal(entry.IsPlayable, File.Exists(destination));
        }

        Assert.Equal(4, Directory.GetFiles(output, "*.wav", SearchOption.AllDirectories).Length);
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "catalog.json")));
        var root = document.RootElement;
        Assert.Equal("completed", root.GetProperty("completionState").GetString());
        AssertReportIdentity(root, catalog);
        Assert.Equal(4, root.GetProperty("samplesWritten").GetInt32());
        Assert.Equal(6, root.GetProperty("unavailableEntries").GetInt32());
        Assert.Equal(0, root.GetProperty("failures").GetArrayLength());
        var rows = root.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal(10, rows.Length);
        Assert.Equal(1, rows.Count(row => row.GetProperty("status").GetString() == "explicitNoPlay"));
        Assert.Equal(1, rows.Count(row => row.GetProperty("status").GetString() == "runtimeStateRequired"));
        Assert.Equal(1, rows.Count(row => row.GetProperty("status").GetString() == "outsidePinnedTable"));
        Assert.Equal(1, rows.Count(row => row.GetProperty("status").GetString() == "pitchLimitSilenced"));
        Assert.Equal(2, rows.Count(row => row.GetProperty("status").GetString() == "unsupportedPlayback"));
        Assert.Contains(rows, row => row.GetProperty("id").GetProperty("cueSource").ValueKind == JsonValueKind.String
                                     && row.GetProperty("id").GetProperty("cueSource").GetString() ==
                                     "sfx/a/common.sfx.n64");
        Assert.Contains(rows, row => row.GetProperty("id").GetProperty("cueSource").ValueKind == JsonValueKind.String
                                     && row.GetProperty("id").GetProperty("cueSource").GetString() ==
                                     "sfx/b/common.sfx.n64");
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void ExportAll_DecodeFailuresPreserveExistingWavsAndAreNotReportedAsSuccess()
    {
        var fixture = N64RomAudioCatalogTests.BuildSources();
        fixture.WaveData[0x19] = 0xD0;
        var catalog = fixture.Open(cancellationToken: TestContext.Current.CancellationToken);
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        using var session = CreateSession(source, catalog);
        var output = Path.Combine(scratch.Path, "export");
        var failedRows = catalog.Enumerate(Token).Where(entry => entry is { IsPlayable: true, EffectIndex: 0 }).ToArray();
        Assert.Equal(3, failedRows.Length);
        foreach (var entry in failedRows)
        {
            var destination = N64AudioOutput.ResolveOutputPath(output, entry.OutputRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllBytes(destination, Sentinel);
        }

        var result = N64AudioOutput.ExportAll(session, output, [source], Token);
        Assert.False(result.Success);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Contains("3", result.ErrorMessage!, StringComparison.Ordinal);
        foreach (var entry in failedRows)
        {
            Assert.Equal(Sentinel,
                File.ReadAllBytes(N64AudioOutput.ResolveOutputPath(output, entry.OutputRelativePath)));
        }

        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "catalog.json")));
        var root = document.RootElement;
        Assert.Equal("completedWithFailures", root.GetProperty("completionState").GetString());
        AssertReportIdentity(root, catalog);
        Assert.Equal(1, root.GetProperty("samplesWritten").GetInt32());
        Assert.Equal(6, root.GetProperty("unavailableEntries").GetInt32());
        var failures = root.GetProperty("failures").EnumerateArray().ToArray();
        Assert.Equal(3, failures.Length);
        Assert.All(failures, failure =>
        {
            Assert.Equal(catalog.Identity.RomSha256, failure.GetProperty("id").GetProperty("romSha256").GetString());
            Assert.False(string.IsNullOrWhiteSpace(failure.GetProperty("error").GetString()));
        });
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Theory]
    [InlineData("catalog.json")]
    [InlineData("effects/effect_0000.wav")]
    [InlineData("cues/bank_001/record_0000.wav")]
    public void ExportAll_SourceAliasAnywhereInOutputSetRejectsBeforeFirstPublication(string protectedRelativePath)
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: TestContext.Current.CancellationToken);
        using var scratch = new N64CatalogScratchDirectory();
        var output = Path.Combine(scratch.Path, "export");
        var protectedPath = N64AudioOutput.ResolveOutputPath(output, protectedRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(protectedPath)!);
        File.WriteAllBytes(protectedPath, Sentinel);
        using var session = CreateSession(protectedPath, catalog);
        Assert.Throws<InvalidDataException>(() => N64AudioOutput.ExportAll(session, output, [protectedPath], Token));
        Assert.Equal(Sentinel, File.ReadAllBytes(protectedPath));
        Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void ExportAll_CancellationDuringSourcePreflightPreservesExistingReportAndWritesNoWav()
    {
        var catalog = N64RomAudioCatalogTests.BuildSources().Open(cancellationToken: TestContext.Current.CancellationToken);
        using var scratch = new N64CatalogScratchDirectory();
        var source = WriteSource(scratch.Path);
        using var session = CreateSession(source, catalog);
        var output = Path.Combine(scratch.Path, "export");
        Directory.CreateDirectory(output);
        var report = Path.Combine(output, "catalog.json");
        File.WriteAllBytes(report, Sentinel);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var reads = 0;
        var sources = new ObservedSourceList(source, () =>
        {
            reads++;
            cancellation.Cancel();
        });
        Assert.ThrowsAny<OperationCanceledException>(() =>
            N64AudioOutput.ExportAll(session, output, sources, cancellation.Token));
        Assert.Equal(1, reads);
        Assert.Equal(Sentinel, File.ReadAllBytes(report));
        Assert.Empty(Directory.GetFiles(output, "*.wav", SearchOption.AllDirectories));
        AssertNoTemporaryFiles(scratch.Path);
    }

    [Fact]
    public void ExportAll_PreCancelledDoesNotLoadTheSourceOrCreateAnOutputDirectory()
    {
        using var scratch = new N64CatalogScratchDirectory();
        using var session = new N64RomAudioSession(new FileSystemAssetSource(Path.Combine(scratch.Path, "missing.z64")),
            (_, _) => throw new InvalidOperationException("Cancelled batch must not load the ROM."));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var output = Path.Combine(scratch.Path, "not-created");
        Assert.ThrowsAny<OperationCanceledException>(() =>
            N64AudioOutput.ExportAll(session, output, [], cancellation.Token));
        Assert.False(Directory.Exists(output));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("../outside.wav")]
    [InlineData("effects/../../outside.wav")]
    [InlineData("/rooted.wav")]
    [InlineData("effects\\outside.wav")]
    [InlineData("C:/outside.wav")]
    [InlineData("effects//file.wav")]
    [InlineData("effects/./file.wav")]
    [InlineData("effects/file.wav/")]
    public void ResolveOutputPath_RejectsTraversalRootedAndNoncanonicalPaths(string relativePath)
    {
        using var scratch = new N64CatalogScratchDirectory();
        Assert.Throws<InvalidDataException>(() => N64AudioOutput.ResolveOutputPath(scratch.Path, relativePath));
        Assert.Empty(Directory.GetFiles(scratch.Path, "*", SearchOption.AllDirectories));
    }

    private static void AssertReportIdentity(JsonElement root, N64RomAudioCatalog catalog)
    {
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.True(root.GetProperty("hasPinnedCueMap").GetBoolean());
        Assert.Equal(N64AudioOutput.FidelityNotice, root.GetProperty("scope").GetString());
        var identity = root.GetProperty("identity");
        Assert.Equal(catalog.Identity.RomSha256, identity.GetProperty("romSha256").GetString());
        Assert.Equal(catalog.Identity.RomLength, identity.GetProperty("romLength").GetInt32());
        Assert.Equal(catalog.Identity.PointerSource, identity.GetProperty("pointerSource").GetString());
        Assert.Equal(catalog.Identity.WaveSource, identity.GetProperty("waveSource").GetString());
        Assert.Equal(catalog.Identity.FxSource, identity.GetProperty("fxSource").GetString());
        var runtime = identity.GetProperty("runtimeProfile");
        Assert.Equal(catalog.Identity.RuntimeProfile.BootSha256, runtime.GetProperty("bootSha256").GetString());
        Assert.Equal(22047u, runtime.GetProperty("mixerProfile").GetProperty("aiFrequencyReturnHz").GetUInt32());
    }

    private static N64RomAudioSession CreateSession(string source, N64RomAudioCatalog catalog)
    {
        return new N64RomAudioSession(new FileSystemAssetSource(source), (_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return catalog;
        });
    }

    private static string WriteSource(string directory)
    {
        var source = Path.Combine(directory, "source.z64");
        File.WriteAllText(source, "protected ROM input");
        return source;
    }

    private static void AssertNoTemporaryFiles(string directory)
    {
        Assert.Empty(Directory.GetFiles(directory, ".*.tmp", SearchOption.AllDirectories));
    }

    private sealed class ObservedSourceList(string source, Action onRead) : IReadOnlyList<string?>
    {
        public int Count => 1;

        public string this[int index]
        {
            get
            {
                Assert.Equal(0, index);
                onRead();
                return source;
            }
        }

        public IEnumerator<string?> GetEnumerator()
        {
            yield return this[0];
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }
}