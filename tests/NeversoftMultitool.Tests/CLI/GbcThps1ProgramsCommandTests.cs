// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Script;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcThps1ProgramsCommandTests(TestPaths paths)
{
    // The original-instruction fixture observed both complete calls to this selector.
    private static readonly string[] Selector28Commands =
    [
        "Program 28  02:5710  stop",
        "02:5710  2E00      requestArtFrame",
        "02:5712  0204      waitObjectUpdates",
        "02:5714  2E23      requestArtFrame",
        "02:5716  0204      waitObjectUpdates",
        "02:5718  2E24      requestArtFrame",
        "02:571A  0226      waitObjectUpdates",
        "02:571C  2E23      requestArtFrame",
        "02:571E  0204      waitObjectUpdates",
        "02:5720  2E00      requestArtFrame",
        "02:5722  0204      waitObjectUpdates",
        "02:5724  00        stop"
    ];

    [CorpusFact]
    public async Task RetailSelector28ListsTheOriginalCommandsInOrder()
    {
        var rom = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(rom is null, "Retail THPS1 Game Boy Color cartridge is unavailable.");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(["gbc-programs", rom!, "--program", "28"]);
        Assert.Empty(parsed.Errors);
        var result = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(result == 0, error.ToString());

        Assert.Equal(Selector28Commands, output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Select(static line => line.Trim()));
    }

    [CorpusFact]
    public async Task ScriptsScanFindsRetailCartridgeProgramsInZip()
    {
        var rom = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(rom is null, "Retail THPS1 Game Boy Color cartridge is unavailable.");
        var other = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(other is null, "Retail THPS3 Game Boy Color cartridge is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("nmt-gbc-programs-zip-");
        var path = Path.Combine(directory.FullName, "cartridges.zip");
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(rom!, "retail/THPS1.GBC", CompressionLevel.Fastest);
                zip.CreateEntryFromFile(other!, "retail/THPS3.gbc", CompressionLevel.Fastest);
            }

            await using var session = new BrowserSession();
            await session.ReplaceAsync(new ExploreArchiveSource(path), token);
            await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
            var cartridge = Assert.Single(ScriptSourceScanner.ScanArchive(path, lifetime, token));
            Assert.Equal(ScriptAssetKind.GbcThps1, cartridge.Kind);
            Assert.Equal("THPS1.GBC", cartridge.Source.EntryName);
            lifetime.CompleteScan();
            var catalog = ScriptAssetParser.ParseGbcThps1(cartridge.Source, token);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            GbcThps1ProgramListing.Write(output, catalog, 28, token);
            Assert.Equal(Selector28Commands, output.ToString().Split(Environment.NewLine,
                StringSplitOptions.RemoveEmptyEntries).Select(static line => line.Trim()));
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    [CorpusFact]
    public async Task ProgramCommandListsRetailSelectorFromSingleCartridgeZip()
    {
        var rom = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(rom is null, "Retail THPS1 Game Boy Color cartridge is unavailable.");
        var directory = Directory.CreateTempSubdirectory("nmt-gbc-programs-command-zip-");
        var path = Path.Combine(directory.FullName, "source.zip");
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(rom!, "rom/THPS1.GBC", CompressionLevel.Fastest);
            }

            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            var parsed = GbcThps1ProgramsCommand.Create().Parse([path, "--program", "28"]);
            Assert.Empty(parsed.Errors);
            var result = await parsed.InvokeAsync(new InvocationConfiguration
            {
                Output = output,
                Error = error,
                EnableDefaultExceptionHandler = false
            }, TestContext.Current.CancellationToken);
            Assert.True(result == 0, error.ToString());
            Assert.Equal(Selector28Commands, output.ToString().Split(Environment.NewLine,
                StringSplitOptions.RemoveEmptyEntries).Select(static line => line.Trim()));
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    [CorpusFact]
    public async Task ScriptExportPublishesAllRetailCartridgeSelectors()
    {
        var rom = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(rom is null, "Retail THPS1 Game Boy Color cartridge is unavailable.");
        var source = new FileSystemAssetSource(rom!);
        var token = TestContext.Current.CancellationToken;
        var catalog = ScriptAssetParser.ParseGbcThps1(source, token);
        var directory = Directory.CreateTempSubdirectory("nmt-gbc-programs-");
        var output = Path.Combine(directory.FullName, "programs.txt");
        try
        {
            var request = new ScriptExportRequest(source, ScriptAssetKind.GbcThps1, output)
            {
                ParsedGbcThps1 = catalog
            };
            var result = await ApplicationOperations.Create().ExecuteAsync<ScriptExportRequest, ScriptExportOutcome>(
                ScriptExportOperations.ExportId, request, token);
            Assert.True(result.Success, result.ErrorMessage);
            var lines = await File.ReadAllLinesAsync(output, token);
            Assert.Equal(88, lines.Count(line => line.StartsWith("Program ", StringComparison.Ordinal)));
            Assert.Contains("Program 02  --  null", lines);
            Assert.Contains("Program 28  02:5710  stop", lines);
            Assert.Contains("  02:5724  00        stop", lines);
        }
        finally
        {
            File.Delete(output);
            directory.Delete();
        }
    }
}
