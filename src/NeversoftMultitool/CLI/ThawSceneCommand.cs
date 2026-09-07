using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class ThawSceneCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "THAW game.0 with every numeric companion and audited i.class alongside it" };
        var output = new Option<string>("-o", "--output")
        {
            Description = "Directory for authored level PNGs, sprite frame crops, original members and graph provenance",
            DefaultValueFactory = _ => "TestOutput/thaw-scene"
        };
        var language = new Option<int>("--language-code")
        {
            Description = "Native language selector 3–8 (7 selects members 10/11)", DefaultValueFactory = _ => 7
        };
        var time = new Option<int?>("--milliseconds")
        {
            Description = "Sample authored scene sprite actions at this signed millisecond time; default keeps serialized frames"
        };
        var command = new Command("thaw-scene", "Export THAW authored containers and sprite frame crops with exact draw metadata");
        command.Arguments.Add(input); command.Options.Add(output); command.Options.Add(language); command.Options.Add(time);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            result.GetValue(language), token, result.GetValue(time))));
        return command;
    }

    internal static int Execute(string input, string output, int languageCode = 7, CancellationToken token = default, int? milliseconds = null)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            input = Path.GetFullPath(input);
            var directory = Path.GetDirectoryName(input)!;
            var sources = SourceSafeOutputFile.PrepareSources(Directory.GetFiles(directory), token);
            var joined = JamdatArchive.ReadData(input);
            var bundle = ThawGraphBundleFile.Parse(joined, ReadLoader(Path.Combine(directory, "i.class")), languageCode, token);
            var callerHashes = milliseconds.HasValue ? ThawAnimationCommand.ReadAuditedSources(directory, bundle.Profile, token) : null;
            var animation = milliseconds.HasValue ? ThawSceneAnimationFile.Parse(bundle, token) : null;
            var sprites = ThawSpriteFile.Parse(bundle, token);
            var assetGraph = new ThawAssetGraph(bundle.Graphs);
            long pixels = sprites.Banks.Sum(bank => bank.Frames.Sum(frame => (long)frame.Width * frame.Height));
            foreach (var member in new[] { 25, 27, 29 })
            {
                var graph = bundle.Graphs[member];
                var root = new ThawGraphNodeBinding(graph.RootMemberIndices[0] ?? member,
                    graph.Roots[0] ?? throw new InvalidDataException("THAW level root is absent."));
                var width = assetGraph.Value(root, "m.bB"); var height = assetGraph.Value(root, "m.aQ");
                if (width <= 0 || height <= 0) throw new InvalidDataException("THAW authored level has an empty viewport.");
                pixels += (long)width * height;
            }
            if (pixels > 16 * 1024 * 1024) throw new InvalidDataException("THAW scene and sprite batch exceeds sixteen megapixels before rendering.");
            var outputs = new List<(string Path, Action<string> Write)>();
            var entries = JamdatArchive.GetFileList(joined);
            var originals = new List<ThawSceneOriginal>();
            long jsonBytes = 0;
            for (var member = 0; member < bundle.Graphs.Count; member++)
            {
                token.ThrowIfCancellationRequested();
                var entry = entries[member];
                var bytes = joined.AsSpan((int)entry.Offset, (int)entry.Size).ToArray();
                var rawName = $"original/member_{member:D3}.bin";
                var graphName = $"original/member_{member:D3}.json";
                outputs.Add((Path.Combine(output, rawName), path => File.WriteAllBytes(path, bytes)));
                PlanJson(graphName, JsonSerializer.SerializeToUtf8Bytes(bundle.Graphs[member], ThawSceneJsonContext.Default.ThawGraphFile));
                originals.Add(new(member, entry.Offset, entry.Size, Hash(bytes), rawName, graphName));
            }
            var banks = new List<ThawSceneSpriteExport>();
            foreach (var bank in sprites.Banks)
            {
                token.ThrowIfCancellationRequested();
                var frames = new List<ThawSceneFrameExport>();
                foreach (var frame in bank.Frames)
                {
                    var data = sprites.RenderFrame(bank.Binding, frame.Index, token);
                    var name = frame.Empty ? null : $"sprites/member_{bank.Binding.MemberIndex:D3}_node_{bank.Binding.NodeIndex:D5}/frame_{frame.Index:D5}.png";
                    if (name != null)
                        outputs.Add((Path.Combine(output, name), path => ImageWriter.WritePng(path, frame.Width, frame.Height, data)));
                    frames.Add(new(frame, name, Hash(data)));
                }
                banks.Add(new(bank.Binding, bank.Table, bank.Image, frames));
            }
            var scenes = new List<ThawSceneExport>();
            var clockSamples = new List<ThawSceneClockSample>();
            foreach (var member in new[] { 25, 27, 29 })
            {
                ThawSceneView view;
                if (animation != null)
                {
                    var timed = animation.Render(member, milliseconds!.Value, token);
                    clockSamples.Add(timed.Timing); view = timed.View;
                }
                else view = ThawSceneRenderer.Render(bundle, member, token);
                var name = $"scenes/member_{member:D3}.png";
                outputs.Add((Path.Combine(output, name), path => ImageWriter.WritePng(path, view.Viewport.Width, view.Viewport.Height, view.Pixels)));
                scenes.Add(new(member, name, Hash(view.Pixels), view));
            }
            const string defaultLimitations = "Scenes use each authored root rectangle before actions, with transparent uncovered pixels. Ordered visible child draws retain native short coordinates, container clips, image repetition and sprite crop offsets. Sprite PNGs contain source crops; draw offsets and logical dimensions remain separate. Empty frames remain explicit without a PNG. No animation clock, gameplay camera, runtime reparenting, action/layout mutations or physics is inferred. Every original member and complete source-bound graph is preserved alongside the rendered assets.";
            const string timedLimitations = "Scenes use each authored root rectangle with its source clock sampled at the requested signed millisecond time. Only audited zero-origin, unpaused, normal-speed clocks and absolute sprite-frame actions are applied in source child order. A scene without an authored clock retains its serialized frames. Original members, graph fields, placements and sprite banks remain unchanged; selected frame crops and timing provenance are explicit. Empty frames remain explicit without a PNG. Gameplay camera, runtime reparenting, visibility/layout mutations, skater placement and physics are not inferred.";
            var timing = animation == null ? null : new ThawSceneTimingExport(milliseconds!.Value, callerHashes!, animation.Clocks, animation.Tables, clockSamples);
            PlanJson("scene.json", JsonSerializer.SerializeToUtf8Bytes(new ThawSceneManifest(input, Hash(joined),
                bundle.Profile, bundle.LoaderSha256, bundle.LanguageCode, bundle.ResourceKeys, originals, banks, scenes,
                animation == null ? defaultLimitations : timedLimitations, timing),
                ThawSceneJsonContext.Default.ThawSceneManifest));
            foreach (var item in outputs) { token.ThrowIfCancellationRequested(); sources.RejectAliases(item.Path); }
            foreach (var item in outputs) SourceSafeOutputFile.WriteTransactionally(item.Path, sources, item.Write, token);
            AnsiConsole.MarkupLine($"Exported [green]{scenes.Count}[/] authored THAW scenes and [green]{banks.Sum(bank => bank.Frames.Count)}[/] sprite frames in [green]{banks.Count}[/] banks; {banks.Sum(bank => bank.Frames.Count(frame => frame.Frame.Empty))} empty frames retained in metadata.");
            return 0;

            void PlanJson(string name, byte[] data)
            {
                jsonBytes += data.Length;
                if (jsonBytes > 64 * 1024 * 1024) throw new InvalidDataException("THAW scene JSON exceeds 64 MiB.");
                outputs.Add((Path.Combine(output, name), path => File.WriteAllBytes(path, data)));
            }
        }
        catch (OperationCanceledException) { return 1; }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or
                                            ArgumentException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine($"[red]THAW scene export failed:[/] {Markup.Escape(exception.Message)}");
            return 1;
        }
    }

    private static byte[] ReadLoader(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 1024 * 1024) throw new InvalidDataException("THAW loader exceeds one MiB.");
        var data = new byte[checked((int)stream.Length)]; stream.ReadExactly(data);
        if (stream.ReadByte() != -1) throw new InvalidDataException("THAW loader changed while reading.");
        return data;
    }

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}

