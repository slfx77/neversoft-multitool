using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class Thps4J2MeSceneCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input")
        { Description = CliHelp.Get("CLI.Help.Thps4J2MeSceneCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/thps4-j2me-scene",
            Description = CliHelp.Get("CLI.Help.Thps4J2MeSceneCommand.Create.output.Help")
        };
        var scene = new Option<int?>("--scene") { Description = CliHelp.Get("CLI.Help.Thps4J2MeSceneCommand.Create.scene.Help") };
        var facing = new Option<int>("--facing")
        { DefaultValueFactory = _ => 1, Description = CliHelp.Get("CLI.Help.Thps4J2MeSceneCommand.Create.facing.Help") };
        var sequence = new Option<int>("--sequence")
        { DefaultValueFactory = _ => 1, Description = CliHelp.Get("CLI.Help.Thps4J2MeSceneCommand.Create.sequence.Help") };
        var step = new Option<int>("--step")
        {
            DefaultValueFactory = _ => 0,
            Description = CliHelp.Get("CLI.Help.Thps4J2MeSceneCommand.Create.step.Help")
        };
        var command = new Command("thps4-j2me-scene",
            CliHelp.Get("CLI.Help.Thps4J2MeSceneCommand.Create.command.Help"));
        command.Arguments.Add(input);
        foreach (var option in new Option[] { output, scene, facing, sequence, step })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            result.GetValue(scene), result.GetValue(facing), result.GetValue(sequence), result.GetValue(step), token));
        });
        return command;
    }

    internal static int Execute(string input, string output, int? sceneIndex = null, int facing = 1,
        int sequence = 1, int step = 0, CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(input);
            using var jar = File.Exists(path) && Path.GetExtension(path).Equals(".jar", StringComparison.OrdinalIgnoreCase)
                ? JarArchiveFileSystem.Open(path)
                : null;
            var inventory = ReadInventory(path, jar).Take(513).ToArray();
            if (inventory.Length > 512 || inventory.Sum(member => member.Size) > 64 * 1024 * 1024)
            {
                throw new InvalidDataException("THPS4 scene source batch exceeds 512 files or 64 MiB.");
            }
            Array.Sort(inventory, (a, b) => string.CompareOrdinal(a.Name, b.Name));
            var protectedSources = SourceSafeOutputFile.PrepareSources(jar is null
                ? inventory.Select(member => member.Source.FileSystemPath)
                : [path], token);
            var resources = inventory.Where(member => !member.Name.Contains('/'))
                .ToDictionary(member => member.Name, member => member.Source, StringComparer.OrdinalIgnoreCase);
            var file = Thps4J2MeSceneFile.Read(resources, token);
            var indices = sceneIndex.HasValue ? new[] { sceneIndex.Value } : [0, 1];
            var previews = indices.Select(index => file.Render(index, facing, sequence, step, token)).ToArray();
            var outputs = new List<(string Path, byte[] Data)>();
            foreach (var preview in previews)
            {
                var name = Thps4J2MeSceneFile.BackgroundNames[preview.SceneIndex];
                foreach (var (layer, pixels) in new[]
                         {
                             ("background", preview.Background), ("rider", preview.Rider), ("scene", preview.Composite)
                         })
                {
                    outputs.Add((Path.Combine(output, name, layer + ".png"), ImageWriter.WritePngToMemory(
                        Thps4J2MeSceneFile.Width, Thps4J2MeSceneFile.Height, pixels)));
                }
            }

            outputs.Add((Path.Combine(output, "scene.json"), Manifest(file, previews, inventory, token)));
            // Protect all source companions, including unused special moves and HUD files.
            foreach (var item in outputs)
            {
                token.ThrowIfCancellationRequested();
                protectedSources.RejectAliases(item.Path);
            }

            foreach (var item in outputs)
            {
                SourceSafeOutputFile.WriteTransactionally(item.Path, protectedSources,
                    stage => File.WriteAllBytes(stage, item.Data), token);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Thps4J2MeScene.Completed", previews.Length));
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Thps4J2MeScene.Guidance"));
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException
                                       or ArgumentException or OverflowException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Thps4J2MeScene.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private sealed record SceneMember(string Name, long Size, AssetSource Source);

    private static IEnumerable<SceneMember> ReadInventory(string path, JarArchiveFileSystem? jar)
    {
        if (jar is not null)
        {
            var backend = ArchiveAssetBackend.TryBorrowLegacy(jar) ??
                throw new InvalidDataException("The JAR archive could not be opened.");
            return jar.Entries.Select(entry => new SceneMember(entry.FullName.Replace('\\', '/'),
                entry.Size, new ArchiveAssetSource(backend, entry)));
        }
        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            throw new FileNotFoundException("Expected the THPS4 J2ME game JAR or Contents directory.", path);
        }
        return directory.EnumerateFiles("*", SearchOption.AllDirectories)
            .Select(file => new SceneMember(Path.GetRelativePath(path, file.FullName).Replace('\\', '/'),
                file.Length, new FileSystemAssetSource(file.FullName)));
    }

    private static byte[] Manifest(Thps4J2MeSceneFile file, Thps4J2MeScenePreview[] previews,
        SceneMember[] inventory, CancellationToken token)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("schemaVersion", 1);
            w.WriteString("format", "THPS4 J2ME Down2Mobile 1.0.0 authored scene");
            w.WriteNumber("width", Thps4J2MeSceneFile.Width);
            w.WriteNumber("height", Thps4J2MeSceneFile.Height);
            w.WriteString("coordinateEvidence",
                "c.l resets al/aV to 27*256,75*256. c.run uses (al>>8)-20,(aV>>8)-30; i adds BOX.x/y; the normal rider j instance adds (30,39), yielding (37,84)+BOX.x/y. Background is the native 176x208 image; device centering is excluded.");
            w.WriteString("timing",
                "i.a(sequence,loop) resets step zero. Caller-controlled forward/reverse stepping loops or clamps. The 40 ms loop sleep is not a fixed animation FPS.");
            w.WriteString("drawOrder",
                "d.a(Graphics,Image) restores old bounds in reverse instance order, then draws visible slots in increasing index order.");
            w.WriteString("limitations",
                "Shows the normal rider at the authored reset position. HUD and UI are listed with their constructor settings. The two background images include the environment and sky. The sprite command exports the special rider sequences.");
            Pair("resetWorld", Thps4J2MeSceneFile.ResetWorldX, Thps4J2MeSceneFile.ResetWorldY);
            Pair("resetFixedPoint", Thps4J2MeSceneFile.ResetWorldX << 8, Thps4J2MeSceneFile.ResetWorldY << 8);
            Pair("riderAnchorBeforeBox", Thps4J2MeSceneFile.RiderAnchorX, Thps4J2MeSceneFile.RiderAnchorY);
            w.WriteStartArray("verifiedInputs");
            foreach (var source in file.Sources)
            {
                w.WriteStartObject();
                w.WriteString("name", source.Name);
                w.WriteNumber("bytes", source.Bytes);
                w.WriteString("sha256", source.Sha256);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("sourceInventory");
            foreach (var member in inventory)
            {
                token.ThrowIfCancellationRequested();
                using var source = member.Source.OpenRead(token);
                w.WriteStartObject();
                w.WriteString("name", member.Name);
                w.WriteNumber("bytes", source.Length);
                w.WriteString("sha256", Convert.ToHexStringLower(SHA256.HashData(source)));
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("drawSlots");
            foreach (var slot in Thps4J2MeSceneFile.DrawSlots)
            {
                w.WriteStartObject();
                w.WriteNumber("index", slot.Index);
                w.WriteString("asset", slot.Asset);
                w.WriteString("role", slot.Role);
                w.WriteString("constructorX", slot.ConstructorX);
                w.WriteString("constructorY", slot.ConstructorY);
                w.WriteString("constructorFrame", slot.ConstructorFrame);
                w.WriteString("initialVisibility", slot.InitialVisibility);
                w.WriteString("selection", slot.Selection);
                w.WriteString("notes", slot.Notes);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("scenes");
            foreach (var preview in previews)
            {
                var name = Thps4J2MeSceneFile.BackgroundNames[preview.SceneIndex];
                w.WriteStartObject();
                w.WriteNumber("index", preview.SceneIndex);
                w.WriteString("backgroundSource", preview.BackgroundName);
                w.WriteString("riderSourceStem", preview.Facing == 0 ? "tl" : "tr");
                w.WriteNumber("drawSlot", preview.Facing);
                w.WriteNumber("facing", preview.Facing);
                w.WriteNumber("sequence", preview.Sequence);
                w.WriteNumber("step", preview.Step);
                w.WriteNumber("sprite", preview.SpriteIndex);
                w.WriteNumber("sheetSourceX", preview.SourceX);
                Pair("boxOffset", preview.BoxX, preview.BoxY);
                Pair("spriteSize", preview.SpriteWidth, preview.SpriteHeight);
                Pair("drawPosition", preview.DrawX, preview.DrawY);
                w.WriteStartArray("sequenceFrames");
                foreach (var frame in preview.SequenceFrames)
                {
                    w.WriteNumberValue(frame);
                }

                w.WriteEndArray();
                w.WriteStartArray("layers");
                foreach (var (layer, pixels) in new[]
                         {
                             ("background", preview.Background), ("rider", preview.Rider), ("scene", preview.Composite)
                         })
                {
                    w.WriteStartObject();
                    w.WriteString("name", layer);
                    w.WriteString("output", name + "/" + layer + ".png");
                    w.WriteString("rgbaSha256", Convert.ToHexStringLower(SHA256.HashData(pixels)));
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();

            void Pair(string name, int x, int y)
            {
                w.WriteStartArray(name);
                w.WriteNumberValue(x);
                w.WriteNumberValue(y);
                w.WriteEndArray();
            }
        }

        return stream.ToArray();
    }
}
