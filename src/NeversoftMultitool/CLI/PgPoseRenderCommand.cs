using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class PgPoseRenderCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.PgPoseRenderCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output") { DefaultValueFactory = _ => "TestOutput/pg-pose-render" };
        var clip = new Option<int>("--clip") { Description = CliHelp.Get("CLI.Help.PgPoseRenderCommand.Create.clip.Help") };
        var phase = new Option<int>("--phase")
        { Description = CliHelp.Get("CLI.Help.PgPoseRenderCommand.Create.phase.Help") };
        var mirror = new Option<bool>("--mirror")
        { Description = CliHelp.Get("CLI.Help.PgPoseRenderCommand.Create.mirror.Help") };
        var viewport = new Option<bool>("--viewport")
        { Description = CliHelp.Get("CLI.Help.PgPoseRenderCommand.Create.viewport.Help") };
        var x = new Option<int>("--player-x") { Description = CliHelp.Get("CLI.Help.PgPoseRenderCommand.Create.x.Help") };
        var y = new Option<int>("--player-y") { Description = CliHelp.Get("CLI.Help.PgPoseRenderCommand.Create.y.Help") };
        var cameraX = new Option<int>("--camera-x") { Description = CliHelp.Get("CLI.Help.PgPoseRenderCommand.Create.cameraX.Help") };
        var cameraY = new Option<int>("--camera-y") { Description = CliHelp.Get("CLI.Help.PgPoseRenderCommand.Create.cameraY.Help") };
        var command = new Command("pg-pose-render",
            CliHelp.Get("CLI.Help.PgPoseRenderCommand.Create.command.Help"));
        command.Arguments.Add(input);
        foreach (var option in new Option[] { output, clip, phase, mirror, viewport, x, y, cameraX, cameraY })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            new PgPoseState(result.GetValue(clip), result.GetValue(phase), result.GetValue(mirror), result.GetValue(x),
                result.GetValue(y),
                result.GetValue(cameraX), result.GetValue(cameraY)), result.GetValue(viewport), token));
        });
        return command;
    }

    internal static int Execute(string input, string output, PgPoseState state, bool nativeViewport = false,
        CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            using var original = OpenSource(input, out var sourceHash, token);
            var file = PgBodyFile.Read(input, token);
            var plan = PgPoseRenderer.Plan(file, state, nativeViewport, token);
            if (file.Data.Package != sourceHash)
            {
                throw new InvalidDataException("Held original and parsed body snapshots disagree.");
            }

            var pngPath = Path.Combine(output, "pose.png");
            var jsonPath = Path.Combine(output, "pose.json");
            var sources = PrepareSources(input, token);
            sources.RejectAliases(pngPath);
            sources.RejectAliases(jsonPath);
            var pixels = PgPoseRenderer.Render(plan, token);
            var encoded = ImageWriter.WritePngToMemory(plan.View.Width, plan.View.Height, pixels);
            token.ThrowIfCancellationRequested();
            var clip = file.Data.Clips.Single(item => item.Offset == plan.Pose.ClipOffset);
            var manifest = new PgPoseRenderManifest(1, Path.GetFullPath(input), file.Data.Package, file.Profile!,
                file.Data.Resources,
                file.Data.Joints, file.Data.Poses[clip.Keys[plan.Pose.FirstKeyIndex].Pose],
                file.Data.Poses[clip.Keys[plan.Pose.NextKeyIndex].Pose],
                clip, file.Data.Components, file.Data.Atlases, plan, Convert.ToHexStringLower(SHA256.HashData(pixels)),
                [
                    "Selected native mode-zero/two phase and authored component order, using PG integer rounding. Undefined intervals and unverified mode one reject.",
                    "Player/path and camera positions are explicit source world coordinates. Graph clocks, gameplay decisions, backdrop and HUD are separate from this selected body image.",
                    "The transparent image uses source projection and complete cell bounds unless the authored viewport is selected. View X/Y retain original canvas position.",
                    "Original resource hashes, offsets, pose codes, selection metrics, class/method identities and cache-sheet palette-zero padding are retained."
                ]);
            using var json = new ManifestStream(token);
            JsonSerializer.Serialize(json, manifest, PgPoseRenderJsonContext.Default.PgPoseRenderManifest);
            token.ThrowIfCancellationRequested();
            sources.RejectAliases(pngPath);
            sources.RejectAliases(jsonPath);
            SourceSafeOutputFile.WriteTransactionally(pngPath, sources,
                temporary => File.WriteAllBytes(temporary, encoded), token);
            SourceSafeOutputFile.WriteTransactionally(jsonPath, sources, temporary =>
            {
                using var destination = File.Create(temporary);
                json.Position = 0;
                json.CopyTo(destination);
            }, token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.PgPoseRender.Completed", state.ClipId, plan.Pose.Phase, plan.View.Width, plan.View.Height));
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.PgPoseRender.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static FileStream OpenSource(string input, out string sourceHash, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var stream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            const int maximum = 16 * 1024 * 1024;
            if (stream.Length > maximum)
            {
                throw new InvalidDataException("Original PG JAR exceeds 16 MiB.");
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[65_536];
            long total = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var count = stream.Read(buffer);
                if (count == 0)
                {
                    break;
                }

                total += count;
                if (total > maximum)
                {
                    throw new InvalidDataException("Original PG JAR grew beyond 16 MiB.");
                }

                hash.AppendData(buffer.AsSpan(0, count));
            }

            if (total != stream.Length)
            {
                throw new InvalidDataException("Original PG JAR changed during its bounded hash.");
            }

            token.ThrowIfCancellationRequested();
            sourceHash = Convert.ToHexStringLower(hash.GetHashAndReset());
            stream.Position = 0;
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static SourceSafeOutputFile.PreparedSources PrepareSources(string input, CancellationToken token)
    {
        var fullInput = Path.GetFullPath(input);
        var originals =
            new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                { fullInput };
        long bytes = 0;
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(fullInput)!, "*",
                     SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            originals.Add(path);
            bytes = checked(bytes + new FileInfo(path).Length);
            if (originals.Count > 4096 || bytes > 256L * 1024 * 1024)
            {
                throw new InvalidDataException("Adjacent PG source inventory exceeds its count or byte budget.");
            }
        }

        return SourceSafeOutputFile.PrepareSources(originals, token);
    }

    private sealed class ManifestStream(CancellationToken token) : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            if (Length + buffer.Length > 8 * 1024 * 1024)
            {
                throw new InvalidDataException("PG pose manifest exceeds 8 MiB.");
            }

            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            if (Length + count > 8 * 1024 * 1024)
            {
                throw new InvalidDataException("PG pose manifest exceeds 8 MiB.");
            }

            base.Write(buffer, offset, count);
        }
    }
}
