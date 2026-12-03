// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.IO.Compression;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcThps2FrameProgramsCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task RetailFrameProgramsListFromLooseAndArchivedCartridges()
    {
        var rom = paths.FindGbcRom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
        Assert.SkipWhen(rom is null, "Retail THPS2 Game Boy Color cartridge is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var (listCode, programs, error) = await InvokeAsync(["gbc-programs", rom!], token);
        Assert.True(listCode == 0, error);
        Assert.Equal(
        [
            "Program 00  04:4010  short frame program",
            "Program 01  04:4015  short frame program",
            "Program 02  04:401E  short frame program",
            "Program 03  04:4023  short frame program",
            "Program 04  04:4026  short frame program",
            "Program 05  04:402B  short frame program",
            "Program 06  04:4030  short frame program",
            "Program 07  04:4035  short frame program"
        ], programs.Where(static line => line.StartsWith("Program ", StringComparison.Ordinal)));

        var directory = Directory.CreateTempSubdirectory("nmt-gbc-frame-programs-");
        var path = Path.Combine(directory.FullName, "source.zip");
        try
        {
            await using (var zipStream = File.Create(path))
            await using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create))
            {
                var member = zip.CreateEntry("retail/THPS2.GBC", CompressionLevel.Fastest);
                await using var entry = await member.OpenAsync(token);
                await using var original = File.OpenRead(rom!);
                await original.CopyToAsync(entry, token);
            }

            var (code, selected, selectedError) = await InvokeAsync(["gbc-programs", path, "--program", "7"], token);
            Assert.True(code == 0, selectedError);
            Assert.Equal(
            [
                "Program 07  04:4035  short frame program",
                "  04:4035  10FF  duration 16, value 0xFF",
                "  04:4037  FE    loop (lookahead 21 ignored)"
            ], selected);
            var (invalidCode, invalid, invalidError) = await InvokeAsync(["gbc-programs", path, "--program", "8"], token);
            Assert.Equal(1, invalidCode);
            Assert.Empty(invalid);
            Assert.Contains("THPS2 frame-program selector must be 0..7.", invalidError, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    private static async Task<(int Code, string[] Lines, string Error)> InvokeAsync(string[] args,
        CancellationToken token)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(args);
        Assert.Empty(parsed.Errors);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, token);
        return (code, output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries),
            error.ToString());
    }
}
