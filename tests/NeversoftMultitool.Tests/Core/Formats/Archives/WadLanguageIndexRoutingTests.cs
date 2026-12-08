using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

public sealed class WadLanguageIndexRoutingTests
{
    private static readonly string[] LanguageIndexes =
        ["streamsne.hed", "streamsnf.hed", "streamsng.hed", "streamsni.hed", "streamsns.hed"];

    [Fact]
    public void CompleteLanguageIndexes_ReachTheSharedBackendWithNativeExtensionlessDspNames()
    {
        using var fixture = new WadLanguageIndexTestDirectory();
        var encoded = WiiDspStreamingFixture.BuildTransitions(out _);
        var wad = new byte[4096];
        encoded.CopyTo(wad, 0);
        encoded.CopyTo(wad, 2048);
        var wadPath = fixture.Write("streamsn.wad", wad);
        var indexBytes = WadLanguageIndexFixture.BuildIndex(
            (@"\streams\ambiences\pigeons_cooing", 0, (uint)encoded.Length),
            (@"\streams\animals\growl", 1, (uint)encoded.Length));
        foreach (var indexName in LanguageIndexes)
        {
            fixture.Write(indexName, indexBytes);
        }

        Assert.False(File.Exists(WadArchive.GetHedPath(wadPath)));

        Assert.Equal(ArchiveAssetType.Wad, ArchiveTypeDetector.DetectAssetType(wadPath));
        Assert.Equal(FormatProbe.FormatSupport.Supported, FormatProbeArchive.Probe(wadPath).Support);
        var backend = ArchiveAssetBackend.TryOpen(wadPath);
        Assert.NotNull(backend);
        try
        {
            Assert.Equal(ArchiveAssetType.Wad, backend.Type);
            Assert.Equal(wadPath, backend.ArchivePath);
            Assert.Equal(["streams/ambiences/pigeons_cooing", "streams/animals/growl"],
                backend.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
            foreach (var entry in backend.Entries)
            {
                Assert.Equal("", Path.GetExtension(entry.Name));
                Assert.Equal(LanguageIndexes, entry.WadIndexNames.Order(StringComparer.Ordinal));
                var source = new ArchiveAssetSource(backend, entry);
                Assert.Null(source.FileSystemPath);
                Assert.Equal(Path.GetFileName(wadPath) + "::" + entry.FullName, source.DisplayName);
                var bytes = source.ReadBytes();
                Assert.Equal(encoded, bytes);
                Assert.NotNull(WiiDspAudio.Probe(bytes, cancellationToken: TestContext.Current.CancellationToken));
            }
        }
        finally
        {
            backend.FileSystem.Dispose();
        }

        Assert.Equal(wad, File.ReadAllBytes(wadPath));
        foreach (var indexName in LanguageIndexes)
        {
            Assert.Equal(indexBytes, File.ReadAllBytes(Path.Combine(fixture.Path, indexName)));
        }

        Assert.Equal(6, Directory.GetFiles(fixture.Path).Length);
        Assert.Empty(Directory.GetDirectories(fixture.Path));
    }

    [Fact]
    public void ConventionalHed_RemainsAcceptedByDetectorProbeAndBackend()
    {
        using var fixture = new WadLanguageIndexTestDirectory();
        var wadPath = fixture.CreateWad("legacy.wad");
        fixture.Write("legacy.HED", WadLanguageIndexFixture.BuildIndex(
            (@"\streams\first", 0, 16), (@"\streams\second", 1, 16)));

        Assert.Equal(ArchiveAssetType.Wad, ArchiveTypeDetector.DetectAssetType(wadPath));
        Assert.Equal(FormatProbe.FormatSupport.Supported, FormatProbeArchive.Probe(wadPath).Support);
        var backend = ArchiveAssetBackend.TryOpen(wadPath);
        Assert.NotNull(backend);
        try
        {
            Assert.Equal(2, backend.Entries.Count);
            Assert.Equal(new byte[16], backend.ReadEntryBytes(backend.Entries[1]));
        }
        finally
        {
            backend.FileSystem.Dispose();
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("unknown-suffix")]
    [InlineData("different-carrier")]
    public void UnrecognizedIndexOwnership_DoesNotAdvertiseAnOpenableWad(string variant)
    {
        using var fixture = new WadLanguageIndexTestDirectory();
        var wadPath = fixture.CreateWad(variant == "different-carrier" ? "other.wad" : "streamsn.wad");
        var indexBytes = WadLanguageIndexFixture.BuildIndex((@"\streams\first", 0, 16));
        if (variant == "unknown-suffix")
        {
            fixture.Write("streamsnx.hed", indexBytes);
        }

        if (variant == "different-carrier")
        {
            foreach (var indexName in LanguageIndexes)
            {
                fixture.Write(indexName, indexBytes);
            }
        }

        Assert.Null(ArchiveTypeDetector.DetectAssetType(wadPath));
        var probe = FormatProbeArchive.Probe(wadPath);
        Assert.Equal(FormatProbe.FormatSupport.Unsupported, probe.Support);
        Assert.NotEmpty(probe.UnsupportedReason!);
        Assert.Null(ArchiveAssetBackend.TryOpen(wadPath));
    }

    [Fact]
    public void DetectorAndProbe_ShareIndexAvailabilityInsteadOfGuessingOneHedPath()
    {
        var detector = Method(ReadSource("Core/Formats/Archives/ArchiveTypeDetector.cs"),
            "public static ArchiveAssetType? DetectAssetType(");
        Assert.Contains("\".wad\" => WadArchive.HasCompanionIndex(path) ? ArchiveAssetType.Wad : null", detector);
        Assert.DoesNotContain("WadArchive.GetHedPath", detector);
        var probe = Method(ReadSource("Core/FormatProbeArchive.cs"),
            "private static FormatProbe.FormatProbeResult ProbeWadArchive(");
        Assert.Contains("WadArchive.HasCompanionIndex(filePath)", probe);
        Assert.DoesNotContain("WadArchive.GetHedPath", probe);
    }

    [Fact]
    public void ExistingGuiAndCliRoutes_RetainDirectArchiveBrowsingAndExtractThenDirectoryAudio()
    {
        // Source contracts only: no WinUI, picker, MediaPlayer or CLI process
        // is executed by this test. Runtime backend routing is checked above.
        var tab = ReadSource("App/Tabs/AudioConverterTab.xaml.cs");
        Assert.Contains("\".wad\"", tab);
        // The picker now delegates to the shared Explore source, which routes back into this tab's
        // archive load. The archive behavior below moved with it rather than being dropped.
        var picker = Method(tab, "private async void SelectArchive_Click(");
        Assert.Contains("commands.RunAsync(", picker);
        Assert.Contains("status.PickFileAsync(ArchiveExtensions)", picker);
        Assert.Contains("new ExploreSourceRequest(path, true)", picker);
        Assert.Contains("LoadExploreArchiveAsync(string path, BrowserSnapshot? snapshot) => LoadSourceAsync(path, snapshot, true)", tab);
        var load = Method(tab, "private async Task LoadSourceAsync(");
        Assert.Contains("new ExploreSourceLifetime(snapshot)", load);
        Assert.Contains("RunAudioScanAsync(path, archive, source,", load);
        var scan = Method(tab, "private async Task RunAudioScanAsync(");
        Assert.Contains("ScanArchive(path, source, token)", scan);
        var archiveScan = Method(tab, "private static AudioScanResult ScanArchive(");
        Assert.Contains("sourceOwner.BorrowArchive(includeCut: false,", archiveScan);
        Assert.DoesNotContain("ArchiveAssetBackend.TryOpen", archiveScan);
        Assert.Contains("string.IsNullOrEmpty(Path.GetExtension(archiveEntry.Name))", archiveScan);
        // Extensionless archive entries stream through the DSP source probe (2cd4a62b) instead of a byte check.
        Assert.Contains("admittedDspMetadata = WiiDspAudio.ProbeSource(source, token);", archiveScan);
        Assert.Contains("EntryLeaf(entryPath)", archiveScan);
        Assert.Contains("$\"{current.DisplayPath}::{entryPath}\"", archiveScan);
        var borrowedArchive = Method(ReadSource("Core/Formats/Archives/ExploreSourceLifetime.cs"),
            "internal ArchiveAssetBackend? BorrowArchive(");
        Assert.Contains("BorrowArchive(includeCut: false, includeZip: false)", borrowedArchive);
        var borrowedFamilies = Method(ReadSource("Core/Formats/Archives/ExploreSourceLifetime.cs"),
            "internal ArchiveAssetBackend? BorrowArchive(bool includeCut, bool includeZip)");
        Assert.Contains("(Snapshot.Source as ExploreArchiveSource)?.BorrowBackend(includeCut, includeZip)", borrowedFamilies);
        Assert.Contains("RegisterRoot(backend.FileSystem)", borrowedFamilies);
        Assert.DoesNotContain("ArchiveAssetBackend.TryOpen", borrowedFamilies);
        var converter = Method(ReadSource("App/Tabs/AudioConverterTabOperations.cs"),
            "public static AudioConvertResult ConvertFile(");
        Assert.Contains("entry.AudioFormat is \"SMAF\" or \"MIDI\" or \"DSP\" or \"THAW XMA\"", converter);
        Assert.Contains("ConvertResolved(entry, outputDir, outputStem, midiOptions: midiOptions,", converter);
        var adapter = Method(ReadSource("App/Tabs/AudioConverterTabOperations.cs"),
            "private static AudioConvertResult ConvertResolved(");
        Assert.Contains("new AudioConversionRequest(entry.Source, entry.FileName, entry.AudioFormat,", adapter);
        Assert.Contains("AudioConversionOperations.Execute(request, cancellationToken)", adapter);
        var operation = Method(ReadSource("Core/Formats/Audio/AudioConversionOperation.cs"),
            "private static AudioConvertResult Convert(");
        Assert.Contains("WiiDspAudio.ConvertToWav(source, stem, output, cancellationToken)", operation);
        // RetainedWadCommandTests executes the WAD CLI and checks bytes, reporting, cancellation and release.
        // Its behavior coverage replaces assertions tied to the former inline dispatch implementation.
        var archiveOperation = Method(ReadSource("Core/Formats/Archives/ArchiveExtractionOperation.cs"),
            "internal static ArchiveExtractionResult Execute(");
        Assert.Contains("var input = request.InputPath;", archiveOperation);
        Assert.Contains("var output = request.OutputDirectory;", archiveOperation);
        Assert.Contains("case ArchiveExtractionFormat.Wad: WadArchive.ExtractFiles(input, output, progress, cancellationToken)",
            archiveOperation);
        // Discovery moved from Execute into ExecuteCore with the captured catalog (a8c316ac).
        var audioCli = Method(ReadSource("CLI/AudioCommand.cs"), "private static int ExecuteCore(");
        Assert.Contains("Directory.GetFiles(input)", audioCli);
        Assert.DoesNotContain("ArchiveAssetBackend.TryOpen", audioCli);
        Assert.DoesNotContain("SearchOption.AllDirectories", audioCli);
    }

    private static string Method(string source, string declaration)
    {
        var start = source.IndexOf(declaration, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing method: {declaration}");
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start, $"Missing method end: {declaration}");
        return source[start..end];
    }

    private static string ReadSource(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (!File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                continue;
            }

            return File.ReadAllText(Path.Combine(directory.FullName, "src", "NeversoftMultitool", relativePath))
                .Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        throw new DirectoryNotFoundException("Source checkout root was not found.");
    }
}
