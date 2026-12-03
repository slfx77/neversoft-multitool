using System.CommandLine;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Nds;

namespace NeversoftMultitool.Tests.CLI;

public sealed class SfdCommandTests
{
    [Fact]
    public void SelectCandidatePaths_FiltersExtensionsCaseInsensitivelyAndRemovesOnlyExactDuplicates()
    {
        var sfdPath = Path.Combine("input", "first.SfD");
        var caseDistinctSfdPath = Path.Combine("input", "FIRST.SFD");
        var pssPath = Path.Combine("input", "second.PsS");
        var bikPath = Path.Combine("input", "third.BiK");
        var unrelatedPath = Path.Combine("input", "notes.txt");

        var result = SfdCommand.SelectCandidatePaths(
            [sfdPath, sfdPath, caseDistinctSfdPath, pssPath, bikPath, unrelatedPath]);

        Assert.Equal([sfdPath, caseDistinctSfdPath, pssPath, bikPath], result);
    }

    [Fact]
    public void FindDuplicateOutputStems_UsesWindowsCaseInsensitiveIdentity()
    {
        var lowerCasePath = Path.Combine("input", "clip.sfd");
        var sameStemPath = Path.Combine("input", "clip.PSS");
        var upperCasePath = Path.Combine("input", "CLIP.BIK");

        Assert.Equal(
            ["clip"],
            SfdCommand.FindDuplicateOutputStems([lowerCasePath, sameStemPath]));
        Assert.Equal(
            ["clip"],
            SfdCommand.FindDuplicateOutputStems([lowerCasePath, upperCasePath]));
    }

    [Fact]
    public void FindDuplicateOutputStems_CatchesCaseOnlyTgrAndBikCollision()
    {
        var tgr = Path.Combine("input", "foo.tgr");
        var bik = Path.Combine("input", "FOO.bik");

        Assert.Equal(["foo"], SfdCommand.FindDuplicateOutputStems([tgr, bik]));
    }

    [Fact]
    public void Execute_MissingAndEmptyInputsPreserveExitContractsWithoutConverter()
    {
        using var temp = new TempDirectory();
        var missing = Path.Combine(temp.Path, "[missing]");
        var empty = Path.Combine(temp.Path, "empty");
        var missingOutput = Path.Combine(temp.Path, "missing-output");
        var emptyOutput = Path.Combine(temp.Path, "empty-output");
        Directory.CreateDirectory(empty);
        var calls = 0;
        Func<string, string, CancellationToken, SfdConvertResult> convert = (_, _, _) =>
        {
            calls++;
            throw new InvalidOperationException("Converter must not run");
        };

        Assert.Equal(1, Execute(missing, missingOutput, convert));
        Assert.Equal(0, Execute(empty, emptyOutput, convert));
        Assert.Equal(0, calls);
        Assert.False(Directory.Exists(missingOutput));
        Assert.False(Directory.Exists(emptyOutput));
    }

