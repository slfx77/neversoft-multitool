// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Settings;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Exercises inspection presentation without translating source identities or exported payloads.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class InspectionCommandLocalizationTests
{
    /// <summary>Each command retains its construction catalog, including literal brackets and braces in input paths.</summary>
    [Theory]
    [InlineData("n64-decode")]
    [InlineData("n64-fx")]
    [InlineData("n64-inspect")]
    [InlineData("n64-runtime")]
    [InlineData("n64-sfx")]
    [InlineData("qb-cross-ref")]
    [InlineData("qb-import")]
    [InlineData("gsdump")]
    [InlineData("psx-dump")]
    [InlineData("psx-survey")]
    [InlineData("psx-trace")]
    [InlineData("psx-mesh")]
    public void MissingInputUsesCapturedCatalog(string kind)
    {
        using var temp = new TempDirectory();
        var missing = Path.Combine(temp.Path, "[missing]{0}");
        var output = Path.Combine(temp.Path, "[output]{1}");
        Command command;
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true)))
        {
            command = Create(kind);
        }
        var english = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
        using var current = CliHelp.Use(english);
        string[] arguments = kind switch
        {
            "n64-decode" or "n64-fx" or "n64-inspect" or "n64-runtime" or "n64-sfx" or "gsdump" or "psx-survey"
                => [missing, "-o", output],
            "psx-mesh" => [missing, "--json", output],
            "qb-cross-ref" => [missing, temp.Path],
            _ => [missing]
        };
        var exitCode = -1;
        var text = CliConsoleCapture.Run(() => exitCode = Invoke(command, arguments));
        Assert.Equal(1, exitCode);
        Assert.Contains(missing, text, StringComparison.Ordinal);
        Assert.Contains("~~~", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Inspection.", text, StringComparison.Ordinal);
        Assert.Same(english, CliHelp.Catalog);
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Path));
    }

    /// <summary>Authored selection and range guidance remains ahead of decoding and never creates a destination.</summary>
    [Theory]
    [InlineData("pair", "--cue-bank and --cue-index must be supplied together")]
    [InlineData("selection", "select exactly one of --index")]
    [InlineData("wave", "--wave is not accepted with --effect")]
    [InlineData("rate", "--sample-rate is not accepted with --effect")]
    [InlineData("required", "--index requires --sample-rate")]
    [InlineData("range", "WAV playback rate 0 Hz is outside the CLI policy range")]
    public void N64SelectionGuidancePreservesValidationOrder(string scenario, string expected)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "[invalid]{0}.ptr");
        var output = Path.Combine(temp.Path, "nested", "out.wav");
        byte[] original = [0x42];
        File.WriteAllBytes(input, original);
        using var current = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        var exitCode = -1;
        var text = CliConsoleCapture.Run(() => exitCode = N64AudioDecodeCommand.ExecuteSelectionWithCue(
            input,
            scenario == "wave" ? "[not-read].wbk" : null,
            scenario is "required" or "range" ? 0 : null,
            scenario is "wave" or "rate" ? 0 : null,
            scenario == "pair" ? "[not-read].bnk" : null,
            null,
            scenario == "range" ? 0 : scenario == "rate" ? 32000 : null,
            output,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, exitCode);
        Assert.Contains(expected, text, StringComparison.Ordinal);
        Assert.Contains("~~~", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Inspection.", text, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllBytes(input));
        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
    }

    /// <summary>Inspection JSON and stored-wave WAV bytes are identical while status uses the directly supplied catalog.</summary>
    [Theory]
    [InlineData("en-US")]
    [InlineData("fr-FR")]
    public void N64PresentationPreservesManifestAndWave(string cultureName)
    {
        using var temp = new TempDirectory();
        var (pointer, wave) = N64SoundToolsBankTests.BuildPair(6, 1);
        var pointerPath = Path.Combine(temp.Path, "[bank]{0}.ptr.n64");
        var wavePath = Path.Combine(temp.Path, "[waves]{1}.wbk");
        File.WriteAllBytes(pointerPath, pointer);
        File.WriteAllBytes(wavePath, wave);
        var originalCulture = CultureInfo.CurrentCulture;
        byte[]? englishJson = null;
        byte[]? englishWav = null;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            foreach (var pseudo in new[] { false, true })
            {
                using var current = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudo));
                var jsonPath = Path.Combine(temp.Path, pseudo ? "[pseudo]{0}.json" : "[english]{0}.json");
                var wavPath = Path.ChangeExtension(jsonPath, ".wav");
                var exitCode = -1;
                var inspectText = CliConsoleCapture.Run(() => exitCode = N64AudioInspectCommand.Execute(
                    pointerPath, wavePath, jsonPath, TestContext.Current.CancellationToken));
                Assert.Equal(0, exitCode);
                Assert.Contains("Wrote 3 Sound Tools wave descriptors (2 loops)", inspectText, StringComparison.Ordinal);
                Assert.Contains(jsonPath, inspectText, StringComparison.Ordinal);
                Assert.Equal(pseudo, inspectText.Contains("~~~", StringComparison.Ordinal));
                var jsonBytes = File.ReadAllBytes(jsonPath);
                using var json = JsonDocument.Parse(jsonBytes);
                Assert.Equal(JsonValueKind.Object, json.RootElement.ValueKind);
                Assert.DoesNotContain("~~~", json.RootElement.GetRawText(), StringComparison.Ordinal);

                var decodeText = CliConsoleCapture.Run(() => exitCode = N64AudioDecodeCommand.Execute(
                    pointerPath, wavePath, 0, 32000, wavPath, TestContext.Current.CancellationToken));
                Assert.Equal(0, exitCode);
                Assert.Contains("32 mono PCM16 samples", decodeText, StringComparison.Ordinal);
                Assert.Contains("32000 Hz", decodeText, StringComparison.Ordinal);
                Assert.Contains(wavPath, decodeText, StringComparison.Ordinal);
                Assert.Equal(pseudo, decodeText.Contains("~~~", StringComparison.Ordinal));
                var wavBytes = File.ReadAllBytes(wavPath);
                Assert.Equal("RIFF"u8.ToArray(), wavBytes[..4]);
                Assert.Equal(32000u, BinaryPrimitives.ReadUInt32LittleEndian(wavBytes.AsSpan(24, 4)));
                Assert.Equal(108, wavBytes.Length);
                if (pseudo)
                {
                    Assert.Equal(englishJson, jsonBytes);
                    Assert.Equal(englishWav, wavBytes);
                }
                else
                {
                    englishJson = jsonBytes;
                    englishWav = wavBytes;
                }
                Assert.Equal(pointer, File.ReadAllBytes(pointerPath));
                Assert.Equal(wave, File.ReadAllBytes(wavePath));
            }
        }
        finally { CultureInfo.CurrentCulture = originalCulture; }
    }

    /// <summary>Plain decoder errors stay intact inside the localized error caption.</summary>
    [Fact]
    public void MalformedInputKeepsParserDiagnostic()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "[bad]{0}.ptr");
        var wave = Path.Combine(temp.Path, "[bad]{1}.wbk");
        var output = Path.Combine(temp.Path, "nested", "out.json");
        File.WriteAllBytes(input, [0x42]);
        File.WriteAllBytes(wave, [0x43]);
        string? originalMessage = null;
        foreach (var pseudo in new[] { false, true })
        {
            using var current = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudo));
            var exitCode = -1;
            var text = CliConsoleCapture.Run(() => exitCode = N64AudioInspectCommand.Execute(
                input, wave, output, TestContext.Current.CancellationToken));
            Assert.Equal(1, exitCode);
            Assert.DoesNotContain("CLI.Inspection.", text, StringComparison.Ordinal);
            if (pseudo)
            {
                Assert.Contains(originalMessage!, text, StringComparison.Ordinal);
                Assert.Contains("~~~", text, StringComparison.Ordinal);
            }
            else
            {
                Assert.StartsWith("Error: ", text, StringComparison.Ordinal);
                originalMessage = text["Error: ".Length..].TrimEnd();
                Assert.NotEmpty(originalMessage);
            }
            Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
        }
    }

    /// <summary>Cancellation still precedes missing-input diagnostics and creates no output directory.</summary>
    [Fact]
    public void PreCancelledDirectCommandsRemainSilent()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "[missing]{0}");
        var output = Path.Combine(temp.Path, "nested", "out.json");
        using var current = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        var text = CliConsoleCapture.Run(() =>
        {
            Assert.Throws<OperationCanceledException>(() => N64AudioInspectCommand.Execute(input, null, output, cancellation.Token));
            Assert.Throws<OperationCanceledException>(() => N64AudioDecodeCommand.Execute(input, null, 0, 32000, output, cancellation.Token));
            Assert.Throws<OperationCanceledException>(() => PsxMeshDumpCommand.Execute(input, output, cancellation.Token));
            Assert.Throws<OperationCanceledException>(() => QbKeyCrossRefCommand.Execute(input, input, output, false, false,
                null, null, cancellation.Token));
        });
        Assert.Empty(text);
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Path));
    }

    /// <summary>Empty inspections preserve their successful exit and invariant report header.</summary>
    [Fact]
    public void EmptySurveyAndGsDumpKeepOutputContracts()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "[empty]{0}");
        Directory.CreateDirectory(input);
        using var current = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        var output = Path.Combine(temp.Path, "[report]{1}.csv");
        var exitCode = -1;
        var survey = CliConsoleCapture.Run(() => exitCode = Invoke(PsxAnimSurveyCommand.Create(), [input, "-o", output]));
        Assert.Equal(0, exitCode);
        Assert.Contains("Scanning 0 PSX file(s)", survey, StringComparison.Ordinal);
        Assert.Contains("Wrote CSV: " + output, survey, StringComparison.Ordinal);
        Assert.Contains("~~~", survey, StringComparison.Ordinal);
        Assert.Equal("build,relpath,version,mesh_revision,has_hierarchy,bones,meshes,file_size,post_mesh_size,layout,anim_revision,num_streams_declared,entries_recovered,runtime_revision,error",
            Assert.Single(File.ReadAllLines(output)));
        var gsOutput = Path.Combine(temp.Path, "not-created");
        var gs = CliConsoleCapture.Run(() => exitCode = Invoke(GsDumpCommand.Create(), [input, "-o", gsOutput]));
        Assert.Equal(0, exitCode);
        Assert.Contains("No raw .gs dump files found.", gs, StringComparison.Ordinal);
        Assert.Contains("~~~", gs, StringComparison.Ordinal);
        Assert.False(Directory.Exists(gsOutput));
        Assert.Empty(Directory.EnumerateFileSystemEntries(input));
    }

    /// <summary>Cross-reference completion keeps the caller's numeric culture and does not create files for empty inputs.</summary>
    [Theory]
    [InlineData("en-US")]
    [InlineData("fr-FR")]
    public void CrossReferenceSummaryPreservesNumericCulture(string cultureName)
    {
        using var temp = new TempDirectory();
        using var current = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            var exitCode = -1;
            var text = CliConsoleCapture.Run(() => exitCode = QbKeyCrossRefCommand.Execute(temp.Path, temp.Path, null,
                false, false, null, null, TestContext.Current.CancellationToken));
            Assert.Equal(0, exitCode);
            Assert.Contains("Total matches: 0, Unique mappings: 0, New discoveries: 0", text, StringComparison.Ordinal);
            Assert.Matches(@"in \d+" + Regex.Escape(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator) + @"\d{2}s", text);
            Assert.Contains("~~~", text, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Path));
        }
        finally { CultureInfo.CurrentCulture = originalCulture; }
    }

    /// <summary>The directly callable decoder helper uses the current catalog without changing its failure result.</summary>
    [Fact]
    public void RankingWithoutAnimationTableUsesCurrentCatalog()
    {
        using var current = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        var exitCode = -1;
        var text = CliConsoleCapture.Run(() => exitCode = PsxAnimDumpDecoder.DumpRankedBoneMotion(null, 0, 0, 1));
        Assert.Equal(1, exitCode);
        Assert.Contains("No recognizable animation table to rank.", text, StringComparison.Ordinal);
        Assert.Contains("~~~", text, StringComparison.Ordinal);
    }

    private static Command Create(string kind) => kind switch
    {
        "n64-decode" => N64AudioDecodeCommand.Create(),
        "n64-fx" => N64AudioFxInspectCommand.Create(),
        "n64-inspect" => N64AudioInspectCommand.Create(),
        "n64-runtime" => N64AudioRuntimeInspectCommand.Create(),
        "n64-sfx" => N64SfxInspectCommand.Create(),
        "qb-cross-ref" => QbKeyCrossRefCommand.CreateCommand(),
        "qb-import" => QbKeyImportCommand.CreateCommand(),
        "gsdump" => GsDumpCommand.Create(),
        "psx-dump" => PsxAnimDumpCommand.Create(),
        "psx-survey" => PsxAnimSurveyCommand.Create(),
        "psx-trace" => PsxAnimTraceCommand.Create(),
        "psx-mesh" => PsxMeshDumpCommand.Create(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown inspection command.")
    };

    private static int Invoke(Command command, string[] arguments) => command.Parse(arguments).Invoke(
        new InvocationConfiguration { EnableDefaultExceptionHandler = false });

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(Directory.GetCurrentDirectory(), "TestOutput",
                $"nmt-inspection-locale-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }
        public string Path { get; }
        public void Dispose() => Directory.Delete(Path, true);
    }
}
