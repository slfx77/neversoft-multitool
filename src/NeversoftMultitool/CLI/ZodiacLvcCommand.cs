using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Decodes one LVC file or all LVC members in a Zodiac THSL.dat container.</summary>
public static class ZodiacLvcCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.ZodiacLvcCommand.Create.input.Help") };
        var output = new Option<string?>("-o", "--output")
        { Description = CliHelp.Get("CLI.Help.ZodiacLvcCommand.Create.output.Help") };
        var command = new Command("zodiac-lvc", CliHelp.Get("CLI.Help.ZodiacLvcCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output), token));
        });
        return command;
    }

    internal static int Execute(string input, string? outputDirectory, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var source = File.ReadAllBytes(input);
            var selected = ZodiacArchive.IsArchive(source.AsSpan())
                ? ZodiacArchive.GetFileList(source)
                    .Where(entry => entry.Name.EndsWith(".lvc", StringComparison.OrdinalIgnoreCase)).ToList()
                : [new ArchiveEntry { Name = Path.GetFileName(input), Offset = 0, Size = source.Length }];
            if (selected.Count == 0)
            {
                throw new InvalidDataException("The Zodiac container has no LVC members");
            }

            var outputRoot = Path.GetFullPath(outputDirectory ?? Path.Combine(
                "TestOutput", Path.GetFileNameWithoutExtension(input) + "-lvc"));
            var outputs = new List<(string Path, byte[] Data, ManifestEntry Manifest)>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in selected)
            {
                token.ThrowIfCancellationRequested();
                var encoded = source.AsSpan((int)entry.Offset, (int)entry.Size);
                var decoded = ZodiacLvc.Decompress(encoded, token);
                var outputName = Path.ChangeExtension(entry.FullName, ".bin");
                var outputPath =
                    ArchiveExtractionPath.GetContainedPath(outputRoot, outputName, "Zodiac decoded resource");
                if (!paths.Add(outputPath))
                {
                    throw new InvalidDataException("LVC members resolve to the same output filename");
                }

                SourceSafeOutputFile.RejectSourceAliases(outputPath, input);
                outputs.Add((outputPath, decoded, new ManifestEntry(entry.FullName, entry.Offset, entry.Size,
                    Convert.ToHexStringLower(SHA256.HashData(encoded)), outputName, decoded.Length,
                    Convert.ToHexStringLower(SHA256.HashData(decoded)))));
            }

            var manifestPath = Path.Combine(outputRoot, "lvc-manifest.json");
            SourceSafeOutputFile.RejectSourceAliases(manifestPath, input);
            var manifest = BuildManifest(input, source, outputs.Select(output => output.Manifest));

            // Decode and preflight every member before touching any output path.
            foreach (var output in outputs)
            {
                token.ThrowIfCancellationRequested();
                SourceSafeOutputFile.WriteTransactionally(output.Path, [input],
                    temporary => File.WriteAllBytes(temporary, output.Data), token);
            }

            SourceSafeOutputFile.WriteTransactionally(manifestPath, [input],
                temporary => File.WriteAllBytes(temporary, manifest), token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ZodiacLvc.Completed", outputs.Count, outputs.Sum(output => (long)output.Data.Length), Markup.Escape(outputRoot)));
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static byte[] BuildManifest(string input, byte[] source, IEnumerable<ManifestEntry> entries)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", 1);
            writer.WriteString("source", Path.GetFileName(input));
            writer.WriteString("sourceSha256", Convert.ToHexStringLower(SHA256.HashData(source)));
            writer.WriteString("codec", "Zodiac THPS4 LVC 0x70");
            writer.WriteStartArray("entries");
            foreach (var entry in entries)
            {
                writer.WriteStartObject();
                writer.WriteString("sourceName", entry.SourceName);
                writer.WriteNumber("sourceOffset", entry.SourceOffset);
                writer.WriteNumber("compressedBytes", entry.CompressedBytes);
                writer.WriteString("compressedSha256", entry.CompressedSha256);
                writer.WriteString("outputName", entry.OutputName);
                writer.WriteNumber("decodedBytes", entry.DecodedBytes);
                writer.WriteString("decodedSha256", entry.DecodedSha256);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private sealed record ManifestEntry(
        string SourceName,
        long SourceOffset,
        long CompressedBytes,
        string CompressedSha256,
        string OutputName,
        int DecodedBytes,
        string DecodedSha256);
}
