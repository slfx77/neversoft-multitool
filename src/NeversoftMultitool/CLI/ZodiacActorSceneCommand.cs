using System.CommandLine;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports source-bound actor state as separate layers and an explicitly named raster preview.</summary>
public static class ZodiacActorSceneCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.input.Help") };
        var archive = new Argument<string>("archive") { Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.archive.Help") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.output.Help") };
        var level = new Option<int?>("--level") { Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.level.Help") };
        var mask = new Option<uint>("--start-mask")
        {
            DefaultValueFactory = _ => 1,
            Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.mask.Help")
        };
        var start = new Option<int?>("--start-index")
        { Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.start.Help") };
        var position = new Option<string?>("--position")
        { Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.position.Help") };
        var heading = new Option<int?>("--heading")
        { Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.heading.Help") };
        var frame = new Option<int>("--frame")
        { Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.frame.Help") };
        var outfit = new Option<int>("--outfit") { Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.outfit.Help") };
        var board = new Option<int>("--board") { Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.board.Help") };
        var state = new Option<int>("--actor-state")
        {
            Description =
                CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.state.Help")
        };
        var gates = new Option<string?>("--gates")
        { Description = CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.gates.Help") };
        var command = new Command("zodiac-actor-scene",
            CliHelp.Get("CLI.Help.ZodiacActorSceneCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Arguments.Add(archive);
        foreach (var option in new Option[]
                     { output, level, mask, start, position, heading, frame, outfit, board, state, gates })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(archive)!,
            result.GetValue(output), result.GetValue(level), result.GetValue(mask), result.GetValue(start),
            result.GetValue(position), result.GetValue(heading), result.GetValue(frame), result.GetValue(outfit),
            result.GetValue(board), result.GetValue(state), result.GetValue(gates), token));
        });
        return command;
    }

    internal static int Execute(string input, string archive, string? outputDirectory, int? level = null,
        uint startMask = 1, int? startIndex = null, string? rawPosition = null, int? heading = null, int frame = 0,
        int outfit = 0, int board = 0, int actorState = 0, string? rawGates = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (heading is < 0 or > 255 || actorState is < 0 or > 255)
            {
                throw new ArgumentException("Heading and actor-state values must fit one unsigned byte");
            }

            if ((rawPosition != null || startIndex != null) && level == null)
            {
                throw new ArgumentException("Explicit position or start index requires --level");
            }

            var position = ParsePosition(rawPosition);
            var overrides = ParseGates(rawGates);
            using var prcStream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archiveStream = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
            var prcBytes = ZodiacNativeCommand.ReadSnapshot(prcStream, 16 * 1024 * 1024, token);
            var archiveBytes = ZodiacNativeCommand.ReadSnapshot(archiveStream, 128 * 1024 * 1024, token);
            var assets = ZodiacActorScene.Load(prcBytes, archiveBytes, token);
            var protectedSources = SourceSafeOutputFile.PrepareSources(CollectSources([input, archive], token), token);
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "zodiac-actor-scene"));
            var levels = level is { } selected ? new[] { selected } : new[] { 0, 1, 2, 3, 4, 5, 6, 8 };
            // All state/geometry/mask validation happens before any output is written.
            var actors = levels.Select(index => assets.Render(new ZodiacActorScene.Options(index, startMask, startIndex,
                    position,
                    heading is { } h ? (byte)h : null, frame, outfit, board, (byte)actorState, overrides),
                token)).ToArray();
            var outputs = new List<(string Path, Func<byte[]> Content)>();
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Add("model_00.s3d", assets.ReadModelPayload);
            Add("texture.png", () => ImageWriter.WritePngToMemory(64, 64, actors[0].TextureRgba));
            foreach (var actor in actors)
            {
                var name = actor.Metadata.Name;
                Add(name + "/actor.png", () => ImageWriter.WritePngToMemory(64, 64, actor.ActorRgba));
                Add(name + "/actor-visible.png", () => ImageWriter.WritePngToMemory(64, 64, actor.VisibleActorRgba));
                Add(name + "/occlusion.png", () =>
                {
                    var pixels = new byte[4096 * 4];
                    for (var i = 0; i < actor.Mask.Length; i++)
                    {
                        pixels.AsSpan(i * 4, 4).Fill(actor.Mask[i]);
                    }

                    return ImageWriter.WritePngToMemory(64, 64, pixels);
                });
                Add(name + "/background.png", () =>
                {
                    var image = assets.RenderBackground(actor.Metadata.Level, token);
                    return ImageWriter.WritePngToMemory(image.Width, image.Height, image.Rgba);
                });
                Add(name + "/composite.png", () =>
                {
                    var image = assets.RenderBackground(actor.Metadata.Level, token);
                    return ImageWriter.WritePngToMemory(image.Width, image.Height,
                        ZodiacActorScene.Composite(image.Width, image.Height, image.Rgba, actor, token));
                });
            }

            var manifest = new Manifest(1, new SourceFile(Path.GetFileName(input), Hash(prcBytes), prcBytes.Length),
                new SourceFile(Path.GetFileName(archive), Hash(archiveBytes), archiveBytes.Length),
                ZodiacNativeData.SupportedArmSha256,
                assets.ModelSha256, assets.TextureBankSha256, ZodiacActorScene.RasterPolicy,
                ZodiacActorScene.OrientationPolicy, ZodiacActorScene.Limitations,
                levels.Select(index =>
                {
                    var scene = assets.Scene(index);
                    return new SceneSource(scene.Projection.Name, scene.Entry.FullName, scene.Entry.Offset,
                        scene.Entry.Size, Hash(scene.Scene.Data));
                }).ToArray(), actors.Select(actor => actor.Metadata).ToArray());
            Add("zodiac-actor-scene-manifest.json",
                () => JsonSerializer.SerializeToUtf8Bytes(manifest, ZodiacActorSceneJsonContext.Default.Manifest));
            PublishOutputs(outputs, protectedSources, token);
            var unavailable = actors.Count(actor =>
                actor.Metadata.Occlusion.Status.StartsWith("unavailable", StringComparison.Ordinal));
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ZodiacActorScene.Completed", actors.Length, Markup.Escape(root)));
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ZodiacActorScene.Guidance", frame, unavailable));
            return 0;

            void Add(string relative, Func<byte[]> content)
            {
                var path = ArchiveExtractionPath.GetContainedPath(root, relative, "Zodiac actor scene");
                if (!unique.Add(path))
                {
                    throw new InvalidDataException("Duplicate Zodiac actor output path");
                }

                protectedSources.RejectAliases(path);
                outputs.Add((path, content));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    internal static void PublishOutputs(IReadOnlyList<(string Path, Func<byte[]> Content)> planned,
        SourceSafeOutputFile.PreparedSources sources, CancellationToken token, long maximumBytes = 512L * 1024 * 1024)
    {
        var materialized = new List<(string Path, byte[] Content)>();
        long total = 0;
        foreach (var output in planned)
        {
            token.ThrowIfCancellationRequested();
            var content = output.Content();
            if (content.Length > maximumBytes - total)
            {
                throw new InvalidDataException("Zodiac export exceeds its materialized byte bound");
            }

            total += content.Length;
            materialized.Add((output.Path, content));
        }

        // Recheck the complete plan after potentially lengthy PNG/JSON work,
        // before publishing even the first file.
        foreach (var output in materialized)
        {
            token.ThrowIfCancellationRequested();
            sources.RejectAliases(output.Path);
        }

        foreach (var output in materialized)
        {
            token.ThrowIfCancellationRequested();
            SourceSafeOutputFile.WriteTransactionally(output.Path, sources,
                temporary => File.WriteAllBytes(temporary, output.Content), token);
        }
    }

    internal static ZodiacNativeData.Point? ParsePosition(string? value)
    {
        if (value == null)
        {
            return null;
        }

        var fields = value.Split(',');
        if (fields.Length != 3)
        {
            throw new ArgumentException("Explicit position must contain exactly X,Y,Z");
        }

        var coordinates = fields.Select(field =>
            int.TryParse(field, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                ? number
                : throw new ArgumentException("Position coordinates must be signed 32-bit integers")).ToArray();
        return new ZodiacNativeData.Point(coordinates[0], coordinates[1], coordinates[2]);
    }

    internal static IReadOnlyDictionary<int, byte> ParseGates(string? value)
    {
        var result = new Dictionary<int, byte>();
        if (value == null)
        {
            return result;
        }

        foreach (var field in value.Split(','))
        {
            var pair = field.Split('=');
            if (pair.Length != 2 || !int.TryParse(pair[0], NumberStyles.Integer, CultureInfo.InvariantCulture,
                                     out var index)
                                 || (uint)index >= 32 || !byte.TryParse(pair[1], NumberStyles.Integer,
                                     CultureInfo.InvariantCulture, out var enabled)
                                 || enabled > 1 || !result.TryAdd(index, enabled))
            {
                throw new ArgumentException(
                    "Gate overrides require unique index=value pairs, indices 0..31 and values 0 or 1");
            }
        }

        return result;
    }

    private static string[] CollectSources(IEnumerable<string> selected, CancellationToken token)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        foreach (var directory in selected.Select(path => Path.GetDirectoryName(Path.GetFullPath(path))!)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                if (!files.Add(path))
                {
                    continue;
                }

                bytes += new FileInfo(path).Length;
                if (files.Count > 16384 || bytes > 512L * 1024 * 1024)
                {
                    throw new InvalidDataException("Zodiac adjacent original inventory exceeds 16,384 files or 512 MiB");
                }
            }
        }

        return files.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    internal sealed record SourceFile(string Name, string Sha256, int Bytes);

    internal sealed record SceneSource(string Name, string Member, long Offset, long StoredBytes, string DecodedSha256);

    internal sealed record Manifest(
        int SchemaVersion,
        SourceFile Prc,
        SourceFile Archive,
        string ArmSha256,
        string ModelSha256,
        string TextureBankSha256,
        string RasterPolicy,
        string OrientationPolicy,
        string Limitations,
        SceneSource[] Scenes,
        ZodiacActorScene.Metadata[] Actors);
}
