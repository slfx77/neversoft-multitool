// SPDX-License-Identifier: 0BSD

using System.CommandLine;
using System.Text.Json;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>The unpack command's --scan: what unpack would extract, listed without writing anything.</summary>
public sealed class UnpackScanListingTests(TestPaths paths)
{
    /// <summary>The JSON scan lists each archive by its path under the root, with its type and whether it is done.</summary>
    [Fact]
    public void ScanListsArchivesWithoutExtracting()
    {
        using var temp = new ScratchFolder(paths);
        var (done, pending) = Fixture(temp.Path);
        var before = Snapshot(temp.Path);

        var (code, text, _) = Invoke([temp.Path, "--scan", "--json"]);

        Assert.Equal(0, code);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        Assert.Equal(2, root.GetProperty("found").GetInt32());
        Assert.Equal(1, root.GetProperty("pending").GetInt32());
        Assert.Equal(1, root.GetProperty("alreadyExtracted").GetInt32());
        var archives = root.GetProperty("archives").EnumerateArray()
            .ToDictionary(static archive => archive.GetProperty("path").GetString()!);
        Assert.Equal("WAD", archives[pending].GetProperty("type").GetString());
        Assert.False(archives[pending].GetProperty("alreadyExtracted").GetBoolean());
        Assert.Equal("pending", archives[pending].GetProperty("status").GetString());
        Assert.True(archives[done].GetProperty("alreadyExtracted").GetBoolean());
        Assert.Equal("skipped", archives[done].GetProperty("status").GetString());
        Assert.Equal(before, Snapshot(temp.Path));
    }

    /// <summary>The text scan is tab-separated with a header row.</summary>
    [Fact]
    public void TextScanHasAHeaderRow()
    {
        using var temp = new ScratchFolder(paths);
        var (_, pending) = Fixture(temp.Path);

        var (code, text, _) = Invoke([temp.Path, "--scan"]);

        Assert.Equal(0, code);
        var rows = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("path\ttype\talreadyExtracted", rows[0]);
        Assert.Contains(pending + "\tWAD\tno", rows);
    }

    /// <summary>--json alone is refused rather than starting an extraction.</summary>
    [Fact]
    public void JsonWithoutScanIsRefused()
    {
        using var temp = new ScratchFolder(paths);
        Fixture(temp.Path);
        var before = Snapshot(temp.Path);

        var (code, text, error) = Invoke([temp.Path, "--json"]);

        Assert.Equal(1, code);
        Assert.Empty(text);
        Assert.Contains("--scan", error, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot(temp.Path));
    }

    private sealed class ScratchFolder : IDisposable
    {
        internal ScratchFolder(TestPaths paths)
        {
            Path = System.IO.Path.Combine(paths.TestOutputDir!, $"unpack-scan-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose() => Directory.Delete(Path, true);
    }

    // One archive whose folder already holds a file, and one not yet extracted.
    private static (string Done, string Pending) Fixture(string root)
    {
        var sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(Path.Combine(sub, "done"));
        File.WriteAllBytes(Path.Combine(sub, "done", "x.bin"), [1]);
        File.WriteAllBytes(Path.Combine(sub, "done.wad"), [1, 2, 3, 4]);
        File.WriteAllBytes(Path.Combine(root, "pending.wad"), [1, 2, 3, 4]);
        return (Path.Combine("sub", "done.wad"), "pending.wad");
    }

    private static string[] Snapshot(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    private static (int Code, string Text, string Error) Invoke(string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = UnpackCommand.Create().Parse(arguments).Invoke(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false,
            Output = output,
            Error = error
        });
        return (code, output.ToString(), error.ToString());
    }
}