internal sealed record ThawSceneOriginal(int MemberIndex, long Offset, long Size, string Sha256, string OriginalFile, string GraphFile);
internal sealed record ThawSceneFrameExport(ThawSpriteFrame Frame, string? Png, string RgbaSha256);
internal sealed record ThawSceneSpriteExport(ThawGraphNodeBinding Binding, ThawGraphNodeBinding Table,
    ThawGraphNodeBinding Image, IReadOnlyList<ThawSceneFrameExport> Frames);
internal sealed record ThawSceneExport(int MemberIndex, string Png, string RgbaSha256, ThawSceneView View);
internal sealed record ThawSceneTimingExport(int Milliseconds, IReadOnlyDictionary<string, string> CallerSha256,
    IReadOnlyList<ThawSceneClock> Clocks, IReadOnlyList<ThawAnimationTable> Tables, IReadOnlyList<ThawSceneClockSample> Samples);
internal sealed record ThawSceneManifest(string Source, string JoinedSha256, string Profile, string LoaderSha256,
    int LanguageCode, IReadOnlyList<int?> ResourceKeys, IReadOnlyList<ThawSceneOriginal> Originals,
    IReadOnlyList<ThawSceneSpriteExport> SpriteBanks, IReadOnlyList<ThawSceneExport> Scenes, string Limitations,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThawSceneTimingExport? Timing = null);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThawSceneManifest))]
[JsonSerializable(typeof(ThawGraphFile))]
[JsonSerializable(typeof(ThawSceneAnimationFile))]
internal sealed partial class ThawSceneJsonContext : JsonSerializerContext
{
}
