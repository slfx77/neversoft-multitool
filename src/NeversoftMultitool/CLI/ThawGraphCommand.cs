using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class ThawGraphCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input")
        { Description = "THAW J2ME game.0 with every numeric companion alongside it" };
        var output = new Option<string>("-o", "--output")
        {
            Description = "Output directory for original members, graph provenance and supported PNG/media payloads",
            DefaultValueFactory = _ => "TestOutput/thaw-graph"
        };
        var resolve = new Option<bool>("--resolve")
        { Description = "Resolve exact external root tables using the adjacent audited i.class profile" };
        var language = new Option<int>("--language-code")
        {
            Description = "Native language selector 3–8 for resolved tables (7 selects members 10/11)",
            DefaultValueFactory = _ => 7
        };
        var command = new Command("thaw-graph",
            "Export supported THAW J2ME graphs and retain explicit unresolved-member reports");
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(resolve);
        command.Options.Add(language);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            token: token, resolve: result.GetValue(resolve), languageCode: result.GetValue(language))));
        return command;
    }

    internal static int Execute(
        string input,
        string output,
        bool resolve = false,
        int languageCode = 7,
        CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            input = Path.GetFullPath(input);
            var sources = SourceSafeOutputFile.PrepareSources(Directory.GetFiles(Path.GetDirectoryName(input)!), token);
            var joined = JamdatArchive.ReadData(input);
            var entries = JamdatArchive.GetFileList(joined);
            if (!resolve && languageCode != 7)
            {
                throw new ArgumentException("--language-code requires --resolve.");
            }

            var resolved = resolve
                ? ThawGraphBundleFile.Parse(joined,
                    ReadLoader(Path.Combine(Path.GetDirectoryName(input)!, "i.class")), languageCode, token)
                : null;
            var summaries = new List<ThawGraphMemberSummary>();
            var outputs = new List<(string Path, Action<string> Write)>();
            long jsonBytes = 0, pixels = 0, pngBytes = 0, integerElements = 0;
            var images = 0;
            var media = 0;
            for (var index = 0; index < entries.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var entry = entries[index];
                var bytes = joined.AsSpan(checked((int)entry.Offset), checked((int)entry.Size)).ToArray();
                var graph = resolved?.Graphs[index] ?? ThawGraphFile.Parse(bytes);
                integerElements += graph.Nodes.Sum(node => (long)(node.IntegerValues?.Length ?? 0));
                if (integerElements > ThawGraphFile.MaximumIntegerElements)
                {
                    throw new InvalidDataException("THAW graph batch exceeds the aggregate integer-element budget.");
                }

                var directory = Path.Combine(output, $"member_{index:D3}");
                const string originalFile = "original.bin";
                outputs.Add((Path.Combine(directory, originalFile), path => File.WriteAllBytes(path, bytes)));
                var files = new Dictionary<int, string>();
                // Partial graphs retain their raw member and decoded provenance;
                // no asset from an incomplete member is presented as complete.
                if (graph.Complete)
                {
                    foreach (var node in graph.Nodes)
                    {
                        string? name = null;
                        byte[]? data = null;
                        if (node.Png != null)
                        {
                            pixels += (long)node.Width * node.Height;
                            if (pixels > 16 * 1024 * 1024)
                            {
                                throw new InvalidDataException("THAW graph batch exceeds sixteen megapixels.");
                            }

                            pngBytes += node.Png.Length;
                            if (pngBytes > 64 * 1024 * 1024)
                            {
                                throw new InvalidDataException("THAW graph PNG output exceeds 64 MiB.");
                            }

                            name = $"node_{node.Index:D5}.png";
                            data = node.Png;
                            images++;
                        }
                        else if (node.Bytes != null)
                        {
                            var extension = node.PayloadKind == "SMF MIDI" ? ".mid" : ".bin";
                            name = $"node_{node.Index:D5}{extension}";
                            data = node.Bytes;
                            if (node.Type == 12)
                            {
                                media++;
                            }
                        }

                        if (name == null || data == null)
                        {
                            continue;
                        }

                        files.Add(node.Index, name);
                        outputs.Add((Path.Combine(directory, name), path => File.WriteAllBytes(path, data)));
                    }
                }

                var summary = new ThawGraphMemberSummary(index, entry.Offset, entry.Size,
                    Convert.ToHexStringLower(SHA256.HashData(bytes)), graph.Complete,
                    graph.UnsupportedReason, graph.DeclaredRoots, graph.DeclaredNodes,
                    $"member_{index:D3}/{originalFile}", $"member_{index:D3}/graph.json");
                summaries.Add(summary);
                PlanJson(Path.Combine(directory, "graph.json"), JsonSerializer.SerializeToUtf8Bytes(
                    new ThawGraphMemberManifest(summary, graph, files,
                        "Offsets are relative to this original member. Null member IDs mean this member; external bindings name an explicit member and its local allocation slot. Ordered external tables list root bindings separately from allocated nodes. Ordered references retain their serialized tags. Dependency metadata is not resolved member identity. Raw byte strings and media payloads remain exact; SMF recognition validates header/track container bounds, not MIDI event playback. No scene, sprite timing or gameplay behavior is inferred."),
                    ThawGraphJsonContext.Default.ThawGraphMemberManifest));
            }

            PlanJson(Path.Combine(output, "bundle.json"), JsonSerializer.SerializeToUtf8Bytes(
                new ThawGraphBundleManifest(input, Convert.ToHexStringLower(SHA256.HashData(joined)), joined.Length,
                    summaries,
                    "Every original member is preserved. Assets are emitted only for graphs whose root/node counts and EOF close exactly. Unsupported members are listed explicitly; graph closure is partial engine support and does not imply scene or animation rendering.",
                    resolved?.Profile, resolved?.LoaderSha256, resolved?.LanguageCode, resolved?.ResourceKeys),
                ThawGraphJsonContext.Default.ThawGraphBundleManifest));
            foreach (var item in outputs)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(item.Path);
            }

            foreach (var item in outputs)
            {
                SourceSafeOutputFile.WriteTransactionally(item.Path, sources, item.Write, token);
            }

            var supported = summaries.Count(item => item.Complete);
            AnsiConsole.MarkupLine(
                $"Exported [green]{supported}[/]/{entries.Count} complete THAW graphs, [green]{images}[/] PNGs and [green]{media}[/] media payloads. Preserved all members; [yellow]{entries.Count - supported}[/] unresolved members are recorded in bundle.json.");
            return 0;

            void PlanJson(string path, byte[] json)
            {
                jsonBytes += json.Length;
                if (jsonBytes > 64 * 1024 * 1024)
                {
                    throw new InvalidDataException("THAW graph JSON exceeds 64 MiB.");
                }

                outputs.Add((path, temporary => File.WriteAllBytes(temporary, json)));
            }
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine($"[red]THAW graph export failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static byte[] ReadLoader(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 1024 * 1024)
        {
            throw new InvalidDataException("THAW loader class exceeds one MiB.");
        }

        var data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        if (stream.ReadByte() != -1)
        {
            throw new InvalidDataException("THAW loader class changed while reading.");
        }

        return data;
    }
}
