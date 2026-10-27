using System.CommandLine;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class PgAnimationCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.PgAnimationCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output") { DefaultValueFactory = _ => "TestOutput/pg-animation" };
        var area = new Option<int>("--area") { Required = true, Description = CliHelp.Get("CLI.Help.PgAnimationCommand.Create.area.Help") };
        var node = new Option<int>("--node")
        { Required = true, Description = CliHelp.Get("CLI.Help.PgAnimationCommand.Create.node.Help") };
        var speed = new Option<int>("--speed")
        { DefaultValueFactory = _ => 1, Description = CliHelp.Get("CLI.Help.PgAnimationCommand.Create.speed.Help") };
        var milliseconds = new Option<string>("--milliseconds")
        {
            DefaultValueFactory = _ => "0",
            Description = CliHelp.Get("CLI.Help.PgAnimationCommand.Create.milliseconds.Help")
        };
        var viewport = new Option<bool>("--viewport")
        { Description = CliHelp.Get("CLI.Help.PgAnimationCommand.Create.viewport.Help") };
        var cameraX = new Option<int>("--camera-x")
        { Description = CliHelp.Get("CLI.Help.PgAnimationCommand.Create.cameraX.Help") };
        var cameraY = new Option<int>("--camera-y")
        { Description = CliHelp.Get("CLI.Help.PgAnimationCommand.Create.cameraY.Help") };
        var command = new Command("pg-animation",
            CliHelp.Get("CLI.Help.PgAnimationCommand.Create.command.Help"));
        command.Arguments.Add(input);
        foreach (var option in new Option[] { output, area, node, speed, milliseconds, viewport, cameraX, cameraY })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            try
            {
                var selected = new Options(result.GetValue(area), result.GetValue(node), result.GetValue(speed),
                    ParseMilliseconds(result.GetValue(milliseconds)!), result.GetValue(viewport),
                    result.GetValue(cameraX), result.GetValue(cameraY));
                return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!, selected, token: token));
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException
                                           or InvalidDataException)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.PgAnimation.Failure", Markup.Escape(ex.Message)));
                return Task.FromResult(1);
            }
        });
        return command;
    }

    internal static int[] ParseMilliseconds(string text)
    {
        if (text.Length > 65_536)
        {
            throw new InvalidDataException("Path-time argument exceeds its bounded size");
        }

        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > PgAnimationTimeline.MaximumSamples)
        {
            throw new InvalidDataException("Select 1–4,096 path times");
        }

        return parts.Select(part => int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
    }

    internal static int Execute(
        string input,
        string output,
        Options selected,
        Limits? limits = null,
        CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(selected);
            limits ??= new Limits();
            if (limits.MaximumPixels is < 1 or > 16_777_216 || limits.MaximumRasterWork is < 1 or > 67_108_864 ||
                limits.MaximumManifestBytes is < 1 or > 64L * 1024 * 1024 ||
                limits.MaximumRetainedCellPixels is < 1 or > 16_777_216 ||
                limits.MaximumPngBytes is < 1 or > 128L * 1024 * 1024)
            {
                throw new InvalidDataException("Only lower PG animation output limits may be selected");
            }

            input = Path.GetFullPath(input);
            output = Path.GetFullPath(output);
            using var original = OpenSource(input, out var sourceHash, token);
            var file = PgAnimationFile.Read(input, token);
            if (file.Body.Data.Package != sourceHash)
            {
                throw new InvalidDataException("Held original and parsed graph/body snapshots disagree");
            }

            var timeline = PgAnimationTimeline.Create(file.Graph, file.Body.Data, selected.Area, selected.Node,
                selected.Speed, selected.Milliseconds, token);
            selected = selected with
            {
                Milliseconds = timeline.Samples.Select(sample => sample.ElapsedMilliseconds).ToArray()
            };
            var names = timeline.Samples.Select(sample => $"frame_{sample.Order:D4}.png").Append("animation.json")
                .ToArray();
            var paths = names.Select(name => Path.Combine(output, name)).ToArray();
            var sources = PrepareSources(input, token);
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(path);
            }

            var plans = new List<PgPoseRenderPlan>();
            long pixels = 0, work = 0, retainedCellPixels = 0;
            foreach (var sample in timeline.Samples)
            {
                token.ThrowIfCancellationRequested();
                var state = new PgPoseState(sample.ClipId, sample.RequestedPhase, sample.Mirror,
                    sample.PlayerX, sample.PlayerY, selected.CameraX, selected.CameraY);
                // Undefined source intervals reject the complete selected export before any output.
                var plan = PgPoseRenderer.Plan(file.Body, state, selected.Viewport, token);
                if (plan.Pose.Phase != sample.NormalizedPhase)
                {
                    throw new InvalidDataException("Native clock and evaluator phases disagree");
                }

                pixels = checked(pixels + (long)plan.View.Width * plan.View.Height);
                foreach (var draw in plan.Draws)
                {
                    work = checked(work + (long)draw.Width * draw.Height);
                }

                retainedCellPixels = checked(retainedCellPixels + plan.RetainedCellPixels);
                // Each plan owns bounded, validated snapshots independently of viewport clipping.
                if (retainedCellPixels > limits.MaximumRetainedCellPixels)
                {
                    throw new InvalidDataException(
                        "Complete timeline exceeds the aggregate retained-cell-pixel budget");
                }

                if (pixels > limits.MaximumPixels || work > limits.MaximumRasterWork)
                {
                    throw new InvalidDataException(
                        "Complete timeline exceeds the aggregate image-pixel or raster-work budget");
                }

                plans.Add(plan);
            }

            // All render plans and aggregate limits precede the first image allocation.
            var images = new List<byte[]>();
            var frames = new List<PgAnimationFrame>();
            long pngBytes = 0;
            for (var i = 0; i < plans.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var rgba = PgPoseRenderer.Render(plans[i], token);
                token.ThrowIfCancellationRequested();
                var encoded = ImageWriter.WritePngToMemory(plans[i].View.Width, plans[i].View.Height, rgba);
                token.ThrowIfCancellationRequested();
                pngBytes = checked(pngBytes + encoded.Length);
                if (pngBytes > limits.MaximumPngBytes)
                {
                    throw new InvalidDataException("Complete timeline exceeds the encoded PNG byte budget");
                }

                images.Add(encoded);
                frames.Add(new PgAnimationFrame(i, names[i], Hash(rgba), plans[i]));
            }

            var manifest = new PgAnimationManifest(1, input, sourceHash, selected,
                file.Profile, file.Body.Profile!, file.Resource, file.Body.Data, file.Graph, timeline, frames,
                [
                    "Explicit selected authored graph area/node, native speed stat and ordered action-relative path milliseconds; no wall-clock rate or FPS inferred.",
                    "One native clip boundary advances per update. Duplicate requested times are retained and may advance a second overdue boundary; strict endpoint comparisons and Java integer phase/placement arithmetic are preserved.",
                    "Cumulative action duration and per-clip duration retain the distinct source speed-coefficient adjustment paths.",
                    "Gameplay branch selection, input/unlocks, graph redirects, clock slowdowns/holds/jumps, camera tracking, visibility state, backdrop and HUD are not simulated.",
                    "All requested states must evaluate. A branch-dependent history, unsupported mode or undefined selected interpolation interval rejects before any output is written.",
                    "Player position and reflection follow the selected authored node and action motion track. Camera is explicit; full sprite bounds retain original canvas X/Y unless the handset viewport is selected.",
                    "Exact complete class profiles gate the action/phase/placement helpers. Original resource hashes/routes, raw graph records, typed body data, full update history and every ordered render decision are retained."
                ]);
            using var json = new ManifestStream(limits.MaximumManifestBytes, token);
            JsonSerializer.Serialize(json, manifest, PgAnimationJsonContext.Default.PgAnimationManifest);
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(path);
            }

            for (var i = 0; i < plans.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var index = i;
                SourceSafeOutputFile.WriteTransactionally(paths[i], sources, temporary =>
                    File.WriteAllBytes(temporary, images[index]), token);
            }

            SourceSafeOutputFile.WriteTransactionally(paths[^1], sources, temporary =>
            {
                using var destination = File.Create(temporary);
                json.Position = 0;
                json.CopyTo(destination);
            }, token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.PgAnimation.Completed", frames.Count));
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.PgAnimation.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    internal static FileStream OpenSource(string input, out string sourceHash, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var stream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            const int maximum = 16 * 1024 * 1024;
            if (stream.Length > maximum)
            {
                throw new InvalidDataException("Original PG JAR exceeds 16 MiB");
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
                    throw new InvalidDataException("Original PG JAR grew beyond 16 MiB");
                }

                hash.AppendData(buffer.AsSpan(0, count));
            }

            if (total != stream.Length)
            {
                throw new InvalidDataException("Original PG JAR changed during its bounded hash");
            }

            token.ThrowIfCancellationRequested();
            sourceHash = Convert.ToHexStringLower(hash.GetHashAndReset());
            stream.Position = 0;
            return stream; // Retained through source parsing and complete publication.
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static SourceSafeOutputFile.PreparedSources PrepareSources(string input, CancellationToken token)
    {
        var originals =
            new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
                { input };
        long total = 0;
        foreach (var path in
                 Directory.EnumerateFiles(Path.GetDirectoryName(input)!, "*", SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            originals.Add(path);
            total = checked(total + new FileInfo(path).Length);
            if (originals.Count > 4096 || total > 256L * 1024 * 1024)
            {
                throw new InvalidDataException("Adjacent PG source inventory exceeds 4,096 files or 256 MiB");
            }
        }

        return SourceSafeOutputFile.PrepareSources(originals, token);
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record Options(
        int Area,
        int Node,
        int Speed,
        IReadOnlyList<int> Milliseconds,
        bool Viewport = false,
        int CameraX = 0,
        int CameraY = 0);

    internal sealed record Limits(
        long MaximumPixels = 16_777_216,
        long MaximumRasterWork = 67_108_864,
        long MaximumManifestBytes = 64L * 1024 * 1024,
        long MaximumRetainedCellPixels = 16_777_216,
        long MaximumPngBytes = 128L * 1024 * 1024);

    private sealed class ManifestStream(long limit, CancellationToken token) : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            if (Length + buffer.Length > limit)
            {
                throw new InvalidDataException("PG animation manifest exceeds its byte budget");
            }

            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            if (Length + count > limit)
            {
                throw new InvalidDataException("PG animation manifest exceeds its byte budget");
            }

            base.Write(buffer, offset, count);
        }
    }
}
