using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks archive invocation, localized display boundaries and unchanged source/output ownership.</summary>
/// <param name="paths">The existing test output location for bounded authored ZIP fixtures.</param>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class ArchiveCommandTests(TestPaths paths)
{
    private static readonly byte[] LocalizedPayload = [0x10, 0x20, 0x30, 0x40];

    /// <summary>Exercises real ZIP output with literal markup characters and a numeric culture distinct from the UI catalog.</summary>
    /// <param name="cultureName">The existing interpolation culture, preserved by localized message formatting.</param>
    [Theory]
    [InlineData("en-US")]
    [InlineData("fr-FR")]
    public void Command_FormattedOutputPreservesMarkupAndNumericCulture(string cultureName)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        var root = Path.Combine(paths.TestOutputDir!, $"archive-localization-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "source.zip");
        var output = Path.Combine(root, "output");
        var extracted = Path.Combine(output, "source");
        const string name = "part[0]{x}.bin";
        Directory.CreateDirectory(root);
        try
        {
            using (var stream = File.Create(input))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            using (var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open())
            {
                entry.Write(LocalizedPayload);
            }
            var originalBytes = File.ReadAllBytes(input);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var exitCode = -1;
            var text = CliConsoleCapture.Run(() => exitCode = Invoke(input, output, true));

            Assert.Equal(0, exitCode);
            Assert.Contains("QTex ZIP archive detected", text, StringComparison.Ordinal);
            Assert.Contains("Found 1 files", text, StringComparison.Ordinal);
            Assert.Contains("  [1/1] " + name, text, StringComparison.Ordinal);
            Assert.Matches(@"Extracted 1 files in \d+" +
                Regex.Escape(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator) + @"\d{2}s", text);
            Assert.Equal(LocalizedPayload, File.ReadAllBytes(Path.Combine(extracted, name)));
            Assert.Equal(originalBytes, File.ReadAllBytes(input));
            Assert.Single(Directory.EnumerateFiles(extracted));
            Assert.Equal(extracted, Assert.Single(Directory.EnumerateFileSystemEntries(output)));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
            File.Delete(Path.Combine(extracted, name));
            if (Directory.Exists(extracted))
            {
                Directory.Delete(extracted);
            }
            if (Directory.Exists(output))
            {
                Directory.Delete(output);
            }
            File.Delete(input);
            Directory.Delete(root);
        }
    }

    /// <summary>Preserves a raw bracketed path inside the complete localized error without treating its braces as placeholders.</summary>
    [Fact]
    public void Command_LocalizedFailuresPreserveRawBracketedPaths()
    {
        var root = Path.Combine(paths.TestOutputDir!, $"archive-localization-missing-{Guid.NewGuid():N}");
        var input = Path.Combine(root, "[missing]{0}.wad");
        var output = Path.Combine(root, "output");
        Directory.CreateDirectory(root);
        try
        {
            var exitCode = -1;
            var text = CliConsoleCapture.Run(() => exitCode = Invoke(input, output, true));
            Assert.Equal(1, exitCode);
            Assert.Equal("Error: File not found: " + input, text.TrimEnd('\r', '\n'));
            Assert.False(Directory.Exists(output));
            Assert.False(File.Exists(input));
        }
        finally
        {
            Directory.Delete(root);
        }
    }

    [Fact]
    public async Task Command_PreCancelledPropagatesBeforeOutputCreationAndPreservesSource()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "valid.zip");
        var output = Path.Combine(temp.Path, "output");
        await using (var zipStream = File.Create(input))
        await using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("payload.bin", CompressionLevel.NoCompression);
            await using var entryStream = await entry.OpenAsync(TestContext.Current.CancellationToken);
            entryStream.Write([0x10, 0x20, 0x30, 0x40]);
        }

        var sourceBytes = await File.ReadAllBytesAsync(input, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        var parseResult = ArchiveCommand.Create()
            .Parse([input, "-o", output]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            parseResult.InvokeAsync(
                new InvocationConfiguration
                {
                    EnableDefaultExceptionHandler = false
                },
                cancellation.Token));

        Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(input, TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Command_MissingBracketedInputReturnsFailureWithoutMarkupException()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "[missing].wad");
        var output = Path.Combine(temp.Path, "output");

        var result = Invoke(input, output, true);

        Assert.Equal(1, result);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Command_BracketedArchiveErrorReturnsFailureWithoutMarkupException()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "[bad].wad");
        var output = Path.Combine(temp.Path, "output");
        File.WriteAllBytes(input, []);

        var result = Invoke(input, output, true);

        Assert.Equal(1, result);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    private static int Invoke(string input, string output, bool verbose)
    {
        var arguments = new List<string> { input, "-o", output };
        if (verbose)
        {
            arguments.Add("-v");
        }

        return ArchiveCommand.Create()
            .Parse(arguments.ToArray())
            .Invoke(new InvocationConfiguration
            {
                EnableDefaultExceptionHandler = false
            });
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"nmt-archive-command-{Guid.NewGuid():N}");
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
