// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Text.RegularExpressions;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Settings;
using NeversoftMultitool.Tests.Core;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks recursive extraction status localization without altering archive or retirement contracts.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class UnpackCommandLocalizationTests
{
    /// <summary>Commands keep their captured catalog after construction, including missing and empty input results.</summary>
    [Fact]
    public void CapturedCatalogAppliesToMissingAndEmptyInputs()
    {
        using var temp = new TempDirectory();
        var missing = Path.Combine(temp.Path, "[missing]{0}");
        Command command;
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true)))
        {
            command = UnpackCommand.Create();
        }
        using var english = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US")));
        var exitCode = -1;
        var missingText = CliConsoleCapture.Run(() => exitCode = Invoke(command, missing));
        Assert.Equal(1, exitCode);
        Assert.Contains("~~~", missingText, StringComparison.Ordinal);
        Assert.Contains("Directory not found: " + missing, missingText, StringComparison.Ordinal);
        var emptyText = CliConsoleCapture.Run(() => exitCode = Invoke(command, temp.Path));
        Assert.Equal(0, exitCode);
        Assert.Contains("Nothing to extract.", emptyText, StringComparison.Ordinal);
        Assert.All(Lines(emptyText), line => Assert.Contains("~~~", line, StringComparison.Ordinal));
        Assert.DoesNotContain("CLI.Unpack.", missingText + emptyText, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Path));
    }

    /// <summary>Successful and partial batches retain exact files, original names, exit codes and numeric culture.</summary>
    [Theory]
    [InlineData(false, "en-US")]
    [InlineData(false, "fr-FR")]
    [InlineData(true, "en-US")]
    [InlineData(true, "fr-FR")]
    public void LocalizedBatchesPreserveOutputsAndNumericCulture(bool partial, string cultureName)
    {
        using var temp = new TempDirectory();
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            foreach (var pseudo in new[] { false, true })
            {
                using var catalog = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudo));
                var input = Path.Combine(temp.Path, pseudo ? "pseudo" : "english");
                Directory.CreateDirectory(input);
                WriteSingleEntryWad(input, "[good]{0}");
                var originalHeader = File.ReadAllBytes(Path.Combine(input, "[good]{0}.HED"));
                if (partial) { File.WriteAllBytes(Path.Combine(input, "[bad]{x}.wad"), []); }
                var command = UnpackCommand.Create();
                var exitCode = -1;
                var text = CliConsoleCapture.Run(() => exitCode = Invoke(command, input));
                Assert.Equal(partial ? 1 : 0, exitCode);
                Assert.DoesNotContain("CLI.Unpack.", text, StringComparison.Ordinal);
                var lines = Lines(text);
                Assert.Equal(pseudo, lines[0].Contains("~~~", StringComparison.Ordinal));
                Assert.Equal(pseudo, lines[^1].Contains("~~~", StringComparison.Ordinal));
                Assert.Equal(pseudo, Assert.Single(lines, line => line.Contains("Pass 1:", StringComparison.Ordinal))
                    .Contains("~~~", StringComparison.Ordinal));
                Assert.Contains(partial ? "(1 errors)" : "archives in", lines[^1], StringComparison.Ordinal);
                Assert.Contains("Extracted 1 archives", lines[^1], StringComparison.Ordinal);
                Assert.Matches(@"in \d+" + Regex.Escape(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator)
                    + @"\d{2}s", lines[^1]);
                Assert.DoesNotContain("~~~", Assert.Single(lines,
                    line => line.Contains("[good]{0}.wad", StringComparison.Ordinal)), StringComparison.Ordinal);
                Assert.Equal([0x42], File.ReadAllBytes(Path.Combine(input, "[good]{0}", "ok.bin")));
                Assert.Equal([0x42], File.ReadAllBytes(Path.Combine(input, "[good]{0}.wad")));
                Assert.Equal(originalHeader, File.ReadAllBytes(Path.Combine(input, "[good]{0}.HED")));
                if (partial)
                {
                    Assert.Contains("[bad]{x}.wad", text, StringComparison.Ordinal);
                    Assert.Empty(File.ReadAllBytes(Path.Combine(input, "[bad]{x}.wad")));
                    Assert.False(Directory.Exists(Path.Combine(input, "[bad]{x}")));
                }
                else
                {
                    var repeatText = CliConsoleCapture.Run(() => exitCode = Invoke(command, input));
                    Assert.Equal(0, exitCode);
                    Assert.Contains("1 already done", repeatText, StringComparison.Ordinal);
                    Assert.Contains("Nothing to extract.", repeatText, StringComparison.Ordinal);
                    Assert.All(Lines(repeatText), line => Assert.Equal(pseudo, line.Contains("~~~", StringComparison.Ordinal)));
                }
            }
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    /// <summary>Localized cancellation and cleanup failures retain their original owner and stop new archive admission.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetainedCleanupMessagesPreserveFailureAndExplicitRetry(bool cancel)
    {
        using var temp = new TempDirectory();
        WriteSingleEntryWad(temp.Path, "[owned]{0}");
        using var catalog = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        List<string> calls = [];
        var cleanupFailure = new IOException("Cleanup [failure] {0}.");
        var owner = new RecursiveUnpackRetirementProbe("owner", calls, cleanupFailure, failures: 1);
        Exception primary = cancel ? new OperationCanceledException("Cancelled [source] {0}.", cancellation.Token)
            : new IOException("Original [failure] {0}.");
        primary.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        var retirement = new RecursiveUnpackRetirement();
        var attempts = 0;
        var exitCode = -1;
        try
        {
            var text = CliConsoleCapture.Run(() => exitCode = UnpackCommand.ExecuteOwned(temp.Path, false, retirement,
                cancellation.Token, (_, _) =>
                {
                    attempts++;
                    if (cancel) { cancellation.Cancel(); }
                    throw primary;
                }));
            Assert.Equal(1, exitCode);
            Assert.Same(primary, retirement.Failure);
            Assert.Empty(calls);
            Assert.Contains(cancel ? "Cancelled." : primary.Message, text, StringComparison.Ordinal);
            Assert.Contains("Archive cleanup is pending; this command instance retains it for retry.", text,
                StringComparison.Ordinal);
            Assert.All(Lines(text), line => Assert.Contains("~~~", line, StringComparison.Ordinal));

            var failedRetry = CliConsoleCapture.Run(() => exitCode = UnpackCommand.ExecuteOwned(temp.Path, false,
                retirement, TestContext.Current.CancellationToken, (_, _) => attempts++));
            Assert.Equal(1, exitCode);
            Assert.Equal(1, attempts);
            Assert.Same(primary, retirement.Failure);
            Assert.Equal(["owner"], calls);
            Assert.Contains("Archive cleanup failed: " + cleanupFailure.Message, failedRetry, StringComparison.Ordinal);
            Assert.Contains("~~~", failedRetry, StringComparison.Ordinal);

            var completed = CliConsoleCapture.Run(() => exitCode = UnpackCommand.ExecuteOwned(temp.Path, false,
                retirement, TestContext.Current.CancellationToken));
            Assert.Equal(0, exitCode);
            Assert.False(retirement.HasPending);
            Assert.Equal(["owner", "owner"], calls);
            Assert.Contains("Extracted 1 archives in", completed, StringComparison.Ordinal);
            Assert.Contains("~~~", completed, StringComparison.Ordinal);
            Assert.Equal([0x42], File.ReadAllBytes(Path.Combine(temp.Path, "[owned]{0}", "ok.bin")));
        }
        finally
        {
            owner.FailuresRemaining = 0;
            await retirement.DisposeAsync();
        }
    }

    private static int Invoke(Command command, string input) => command.Parse([input, "-v"]).Invoke(
        new InvocationConfiguration { EnableDefaultExceptionHandler = false });

    private static string[] Lines(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    private static void WriteSingleEntryWad(string directory, string stem)
    {
        File.WriteAllBytes(Path.Combine(directory, stem + ".wad"), [0x42]);
        var hed = new byte[17];
        "ok.bin"u8.CopyTo(hed);
        BinaryPrimitives.WriteUInt32LittleEndian(hed.AsSpan(12), 1);
        hed[16] = 0xFF;
        File.WriteAllBytes(Path.Combine(directory, stem + ".HED"), hed);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nmt-unpack-locale-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }
        public string Path { get; }
        public void Dispose() => Directory.Delete(Path, true);
    }
}
