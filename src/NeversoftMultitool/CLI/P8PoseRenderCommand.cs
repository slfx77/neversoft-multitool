using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class P8PoseRenderCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.P8PoseRenderCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output") { DefaultValueFactory = _ => "TestOutput/p8-pose-render" };
        var clip = new Option<int>("--clip")
        { DefaultValueFactory = _ => 3, Description = CliHelp.Get("CLI.Help.P8PoseRenderCommand.Create.clip.Help") };
        var phase = new Option<int>("--phase")
        { Description = CliHelp.Get("CLI.Help.P8PoseRenderCommand.Create.phase.Help") };
        var mirror = new Option<bool>("--mirror")
        { Description = CliHelp.Get("CLI.Help.P8PoseRenderCommand.Create.mirror.Help") };
        var viewport = new Option<bool>("--viewport")
        { Description = CliHelp.Get("CLI.Help.P8PoseRenderCommand.Create.viewport.Help") };
        var playerX = new Option<int>("--player-x") { Description = CliHelp.Get("CLI.Help.P8PoseRenderCommand.Create.playerX.Help") };
        var playerY = new Option<int>("--player-y") { Description = CliHelp.Get("CLI.Help.P8PoseRenderCommand.Create.playerY.Help") };
        var cameraX = new Option<int>("--camera-x") { Description = CliHelp.Get("CLI.Help.P8PoseRenderCommand.Create.cameraX.Help") };
        var cameraY = new Option<int>("--camera-y") { Description = CliHelp.Get("CLI.Help.P8PoseRenderCommand.Create.cameraY.Help") };
        var command = new Command("p8-pose-render",
            CliHelp.Get("CLI.Help.P8PoseRenderCommand.Create.command.Help"));
        command.Arguments.Add(input);
        foreach (var option in new Option[]
                     { output, clip, phase, mirror, viewport, playerX, playerY, cameraX, cameraY })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            new P8PoseRenderRequest(result.GetValue(clip), result.GetValue(phase), result.GetValue(mirror),
                result.GetValue(viewport),
                result.GetValue(playerX), result.GetValue(playerY), result.GetValue(cameraX), result.GetValue(cameraY)),
            token));
        });
        return command;
    }

    internal static int Execute(string input, string output, P8PoseRenderRequest request,
        CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var file = P8PoseAssemblyFile.Read(input, token);
            var plan = P8PoseAssemblyRenderer.Plan(file, request, token);
            var pngPath = Path.Combine(output, "pose.png");
            var jsonPath = Path.Combine(output, "pose.json");
            var sources = PrepareSources(input, token);
            sources.RejectAliases(pngPath);
            sources.RejectAliases(jsonPath);
            var pixels = P8PoseAssemblyRenderer.Render(plan, token);
            var clip = file.Poses.Clips.Single(item => item.Offset == plan.Pose.ClipOffset);
            using var original = File.OpenRead(input);
            var manifest = new P8PoseRenderManifest(Path.GetFullPath(input),
                Convert.ToHexStringLower(SHA256.HashData(original)),
                file.PoseProfile, file.Profile, file.Resources, file.Poses.JointDefinitions,
                file.Poses.Poses[clip.Keys[plan.Pose.FirstKeyIndex].Pose],
                file.Poses.Poses[clip.Keys[plan.Pose.NextKeyIndex].Pose],
                clip, file.Body, plan, Convert.ToHexStringLower(SHA256.HashData(pixels)),
                [
                    "Selected mode-0/2 clip phase with native Java integer arithmetic; joint coordinates have eight fractional bits.",
                    "Source key order, selector branches, component order and nearest-variant ties are preserved. Undefined selected intervals and unverified mode 1 reject.",
                    "Player/path and camera state are explicit source world coordinates. The tool does not advance the path clock, simulate gameplay or add a backdrop/HUD.",
                    "The transparent image uses source projection scale and content bounds unless the authored viewport is selected. View X/Y retain its original canvas position.",
                    "All thirteen original resource hashes/routes and exact class/evaluator/component/cache/trigonometry profiles are recorded. Body asset file names identify p8-sprites exports; this command writes pose.png and pose.json.",
                    "Cached-sheet palette-zero padding and logical-height clipping are preserved. All imported alternate-plane body groups are authored empty."
                ]);
            using var json = new ManifestStream(token);
            JsonSerializer.Serialize(json, manifest, P8PoseRenderJsonContext.Default.P8PoseRenderManifest);
            token.ThrowIfCancellationRequested();
            // Complete image, JSON and both alias checks exist before either output is installed.
            sources.RejectAliases(pngPath);
            sources.RejectAliases(jsonPath);
            SourceSafeOutputFile.WriteTransactionally(pngPath, sources,
                temporary => ImageWriter.WritePng(temporary, plan.View.Width, plan.View.Height, pixels), token);
            SourceSafeOutputFile.WriteTransactionally(jsonPath, sources, temporary =>
            {
                using var destination = File.Create(temporary);
                json.Position = 0;
                json.CopyTo(destination);
            }, token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.P8PoseRender.Completed", request.ClipId, plan.Pose.Phase, plan.View.Width, plan.View.Height));
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.P8PoseRender.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static SourceSafeOutputFile.PreparedSources PrepareSources(string input, CancellationToken token)
    {
        var fullInput = Path.GetFullPath(input);
        var originals =
            new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                { fullInput };
        long total = 0;
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(fullInput)!, "*",
                     SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            originals.Add(path);
            total = checked(total + new FileInfo(path).Length);
            if (originals.Count > 4096 || total > 256L * 1024 * 1024)
            {
                throw new InvalidDataException("Adjacent P8 source inventory exceeds 4,096 files or 256 MiB.");
            }
        }

        return SourceSafeOutputFile.PrepareSources(originals, token);
    }

    private sealed class ManifestStream(CancellationToken token) : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            if (Length + buffer.Length > 32 * 1024 * 1024)
            {
                throw new InvalidDataException("Pose manifest exceeds 32 MiB.");
            }

            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            if (Length + count > 32 * 1024 * 1024)
            {
                throw new InvalidDataException("Pose manifest exceeds 32 MiB.");
            }

            base.Write(buffer, offset, count);
        }
    }
}
