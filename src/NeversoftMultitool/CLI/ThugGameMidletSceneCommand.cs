using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class ThugGameMidletSceneCommand
{
    private const string Coordinates =
        "Authored integer coordinates before runtime mutation. Object X/elevation/depth are Java l.b/c/d; extents are l.g/h/i. Definition source rectangles retain native clipping semantics. Metadata offsets are relative to the metadata body at outer-file offset 4; adjacency offsets are relative to the adjacency block. Background cumulative X resets when the segment layer changes and retains Java signed-int arithmetic.";

    private const string Limitations =
        "Static authored metadata and embedded images only; no rendered scene or gameplay simulation. State bits, flags, authored J/K and all draw-adjacency lists are preserved. Camera history, parallax state, runtime visibility, player insertion, generated shadows, collision and gameplay transitions remain unresolved. No FPS is assigned.";

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input")
        { Description = CliHelp.Get("CLI.Help.ThugGameMidletSceneCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.ThugGameMidletSceneCommand.Create.output.Help"),
            DefaultValueFactory = _ => "TestOutput/thug-gamemidlet-scene"
        };
        var command = new Command("thug-gamemidlet-scene",
            CliHelp.Get("CLI.Help.ThugGameMidletSceneCommand.Create.command.Help"));
        var render = new Option<bool>("--render")
        { Description = CliHelp.Get("CLI.Help.ThugGameMidletSceneCommand.Create.render.Help") };
        var width = new Option<int>("--canvas-width")
        { Description = CliHelp.Get("CLI.Help.ThugGameMidletSceneCommand.Create.width.Help"), DefaultValueFactory = _ => 128 };
        var height = new Option<int>("--canvas-height")
        { Description = CliHelp.Get("CLI.Help.ThugGameMidletSceneCommand.Create.height.Help"), DefaultValueFactory = _ => 160 };
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(render);
        command.Options.Add(width);
        command.Options.Add(height);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            token: token,
            render: result.GetValue(render), canvasWidth: result.GetValue(width), canvasHeight: result.GetValue(height)));
        });
        return command;
    }

    internal static int Execute(
        string input,
        string output,
        bool render = false,
        int canvasWidth = 128,
        int canvasHeight = 160,
        CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var isDirectory = Directory.Exists(input);
            if (!isDirectory && !File.Exists(input))
            {
                throw new FileNotFoundException("THUG GameMIDlet scene input was not found.", input);
            }

            var inputDirectory =
                isDirectory ? Path.GetFullPath(input) : Path.GetDirectoryName(Path.GetFullPath(input))!;
            var inputs = isDirectory
                ? Enumerable.Range(0, 7).Select(index => Path.Combine(inputDirectory, $"l{index}.bin")).ToArray()
                : [Path.GetFullPath(input)];
            var sources = SourceSafeOutputFile.PrepareSources(Directory.GetFiles(inputDirectory), token);
            byte[]? box = null, seq = null;
            if (render)
            {
                var boxPath = Path.Combine(inputDirectory, "s.box");
                var seqPath = Path.Combine(inputDirectory, "s.seq");
                if (new FileInfo(boxPath).Length != 321 || new FileInfo(seqPath).Length > 65536)
                {
                    throw new InvalidDataException(
                        "GameMIDlet viewport sprite companions exceed the verified format bounds.");
                }

                box = File.ReadAllBytes(boxPath);
                seq = File.ReadAllBytes(seqPath);
            }

            long inputBytes = 0;
            long decodedPixels = 0;
            long manifestBytes = 0;
            var outputs = new List<(string Path, Action<string> Write)>();
            var objectCount = 0;
            var segmentCount = 0;
            for (var index = 0; index < inputs.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                inputBytes += new FileInfo(inputs[index]).Length;
                if (inputBytes > 64 * 1024 * 1024)
                {
                    throw new InvalidDataException("THUG GameMIDlet scene input batch exceeds 64 MiB.");
                }

                var bytes = File.ReadAllBytes(inputs[index]);
                var scene = ThugGameMidletSceneFile.Parse(bytes);
                decodedPixels += scene.ResourceFile.Resources.Sum(resource => (long)resource.Width * resource.Height);
                if (decodedPixels > 16 * 1024 * 1024)
                {
                    throw new InvalidDataException("THUG GameMIDlet scene images exceed sixteen megapixels in total.");
                }

                var directory = isDirectory ? Path.Combine(output, $"level_{index:D2}") : output;
                var imageFiles = new Dictionary<int, string>();
                foreach (var resource in scene.ResourceFile.Resources)
                {
                    if (resource.Png == null)
                    {
                        continue;
                    }

                    var relative = "images/" + ThugGameMidletCommand.ResourceName(resource);
                    imageFiles.Add(resource.Index, relative);
                    outputs.Add((Path.Combine(directory, relative), path => File.WriteAllBytes(path, resource.Png)));
                }

                outputs.Add((Path.Combine(directory, "level_metadata.bin"),
                    path => File.WriteAllBytes(path, scene.ResourceFile.Metadata)));
                outputs.Add((Path.Combine(directory, "draw_adjacency.bin"),
                    path => File.WriteAllBytes(path, scene.AdjacencyBytes)));
                string? viewImage = null, viewManifest = null;
                if (render)
                {
                    var level = index;
                    if (!isDirectory)
                    {
                        var name = Path.GetFileNameWithoutExtension(inputs[index]);
                        if (name.Length != 2 || char.ToLowerInvariant(name[0]) != 'l' || name[1] is < '0' or > '6')
                        {
                            throw new InvalidDataException(
                                "A single rendered GameMIDlet level must retain its l0.bin–l6.bin filename.");
                        }

                        level = name[1] - '0';
                    }

                    var sprites = ThugGameMidletSpriteFile.Parse(box!, seq!, scene.ResourceFile);
                    var view = ThugGameMidletSceneRenderer.Render(scene, sprites, level, canvasWidth, canvasHeight);
                    viewImage = "scene_view.png";
                    viewManifest = "scene_view.json";
                    outputs.Add((Path.Combine(directory, viewImage),
                        path => ImageWriter.WritePng(path, view.Width, view.Height, view.Pixels)));
                    PlanJson(Path.Combine(directory, viewManifest), JsonSerializer.SerializeToUtf8Bytes(view,
                        ThugGameMidletSceneJsonContext.Default.ThugGameMidletSceneView));
                }

                var manifest = new ThugGameMidletSceneManifest(inputs[index],
                    Convert.ToHexStringLower(SHA256.HashData(bytes)),
                    scene, imageFiles, "level_metadata.bin", "draw_adjacency.bin", viewImage, viewManifest, Coordinates,
                    render
                        ? "Authored scene metadata and a defined initial-spawn snapshot. Snapshot state, ordered visible draws and limits are recorded in scene_view.json; full gameplay and camera history are not simulated."
                        : Limitations);
                var json = JsonSerializer.SerializeToUtf8Bytes(manifest,
                    ThugGameMidletSceneJsonContext.Default.ThugGameMidletSceneManifest);
                PlanJson(Path.Combine(directory, "scene.json"), json);
                objectCount += scene.Instances.Count;
                segmentCount += scene.Segments.Count;
            }

            // No artifact is installed until every input and every output
            // alias has passed, including a later level's metadata/JSON path.
            foreach (var item in outputs)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(item.Path);
            }

            foreach (var item in outputs)
            {
                SourceSafeOutputFile.WriteTransactionally(item.Path, sources, item.Write, token);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ThugGameMidletScene.Completed", inputs.Length, objectCount, segmentCount));
            return 0;

            void PlanJson(string path, byte[] json)
            {
                manifestBytes += json.Length;
                if (manifestBytes > 64 * 1024 * 1024)
                {
                    throw new InvalidDataException("THUG GameMIDlet scene JSON batch exceeds 64 MiB.");
                }

                outputs.Add((path, temporary => File.WriteAllBytes(temporary, json)));
            }
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException
                                       or ArgumentException or OverflowException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ThugGameMidletScene.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }
}