    [Fact]
    public void Execute_BracketedConversionFailureReturnsFailureWithoutMarkupException()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "[bad].sfd"), []);
        var calls = 0;

        var result = Execute(input, output, (_, _, _) =>
        {
            calls++;
            return new SfdConvertResult { ErrorMessage = "[broken]" };
        });

        Assert.Equal(1, result);
        Assert.Equal(1, calls);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    [Fact]
    public void Execute_DuplicateOutputStemsFailBeforeConversionOrOutput()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "[same].sfd"), []);
        File.WriteAllBytes(Path.Combine(input, "[same].bik"), []);
        var calls = 0;

        var result = Execute(input, output, (_, _, _) =>
        {
            calls++;
            throw new InvalidOperationException("Converter must not run");
        });

        Assert.Equal(1, result);
        Assert.Equal(0, calls);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_ConverterCancellationIsReassertedAfterFailedResult()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "[cancelled].sfd"), []);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        var calls = 0;

        Assert.Throws<OperationCanceledException>(() => SfdCommand.Execute(
            input,
            output,
            true,
            (_, _, _) =>
            {
                calls++;
                cancellation.Cancel();
                return new SfdConvertResult { ErrorMessage = "Cancelled" };
            },
            cancellation.Token));

        Assert.Equal(1, calls);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    [Fact]
    public async Task CartridgeSelectorStagesOnlyTheSelectedOriginalEntry()
    {
        using var temp = new TempDirectory();
        var token = TestContext.Current.CancellationToken;
        var cartridge = Path.Combine(temp.Path, "original.nds");
        var output = Path.Combine(temp.Path, "output");
        var aliasedOutput = Path.Combine(temp.Path, "alias");
        var rom = NdsStreamingInputTests.BuildRom("clip.bik");
        await File.WriteAllBytesAsync(cartridge, rom, token);
        Directory.CreateDirectory(aliasedOutput);
        var alias = Path.Combine(aliasedOutput, "clip.mp4");
        File.Copy(cartridge, alias);

        var stagedPaths = new List<string>();
        var command = SfdCommand.Create((staged, directory, _) =>
        {
            Assert.Equal(output, directory);
            Assert.Equal(new byte[] { 11, 12, 13 }, File.ReadAllBytes(staged));
            stagedPaths.Add(staged);
            return new SfdConvertResult { Success = true };
        }, null);

        Assert.Equal(1, await Invoke("../clip.bik", output));
        Assert.False(Directory.Exists(output));
        Assert.Equal(1, await Invoke("clip.bik", aliasedOutput));
        Assert.Empty(stagedPaths);
        Assert.Equal(rom, await File.ReadAllBytesAsync(alias, token));

        Assert.Equal(0, await Invoke(@".\CLIP.BIK", output));
        Assert.False(File.Exists(Assert.Single(stagedPaths)));
        Assert.Equal(rom, await File.ReadAllBytesAsync(cartridge, token));

        Task<int> Invoke(string entry, string destination)
        {
            var parsed = command.Parse([cartridge, "--entry", entry, "-o", destination]);
            Assert.Empty(parsed.Errors);
            return parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, token);
        }
    }

    [Fact]
    public async Task CartridgeBatchChecksAllOutputsBeforeStagingAndConvertsBothMovies()
    {
        using var temp = new TempDirectory();
        var token = TestContext.Current.CancellationToken;
        var cartridge = Path.Combine(temp.Path, "original.nds");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(output);
        var alias = Path.Combine(output, "child.mp4");
        var rom = NdsStreamingInputTests.BuildRom("clip.bik", "child.bik");
        await File.WriteAllBytesAsync(cartridge, rom, token);
        await File.WriteAllBytesAsync(alias, rom, token);

        var converted = new List<(string Stage, byte[] Bytes)>();
        var command = SfdCommand.Create((stage, destination, _) =>
        {
            Assert.Equal(output, destination);
            converted.Add((stage, File.ReadAllBytes(stage)));
            return new SfdConvertResult { Success = true };
        }, null);
        var parsed = command.Parse([cartridge, "-o", output]);
        Assert.Empty(parsed.Errors);
        var invocation = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        Assert.Equal(1, await parsed.InvokeAsync(invocation, token));
        Assert.Empty(converted);
        Assert.Equal(rom, await File.ReadAllBytesAsync(alias, token));

        File.Delete(alias);
        Assert.Equal(0, await parsed.InvokeAsync(invocation, token));
        Assert.Collection(converted,
            root => Assert.Equal(new byte[] { 11, 12, 13 }, root.Bytes),
            child => Assert.Equal(new byte[] { 21, 22 }, child.Bytes));
        Assert.All(converted, movie => Assert.False(File.Exists(movie.Stage)));
        Assert.Equal(rom, await File.ReadAllBytesAsync(cartridge, token));
    }

    private static int Execute(
        string input,
        string output,
        Func<string, string, CancellationToken, SfdConvertResult> converter)
    {
        return SfdCommand.Execute(
            input,
            output,
            true,
            converter,
            TestContext.Current.CancellationToken);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"nmt-sfd-command-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
