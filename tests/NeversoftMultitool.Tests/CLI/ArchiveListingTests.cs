// SPDX-License-Identifier: 0BSD

using System.CommandLine;
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>The archive command's --list: one row per entry with its path, size, offset and whether it is a container.</summary>
public sealed class ArchiveListingTests(TestPaths paths)
{
    /// <summary>A listing names every entry by its full path, marks a nested archive and creates no output folder.</summary>
    [Fact]
    public void ListWritesOneRowPerEntryWithoutExtracting()
    {
        var root = Fixture(out var input);
        try
        {
            var output = Path.Combine(root, "output");
            var (code, text) = Invoke([input, "--list", "-o", output]);

            Assert.Equal(0, code);
            var rows = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("path\tsize\toffset\tcontainer", rows[0]);
            Assert.Equal(3, rows.Length);
            Assert.StartsWith("data/inner.pre\t3\t", rows[1], StringComparison.Ordinal);
            Assert.EndsWith("\tyes", rows[1], StringComparison.Ordinal);
            Assert.StartsWith("data/note.txt\t2\t", rows[2], StringComparison.Ordinal);
            Assert.EndsWith("\tno", rows[2], StringComparison.Ordinal);
            Assert.False(Directory.Exists(output));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>The JSON listing carries the same rows.</summary>
    [Fact]
    public void JsonListingCarriesTheSameRows()
    {
        var root = Fixture(out var input);
        try
        {
            var (code, text) = Invoke([input, "--list", "--json"]);

            Assert.Equal(0, code);
            using var document = JsonDocument.Parse(text);
            var entries = document.RootElement.GetProperty("entries").EnumerateArray().ToArray();
            Assert.Equal(["data/inner.pre", "data/note.txt"], entries.Select(static entry => entry.GetProperty("path").GetString()));
            Assert.Equal([3L, 2L], entries.Select(static entry => entry.GetProperty("size").GetInt64()));
            Assert.Equal([true, false], entries.Select(static entry => entry.GetProperty("container").GetBoolean()));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>A path an archive names twice is counted once on disk, which the extraction summary reports.</summary>
    [Fact]
    public void RepeatedPathsCountTheEntriesWrittenOverAnEarlierOne()
    {
        var entries = new[] { ("BMX", "amap6to0.dat"), ("BMX", "amap6to1.dat"), ("BMX", "amap6to0.dat"), ("", "x.bin") }
            .Select(static entry => new ArchiveEntry { Directory = entry.Item1, Name = entry.Item2 })
            .ToArray();

        Assert.Equal((1, "BMX/amap6to0.dat"), ArchiveListing.RepeatedPaths(entries));
        Assert.Equal((0, null), ArchiveListing.RepeatedPaths(entries[..2]));
    }

    private string Fixture(out string input)
    {
        var root = Path.Combine(paths.TestOutputDir!, $"archive-listing-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        input = Path.Combine(root, "source.zip");
        using var stream = File.Create(input);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, payload) in new[] { ("data/inner.pre", new byte[] { 1, 2, 3 }), ("data/note.txt", [4, 5]) })
        {
            using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            entry.Write(payload);
        }

        return root;
    }

    private static (int Code, string Text) Invoke(string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = ArchiveCommand.Create().Parse(arguments).Invoke(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false,
            Output = output,
            Error = error
        });
        return (code, output.ToString());
    }
}
