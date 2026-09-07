using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class P8PoseCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "Original Project 8 J2ME JAR" };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/p8-poses",
            Description = "Packed poses, clip keys, path timing/motion and original resources"
        };
        var command = new Command("p8-poses", "Export Project 8 joint codes, clips and authored path timing/motion");
        command.Arguments.Add(input); command.Options.Add(output);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!, token)));
        return command;
    }

    internal static int Execute(string input, string output, CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var file = P8PoseFile.Read(input, token);
            var sources = PrepareSources(input, token);
            var paths = file.Data.Resources.Select(resource => (Resource: resource, Path: Path.Combine(output, resource.FileName))).ToArray();
            var manifestPath = Path.Combine(output, "poses.json");
            foreach (var item in paths) { token.ThrowIfCancellationRequested(); sources.RejectAliases(item.Path); }
            sources.RejectAliases(manifestPath);
            using var original = File.OpenRead(input);
            var hash = Convert.ToHexStringLower(SHA256.HashData(original));
            var manifest = new P8PoseManifest(Path.GetFullPath(input), hash, file.Profile!, file.Data,
            [
                "Original packed joint fields and integer angles are retained; joint positions and assembled body pixels are not evaluated.",
                "Clip keys remain in authored order, including nonmonotonic and duplicate phases. These records are not repaired or assigned replacement times.",
                "Default durations use 50 ms units. Path records retain duration overrides, repetitions, reflection and displacement independently.",
                "Interpolation selector nibbles are preserved. Mode 1 and undefined selected intervals require further source verification before playback.",
                "Archive offsets are absolute within each named res*.raw member; pose, clip and path offsets are relative to their original resource."
            ]);
            // Structural parsing limits bound this allocation; reject unexpected expansion before any output write.
            var json = JsonSerializer.SerializeToUtf8Bytes(manifest, P8PoseJsonContext.Default.P8PoseManifest);
            if (json.Length > 64 * 1024 * 1024) throw new InvalidDataException("P8 pose manifest exceeds the output byte budget.");
            token.ThrowIfCancellationRequested();
            foreach (var item in paths)
                SourceSafeOutputFile.WriteTransactionally(item.Path, sources, temporary => File.WriteAllBytes(temporary, item.Resource.Bytes), token);
            SourceSafeOutputFile.WriteTransactionally(manifestPath, sources, temporary => File.WriteAllBytes(temporary, json), token);
            AnsiConsole.MarkupLine($"Exported [green]{file.Data.Poses.Count}[/] P8 poses, [green]{file.Data.ClipReferences.Count}[/] clips and [green]{file.Data.Levels.Count}[/] level path tables.");
            return 0;
        }
        catch (OperationCanceledException) { return 1; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine($"[red]P8 pose export failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static SourceSafeOutputFile.PreparedSources PrepareSources(string input, CancellationToken token)
    {
        var fullInput = Path.GetFullPath(input);
        var originals = new HashSet<string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal) { fullInput };
        long totalBytes = 0;
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(fullInput)!, "*", SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            originals.Add(path);
            totalBytes = checked(totalBytes + new FileInfo(path).Length);
            if (originals.Count > 4096 || totalBytes > 256L * 1024 * 1024)
                throw new InvalidDataException("Adjacent P8 source inventory exceeds 4,096 files or 256 MiB.");
        }
        return SourceSafeOutputFile.PrepareSources(originals, token);
    }
}

internal sealed record P8PoseManifest(string Source, string SourceSha256, P8PoseProfile Profile, P8PoseData Data, IReadOnlyList<string> Limitations);
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(P8PoseManifest))]
[JsonSerializable(typeof(P8PoseData))]
internal sealed partial class P8PoseJsonContext : JsonSerializerContext;
