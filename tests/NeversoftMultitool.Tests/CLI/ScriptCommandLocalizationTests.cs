// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks that script status localization leaves source and exported script data unchanged.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class ScriptCommandLocalizationTests
{
    /// <summary>Commands retain their presentation catalog after the construction scope ends.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CapturedCatalogAppliesToMissingAndEmptyInputs(bool qb)
    {
        using var temp = new TempDirectory();
        var missing = Path.Combine(temp.Path, "[missing]{0}");
        var empty = Path.Combine(temp.Path, "empty");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(empty);
        Command command;
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true)))
        {
            command = qb ? QbCommand.Create() : TrgCommand.Create();
        }
        using var english = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US")));
        var exitCode = -1;
        var missingText = CliConsoleCapture.Run(() => exitCode = Invoke(command, missing, output, false));
        Assert.Equal(1, exitCode);
        Assert.Contains("~~~", missingText, StringComparison.Ordinal);
        Assert.Contains("Path not found: " + missing, missingText, StringComparison.Ordinal);
        var emptyText = CliConsoleCapture.Run(() => exitCode = Invoke(command, empty, output, false));
        Assert.Equal(0, exitCode);
        Assert.Contains("~~~", emptyText, StringComparison.Ordinal);
        Assert.Contains(qb ? "No QB files found." : "No TRG files found.", emptyText, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Script.", missingText + emptyText, StringComparison.Ordinal);
        Assert.False(Directory.Exists(output));
        Assert.False(Directory.Exists(missing));
    }

    /// <summary>Partial batches retain output bytes, failure reporting and numeric culture in both presentation modes.</summary>
    [Theory]
    [InlineData(true, true, "en-US")]
    [InlineData(true, true, "fr-FR")]
    [InlineData(true, false, "en-US")]
    [InlineData(true, false, "fr-FR")]
    [InlineData(false, true, "en-US")]
    [InlineData(false, true, "fr-FR")]
    [InlineData(false, false, "en-US")]
    [InlineData(false, false, "fr-FR")]
    public void PartialBatchPreservesScriptDataAndDiagnostics(bool qb, bool verbose, string cultureName)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        var extension = qb ? ".qb" : ".trg";
        var goodName = "[good]{0}" + extension;
        var badName = "[bad]{x}" + extension;
        var goodBytes = qb ? new[] { (byte)QbTokenType.EndOfFile } : TerminatorTrg();
        var badBytes = "NOPE"u8.ToArray();
        File.WriteAllBytes(Path.Combine(input, goodName), goodBytes);
        File.WriteAllBytes(Path.Combine(input, badName), badBytes);
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            string? originalErrorLine = null;
            byte[]? originalOutput = null;
            foreach (var pseudo in new[] { false, true })
            {
                using var catalog = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudo));
                var output = Path.Combine(temp.Path, pseudo ? "pseudo" : "english");
                var exitCode = -1;
                var text = CliConsoleCapture.Run(() => exitCode = Invoke(qb ? QbCommand.Create() : TrgCommand.Create(),
                    input, output, verbose));
                Assert.Equal(1, exitCode);
                Assert.DoesNotContain("CLI.Script.", text, StringComparison.Ordinal);
                var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                Assert.Contains("1/2 files", lines[^1], StringComparison.Ordinal);
                Assert.Contains("1 errors", lines[^1], StringComparison.Ordinal);
                Assert.Matches(@"in \d+" + Regex.Escape(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator)
                    + @"\d{2}s", lines[^1]);
                Assert.Equal(pseudo, lines[0].Contains("~~~", StringComparison.Ordinal));
                Assert.Equal(pseudo, lines[^1].Contains("~~~", StringComparison.Ordinal));
                if (verbose)
                {
                    var errorLine = Assert.Single(lines, line => line.Contains(badName, StringComparison.Ordinal));
                    if (originalErrorLine is null) { originalErrorLine = errorLine; }
                    else { Assert.Equal(originalErrorLine, errorLine); }
                    Assert.Equal(pseudo, Assert.Single(lines, line => line.Contains(goodName, StringComparison.Ordinal))
                        .Contains("~~~", StringComparison.Ordinal));
                }
                else
                {
                    Assert.DoesNotContain(goodName, text, StringComparison.Ordinal);
                    Assert.DoesNotContain(badName, text, StringComparison.Ordinal);
                }
                var written = Assert.Single(Directory.GetFiles(output));
                Assert.Equal("[good]{0}" + (qb ? ".q" : ".json"), Path.GetFileName(written));
                var bytes = File.ReadAllBytes(written);
                if (originalOutput is null) { originalOutput = bytes; }
                else { Assert.Equal(originalOutput, bytes); }
                if (qb) { Assert.Empty(bytes); }
                else
                {
                    using var document = JsonDocument.Parse(bytes);
                    Assert.Equal(goodName, document.RootElement.GetProperty("fileName").GetString());
                    Assert.Equal("TERMINATOR", document.RootElement.GetProperty("nodes")[0].GetProperty("type").GetString());
                }
            }
            Assert.Equal(goodBytes, File.ReadAllBytes(Path.Combine(input, goodName)));
            Assert.Equal(badBytes, File.ReadAllBytes(Path.Combine(input, badName)));
        }
        finally { CultureInfo.CurrentCulture = originalCulture; }
    }

    private static int Invoke(Command command, string input, string output, bool verbose) =>
        command.Parse(verbose ? [input, "-o", output, "-v"] : [input, "-o", output]).Invoke(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false });

    private static byte[] TerminatorTrg()
    {
        var data = new byte[18];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x4752545F);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0x00010002);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), 255);
        return data;
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"nmt-script-locale-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }
        public string Path { get; }
        public void Dispose() => Directory.Delete(Path, true);
    }
}
