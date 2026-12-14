// SPDX-License-Identifier: 0BSD

using System.CommandLine;
using System.Text.Json;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>The records command: what the Data screen shows for a source, written without the app.</summary>
public sealed class RecordsListingTests(TestPaths paths)
{
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    /// <summary>The JSON carries the Overview's counts, the game, and a tree whose records hold their fields and links.</summary>
    [Fact]
    public void Thps2RecordsCarryTheOverviewCountsAndTheRecordTree()
    {
        var executable = paths.FindSampleFile(Thps2, "SLUS_010.66");
        Assert.SkipWhen(executable is null, $"{Thps2} is unavailable.");

        var (code, text, _) = Invoke([Path.GetDirectoryName(executable)!, "--json"]);

        Assert.Equal(0, code);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("schema").GetInt32());
        Assert.Equal("Tony Hawk's Pro Skater 2", root.GetProperty("game").GetString());
        var counts = root.GetProperty("decodedRecords").EnumerateArray()
            .Select(static count => (count.GetProperty("category").GetString(), count.GetProperty("count").GetInt64()))
            .ToArray();
        Assert.Equal(["Levels", "Skaters", "Cheats", "Bios", "Tricks", "Gaps", "Movies", "Text", "Presets", "CreateParts"],
            counts.Select(static count => count.Item1));
        Assert.Contains(("Levels", 10L), counts);
        Assert.Contains(("Skaters", 20L), counts);
        Assert.Contains(("Presets", 24L), counts);
        Assert.Contains(("Cheats", 0L), counts);

        var records = root.GetProperty("records").EnumerateArray().ToArray();
        var levels = Find(records, "Levels");
        Assert.Equal(10, levels.GetProperty("count").GetInt32());
        var hangar = levels.GetProperty("children")[0];
        var fields = hangar.GetProperty("document").GetProperty("sections")[0].GetProperty("fields").EnumerateArray().ToArray();
        var geometry = Assert.Single(fields, static field => field.TryGetProperty("link", out _) &&
            field.GetProperty("value").GetString()!.EndsWith(".psx", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("CD/skhan.psx", geometry.GetProperty("link").GetString(), ignoreCase: true);
        Assert.Equal(24, Find(records, "Presets").GetProperty("children").GetArrayLength());
    }

    /// <summary>The text form lists the counts and the tree's outline.</summary>
    [Fact]
    public void TextListsTheCountsAndTheOutline()
    {
        var executable = paths.FindSampleFile(Thps2, "SLUS_010.66");
        Assert.SkipWhen(executable is null, $"{Thps2} is unavailable.");

        var (code, text, _) = Invoke([Path.GetDirectoryName(executable)!]);

        Assert.Equal(0, code);
        var lines = text.Split('\n');
        Assert.Contains("Game\tTony Hawk's Pro Skater 2", lines);
        Assert.Contains("\tCreate-A-Skater presets\t24", lines);
        Assert.Contains(lines, static line => line.StartsWith("    Tony Hawk", StringComparison.Ordinal));
    }

    /// <summary>A source that does not exist fails without output.</summary>
    [Fact]
    public void MissingSourceFails()
    {
        var missing = Path.Combine(paths.TestOutputDir!, $"records-missing-{Guid.NewGuid():N}");

        var (code, text, error) = Invoke([missing, "--json"]);

        Assert.Equal(1, code);
        Assert.Empty(text);
        Assert.Contains(missing, error, StringComparison.Ordinal);
    }

    private static JsonElement Find(IEnumerable<JsonElement> nodes, string key)
    {
        foreach (var node in nodes)
        {
            if (node.GetProperty("key").GetString() == key)
            {
                return node;
            }

            if (node.TryGetProperty("children", out var children) &&
                Find(children.EnumerateArray(), key) is { ValueKind: JsonValueKind.Object } found)
            {
                return found;
            }
        }

        return default;
    }

    private static (int Code, string Text, string Error) Invoke(string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = RecordsCommand.Create().Parse(arguments).Invoke(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false,
            Output = output,
            Error = error
        });
        return (code, output.ToString(), error.ToString());
    }
}
