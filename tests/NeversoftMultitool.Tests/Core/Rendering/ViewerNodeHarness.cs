using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace NeversoftMultitool.Tests.Core.Rendering;

internal static class ViewerNodeHarness
{
    public static async Task RunAsync(string harness, string assetName, string group)
    {
        var node = ResolveNode();
        Assert.SkipWhen(node == null, "Node.js is not on PATH.");
        var assets = Path.Combine(FindRoot(), "src", "NeversoftMultitool", "Assets");
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(node)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                ArgumentList =
                {
                    "--input-type=module", "-", Path.Combine(assets, assetName),
                    Path.Combine(assets, "three", "three.module.min.js"), group
                }
            }
        };

        var cancellation = TestContext.Current.CancellationToken;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        Assert.True(process.Start());
        var stdout = process.StandardOutput.ReadToEndAsync(cancellation);
        var stderr = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            await process.StandardInput.WriteAsync(harness.AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(cleanup.Token);
            }
        }

        var text = await stdout;
        var errors = await stderr;
        Assert.True(process.ExitCode == 0, text + errors);
        using var json = JsonDocument.Parse(text);
        Assert.Equal(group, json.RootElement.GetProperty("group").GetString());
        Assert.True(json.RootElement.GetProperty("checks").GetInt32() > 0);
    }

    public static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Source checkout root was not found.");
    }

    private static string? ResolveNode()
    {
        var name = OperatingSystem.IsWindows() ? "node.exe" : "node";
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }

            try
            {
                var path = Path.Combine(entry.Trim('"'), name);
                if (File.Exists(path))
                {
                    return path;
                }
            }
            catch (ArgumentException)
            {
                // Ignore malformed PATH entries and continue searching for the runtime.
            }
        }

        return null;
    }
}
