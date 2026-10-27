using System.CommandLine;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class P8AnimationCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.P8AnimationCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output") { DefaultValueFactory = _ => "TestOutput/p8-animation" };
        var level = new Option<int>("--level") { Required = true, Description = CliHelp.Get("CLI.Help.P8AnimationCommand.Create.level.Help") };
        var strip = new Option<int>("--strip") { Required = true, Description = CliHelp.Get("CLI.Help.P8AnimationCommand.Create.strip.Help") };
        var segment = new Option<int>("--segment")
        { Required = true, Description = CliHelp.Get("CLI.Help.P8AnimationCommand.Create.segment.Help") };
        var milliseconds = new Option<string>("--milliseconds")
        {
            DefaultValueFactory = _ => "0",
            Description = CliHelp.Get("CLI.Help.P8AnimationCommand.Create.milliseconds.Help")
        };
        var viewport = new Option<bool>("--viewport")
        { Description = CliHelp.Get("CLI.Help.P8AnimationCommand.Create.viewport.Help") };
        var cameraX = new Option<int>("--camera-x")
        { Description = CliHelp.Get("CLI.Help.P8AnimationCommand.Create.cameraX.Help") };
        var cameraY = new Option<int>("--camera-y")
        { Description = CliHelp.Get("CLI.Help.P8AnimationCommand.Create.cameraY.Help") };
        var command = new Command("p8-animation",
            CliHelp.Get("CLI.Help.P8AnimationCommand.Create.command.Help"));
        command.Arguments.Add(input);
        foreach (var option in new Option[] { output, level, strip, segment, milliseconds, viewport, cameraX, cameraY })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            try
            {
                var selected = new Options(result.GetValue(level), result.GetValue(strip), result.GetValue(segment),
                    ParseMilliseconds(result.GetValue(milliseconds)!), result.GetValue(viewport),
                    result.GetValue(cameraX), result.GetValue(cameraY));
                return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!, selected, token: token));
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException
                                           or InvalidDataException)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.P8Animation.Failure", Markup.Escape(ex.Message)));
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
        if (parts.Length is < 1 or > P8AnimationTimeline.MaximumSamples)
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
                limits.MaximumManifestBytes is < 1 or > 64L * 1024 * 1024)
            {
                throw new InvalidDataException("Only lower P8 animation output limits may be selected");
            }

            input = Path.GetFullPath(input);
            output = Path.GetFullPath(output);
            using var original = OpenSource(input, out var sourceHash, token);
            var file = P8PoseAssemblyFile.Read(input, token);
            var timeline = P8AnimationTimeline.Create(file.Poses, selected.Level, selected.Strip, selected.Segment,
                selected.Milliseconds, token);
            var names = timeline.Samples.Select(sample => $"frame_{sample.Order:D4}.png").Append("animation.json")
                .ToArray();
            var paths = names.Select(name => Path.Combine(output, name)).ToArray();
            var sources = PrepareSources(input, token);
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(path);
            }

            var plans = new List<P8PoseRenderPlan>();
            long pixels = 0, work = 0;
            foreach (var sample in timeline.Samples)
            {
                token.ThrowIfCancellationRequested();
                var request = new P8PoseRenderRequest(timeline.Segment.Kind, sample.RequestedPhase, sample.Mirror,
                    selected.Viewport, sample.PlayerX, sample.PlayerY, selected.CameraX, selected.CameraY);
                // Undefined source intervals reject the complete selected export before any output.
                var plan = P8PoseAssemblyRenderer.Plan(file, request, token);
                if (plan.Pose.Phase != sample.NormalizedPhase)
                {
                    throw new InvalidDataException("Native clock and evaluator phases disagree");
                }

                pixels = checked(pixels + (long)plan.View.Width * plan.View.Height);
                foreach (var draw in plan.Draws)
                {
                    work = checked(work + (long)draw.Width * draw.Height);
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
            var frames = new List<P8AnimationFrame>();
            for (var i = 0; i < plans.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var rgba = P8PoseAssemblyRenderer.Render(plans[i], token);
                images.Add(rgba);
                frames.Add(new P8AnimationFrame(i, names[i], Hash(rgba), plans[i]));
            }

            var manifest = new P8AnimationManifest(1, input, sourceHash,
                file.PoseProfile, file.Profile, file.Resources,
                "609a5a2f1e987d9111cb18cd0bea04f06f7b2b0904f5749cbe596f025ebc8896",
                "5e4e8a1f8db7bfb2c818df26768ee9bdd1bbab630363137705539fc3e09508bd",
                timeline, file.Poses, file.Body, frames,
                [
                    "Explicit selected authored level/strip/segment and relative native path milliseconds; absolute path clock retained. No wall-clock rate or FPS inferred.",
                    "Duration overrides, repeats, authored displacement, X reflection and native Java integer phase/placement arithmetic are preserved.",
                    "Gameplay branch selection, clock slowdowns/holds/jumps, hidden/time-skip records, ragdoll integration, camera tracking, backdrop and HUD are not simulated.",
                    "All selected ordinary clip frames must evaluate: source mode1 or an undefined selected interpolation denominator rejects before any output is written.",
                    "Player position follows the authored segment; camera is explicit. Full sprite bounds retain original canvas X/Y unless the handset viewport is selected.",
                    "Exact class profiles gate all phase/placement helpers. Original resource hashes/routes and complete typed poses, clips, paths, body data and every ordered render decision are retained."
                ]);
            using var json = new ManifestStream(limits.MaximumManifestBytes, token);
            JsonSerializer.Serialize(json, manifest, P8AnimationJsonContext.Default.P8AnimationManifest);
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
                        ImageWriter.WritePng(temporary, plans[index].View.Width, plans[index].View.Height,
                            images[index]),
                    token);
            }

            SourceSafeOutputFile.WriteTransactionally(paths[^1], sources, temporary =>
            {
                using var destination = File.Create(temporary);
                json.Position = 0;
                json.CopyTo(destination);
            }, token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.P8Animation.Completed", frames.Count));
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.P8Animation.Failure", Markup.Escape(ex.Message)));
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
                throw new InvalidDataException("Original P8 JAR exceeds 16 MiB");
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
                    throw new InvalidDataException("Original P8 JAR grew beyond 16 MiB");
                }

                hash.AppendData(buffer.AsSpan(0, count));
            }

            if (total != stream.Length)
            {
                throw new InvalidDataException("Original P8 JAR changed during its bounded hash");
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
                throw new InvalidDataException("Adjacent P8 source inventory exceeds 4,096 files or 256 MiB");
            }
        }

        return SourceSafeOutputFile.PrepareSources(originals, token);
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record Options(
        int Level,
        int Strip,
        int Segment,
        IReadOnlyList<int> Milliseconds,
        bool Viewport = false,
        int CameraX = 0,
        int CameraY = 0);

    internal sealed record Limits(
        long MaximumPixels = 16_777_216,
        long MaximumRasterWork = 67_108_864,
        long MaximumManifestBytes = 64L * 1024 * 1024);

    private sealed class ManifestStream(long limit, CancellationToken token) : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            token.ThrowIfCancellationRequested();
            if (Length + buffer.Length > limit)
            {
                throw new InvalidDataException("P8 animation manifest exceeds its byte budget");
            }

            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            if (Length + count > limit)
            {
                throw new InvalidDataException("P8 animation manifest exceeds its byte budget");
            }

            base.Write(buffer, offset, count);
        }
    }
}
