using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Slfx77.Multitool.Media.Validation;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Independently validates GBA GLBs from the operation and actual CLI with one bounded child-process lifecycle.</summary>
internal static class GbaGlbExportValidator
{
    /// <summary>Requires the existing pinned Windows Khronos tool before reading or exporting a corpus fixture.</summary>
    /// <returns>The verified override, user-cache or legacy executable, without downloading or searching PATH.</returns>
    internal static string Require()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "The repository Khronos glTF Validator requires Windows.");
        // Retain legacy layouts while using Shared's existing environment override and verified per-user cache.
        List<string> legacyCandidates = [];
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            legacyCandidates.Add(Path.Combine(directory.FullName, "tools", "vendor", "gltf-validator", "gltf_validator.exe"));
        }
        var lookup = KhronosGltfValidator.LocateAsync(new GltfValidatorSearchOptions
        {
            LegacyCandidates = legacyCandidates,
            SearchPath = false
        }, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
        Assert.SkipWhen(lookup.Status == GltfValidatorLookupStatus.NotFound,
            lookup.Problem ?? "The pinned Khronos glTF Validator is not available.");
        Assert.True(lookup.Status == GltfValidatorLookupStatus.Found, lookup.Problem);
        Assert.NotNull(lookup.Location);
        return lookup.Location.ExecutablePath;
    }

    /// <summary>Validates the actual GLB with a bounded hidden child and records its zero-issue result.</summary>
    /// <param name="validator">The existing repository Khronos executable.</param>
    /// <param name="path">The actual writer output, retained until validation and stream drainage finish.</param>
    /// <param name="testOutput">Records the actual validator version and zero-issue result with the owning test.</param>
    /// <returns>Completion after exit zero with zero errors and zero warnings.</returns>
    internal static async Task ValidateAsync(string validator, string path, ITestOutputHelper testOutput)
    {
        var start = new ProcessStartInfo
        {
            FileName = validator,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add("--no-write-timestamp");
        start.ArgumentList.Add(path);
        using var process = Process.Start(start);
        Assert.NotNull(process);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        // The report lists every mesh and picture, and a level has hundreds.
        var stdout = ReadBoundedAsync(process.StandardOutput, 1024 * 1024, deadline.Token);
        var stderr = ReadBoundedAsync(process.StandardError, 16 * 1024, deadline.Token);
        try
        {
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(deadline.Token));
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The owned validator completed between the exit check and the kill request.
                }
                using var retirementDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await process.WaitForExitAsync(retirementDeadline.Token);
            }
        }
        var standardOutput = await stdout;
        var standardError = await stderr;
        Assert.True(process.ExitCode == 0,
            $"Khronos glTF Validator exit {process.ExitCode}: {standardError}{standardOutput}");
        using var report = JsonDocument.Parse(standardOutput);
        var issues = report.RootElement.GetProperty("issues");
        var errors = issues.GetProperty("numErrors").GetInt32();
        var warnings = issues.GetProperty("numWarnings").GetInt32();
        var version = report.RootElement.GetProperty("validatorVersion").GetString();
        Assert.NotNull(version);
        testOutput.WriteLine("Khronos {0}: {1}; exit={2}; errors={3}; warnings={4}",
            version, Path.GetFileName(path),
            process.ExitCode, errors, warnings);
        Assert.True(errors == 0 && warnings == 0,
            $"Khronos glTF Validator reported {errors} errors and {warnings} warnings: {standardOutput}");
    }

    /// <summary>Drains one redirected pipe with bounded diagnostic memory and the child's cancellation deadline.</summary>
    /// <param name="reader">The original child-process output stream.</param>
    /// <param name="maximumCharacters">The maximum retained diagnostic size.</param>
    /// <param name="token">The bounded deadline linked to the original test cancellation.</param>
    /// <returns>The complete bounded stream text.</returns>
    /// <exception cref="InvalidDataException">The tool exceeds its diagnostic limit.</exception>
    private static async Task<string> ReadBoundedAsync(StreamReader reader, int maximumCharacters,
        CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) != 0)
        {
            if (count > maximumCharacters - text.Length)
            {
                throw new InvalidDataException("Khronos validator diagnostic limit exceeded.");
            }
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }
}
