// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Script;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcThps2ScriptBrowserTests(TestPaths paths)
{
    [CorpusFact]
    public async Task MixedCartridgeArchiveSelectsAndExportsTheEightThps2FramePrograms()
    {
        var first = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        var second = paths.FindGbcRom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
        Assert.SkipWhen(first is null || second is null, "The two retail GBC cartridges are unavailable.");
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("nmt-gbc-script-browser-");
        var archive = Path.Combine(directory.FullName, "games.zip");
        var output = Path.Combine(directory.FullName, "cart_2.txt");
        try
        {
            await using (var stream = File.Create(archive))
            await using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                await zip.CreateEntryFromFileAsync(first!, "first/cart.gbc", CompressionLevel.Fastest, token);
                await zip.CreateEntryFromFileAsync(second!, "second/cart.gbc", CompressionLevel.Fastest, token);
            }

            await using var session = new BrowserSession();
            await session.ReplaceAsync(new ExploreArchiveSource(archive), token);
            var snapshot = Assert.IsType<BrowserSnapshot>(session.Current);
            await using var lifetime = new ExploreSourceLifetime(snapshot);
            var scripts = ScriptSourceScanner.ScanArchive(archive, lifetime, token);
            lifetime.CompleteScan();
            Assert.Collection(scripts,
                row => Assert.Equal(ScriptAssetKind.GbcThps1, row.Kind),
                row => Assert.Equal(ScriptAssetKind.GbcThps2, row.Kind));
            var selected = scripts[1];
            Assert.Equal("second/cart.gbc", selected.Reference.Path);
            var catalog = ScriptAssetParser.ParseGbcThps2(selected.Source, token);
            var adapter = new ScriptDocumentAdapter(snapshot, snapshot.Generation, selected.Reference, catalog, token);
            Assert.Equal(8, adapter.ItemCount);
            var item = adapter.CreateItemDocument(7, token);
            string[] lastProgram =
            [
                "Program 07  04:4035  short frame program",
                "  04:4035  10FF  duration 16, value 0xFF",
                "  04:4037  FE    loop (lookahead 21 ignored)"
            ];
            Assert.Equal(lastProgram, item.Text!.Resolve(CliHelp.Catalog)
                .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));

            var outputNames = ScriptOutputPathPlanner.Plan(
                [new(scripts[0].Reference.Path, ScriptOutputKind.GbcThps1),
                    new(selected.Reference.Path, ScriptOutputKind.GbcThps2)]);
            Assert.Equal(["cart.txt", Path.GetFileName(output)], outputNames);
            var request = new ScriptExportRequest(selected.Source, selected.Kind, output) { ParsedGbcThps2 = catalog };
            var result = await ApplicationOperations.Create().ExecuteAsync<ScriptExportRequest, ScriptExportOutcome>(
                ScriptExportOperations.ExportId, request, token);
            Assert.True(result.Success, result.ErrorMessage);
            var lines = await File.ReadAllLinesAsync(output, token);
            Assert.Equal(
            [
                "Program 00  04:4010  short frame program",
                "Program 01  04:4015  short frame program",
                "Program 02  04:401E  short frame program",
                "Program 03  04:4023  short frame program",
                "Program 04  04:4026  short frame program",
                "Program 05  04:402B  short frame program",
                "Program 06  04:4030  short frame program",
                lastProgram[0]
            ], lines.Where(static line => line.StartsWith("Program ", StringComparison.Ordinal)));
            Assert.Equal(lastProgram, lines[^3..]);
        }
        finally
        {
            File.Delete(output);
            File.Delete(archive);
            directory.Delete();
        }
    }
}
