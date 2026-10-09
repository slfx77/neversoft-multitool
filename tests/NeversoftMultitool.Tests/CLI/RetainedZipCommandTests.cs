using System.CommandLine;
using System.IO.Compression;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks retained ZIP inputs through the real verbose command and established output conventions.</summary>
public sealed class RetainedZipCommandTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates a bounded synthetic input and output scope beneath this checkout's TestOutput.</summary>
    public RetainedZipCommandTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository != null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository == null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }
        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "retained-zip-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Verbose extraction retains original naming, payloads, success status and final input retirement.</summary>
    /// <param name="fileName">The plain or compound archive suffix already supported by the CLI.</param>
    /// <param name="stem">The existing extraction subdirectory for that original naming path.</param>
    [Theory]
    [InlineData("source.zip", "source")]
    [InlineData("source.tex.zip.wpc", "source.tex.zip")]
    public async Task VerboseZipPreservesOutputAndReleasesInput(string fileName, string stem)
    {
        byte[] stored = [0x10, 0x20, 0x30, 0x40];
        byte[] compressed = [0xA0, 0xA0, 0xA0, 0xA0, 0xB0];
        var input = Path.Combine(_directory, fileName);
        var output = Path.Combine(_directory, "output");
        using (var stream = File.Create(input))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            await using (var first = await zip.CreateEntry("Textures/[first].bin", CompressionLevel.NoCompression)
                .OpenAsync(TestContext.Current.CancellationToken))
            {
                await first.WriteAsync(stored, TestContext.Current.CancellationToken);
            }
            await using var second = await zip.CreateEntry("Audio/second.bin", CompressionLevel.Optimal)
                .OpenAsync(TestContext.Current.CancellationToken);
            await second.WriteAsync(compressed, TestContext.Current.CancellationToken);
        }
        var original = await File.ReadAllBytesAsync(input, TestContext.Current.CancellationToken);

        var result = await ArchiveCommand.Create().Parse([input, "-o", output, "-v"]).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false }, TestContext.Current.CancellationToken);

        Assert.Equal(0, result);
        Assert.Equal(stored, await File.ReadAllBytesAsync(
            Path.Combine(output, stem, "Textures", "[first].bin"), TestContext.Current.CancellationToken));
        Assert.Equal(compressed, await File.ReadAllBytesAsync(
            Path.Combine(output, stem, "Audio", "second.bin"), TestContext.Current.CancellationToken));
        Assert.Equal(original, await File.ReadAllBytesAsync(input, TestContext.Current.CancellationToken));
        using var exclusive = File.Open(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(original.Length, exclusive.Length);
    }

    /// <summary>Retires only this test's controlled synthetic directory.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "retained-zip-command-");
}
