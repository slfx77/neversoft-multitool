using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class ThawAnimationCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input")
        { Description = CliHelp.Get("CLI.Help.ThawAnimationCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.ThawAnimationCommand.Create.output.Help"),
            DefaultValueFactory = _ => "TestOutput/thaw-animation"
        };
        var sequence = new Option<int?>("--sequence-index")
        { Description = CliHelp.Get("CLI.Help.ThawAnimationCommand.Create.sequence.Help") };
        var time = new Option<int?>("--milliseconds")
        {
            Description =
                CliHelp.Get("CLI.Help.ThawAnimationCommand.Create.time.Help")
        };
        var command = new Command("thaw-animation",
            CliHelp.Get("CLI.Help.ThawAnimationCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(sequence);
        command.Options.Add(time);
        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            result.GetValue(sequence), result.GetValue(time), token));
        });
        return command;
    }

    internal static int Execute(string input, string output, int? sequenceIndex = null, int? milliseconds = null,
        CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (sequenceIndex is < 0 or >= 32)
            {
                throw new ArgumentOutOfRangeException(nameof(sequenceIndex));
            }

            input = Path.GetFullPath(input);
            var directory = Path.GetDirectoryName(input)!;
            var sources = SourceSafeOutputFile.PrepareSources(Directory.GetFiles(directory), token);
            var joined = JamdatArchive.ReadData(input);
            var bundle =
                ThawGraphBundleFile.Parse(joined, ReadLoader(Path.Combine(directory, "i.class")), token: token);
            var callers = ReadAuditedSources(directory, bundle.Profile, token);
            var animations = ThawAnimationFile.Parse(bundle, token);
            var sequences = animations.SkaterSequences
                .Where(item => sequenceIndex == null || item.Index == sequenceIndex).ToArray();
            var poseCount = sequences.Sum(item =>
                milliseconds.HasValue ? 2L : animations.Table(item.Table).KeyMilliseconds.Count * 2L);
            var pixels = poseCount * animations.SkaterViewport.Width * animations.SkaterViewport.Height;
            if (poseCount > 1024 || pixels > 16 * 1024 * 1024 || poseCount * animations.SkaterParts.Count > 100_000)
            {
                throw new InvalidDataException(
                    "THAW skater export exceeds its whole-plan pose, pixel or operation budget before rendering.");
            }

            var outputs = new List<(string Path, Action<string> Write)>();
            var originals = new List<ThawAnimationOriginal>();
            var entries = JamdatArchive.GetFileList(joined);
            long jsonBytes = 0;
            for (var member = 0; member < bundle.Graphs.Count; member++)
            {
                token.ThrowIfCancellationRequested();
                var entry = entries[member];
                var bytes = joined.AsSpan((int)entry.Offset, (int)entry.Size).ToArray();
                var rawName = $"original/member_{member:D3}.bin";
                var graphName = $"original/member_{member:D3}.json";
                outputs.Add((Path.Combine(output, rawName), path => File.WriteAllBytes(path, bytes)));
                PlanJson(graphName,
                    JsonSerializer.SerializeToUtf8Bytes(bundle.Graphs[member],
                        ThawAnimationJsonContext.Default.ThawGraphFile));
                originals.Add(new ThawAnimationOriginal(member, entry.Offset, entry.Size, Hash(bytes), rawName,
                    graphName));
            }

            var budget = new ThawSkaterRenderBudget();
            var poses = new List<ThawAnimationPoseExport>();
            foreach (var sequence in sequences)
            {
                IReadOnlyList<int> times = milliseconds.HasValue
                    ? [milliseconds.Value]
                    : animations.Table(sequence.Table).KeyMilliseconds;
                for (var direction = 0; direction < 2; direction++)
                {
                    for (var ordinal = 0; ordinal < times.Count; ordinal++)
                    {
                        token.ThrowIfCancellationRequested();
                        var pose = ThawSkaterRenderer.Render(animations, sequence.Index, times[ordinal], direction == 1,
                            budget, token);
                        var name = $"poses/sequence_{sequence.Index:D2}/direction_{direction}/pose_{ordinal:D3}.png";
                        outputs.Add((Path.Combine(output, name),
                            path => ImageWriter.WritePng(path, pose.Width, pose.Height, pose.Pixels)));
                        poses.Add(new ThawAnimationPoseExport(ordinal, name, Hash(pose.Pixels), pose));
                    }
                }
            }

            PlanJson("animation.json", JsonSerializer.SerializeToUtf8Bytes(new ThawAnimationManifest(input,
                    Hash(joined),
                    bundle.Profile, bundle.LoaderSha256, callers, bundle.LanguageCode, bundle.ResourceKeys,
                    sequenceIndex, milliseconds,
                    originals, animations, poses,
                    "Times and loop periods are native milliseconds. Default output samples every authored key in both native direction offsets; no FPS is assigned. Poses composite all seven numbered tracks in source attachment order on the authored skater rectangle. Source roots, action channels, sampled fixed-point values, normalized frame indices, crops and offsets remain explicit. Runtime effect visibility, shadow placement, action target mutations, scene placement and gameplay transitions are not executed. Exact original members and complete source-bound graphs are preserved."),
                ThawAnimationJsonContext.Default.ThawAnimationManifest));
            foreach (var item in outputs)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(item.Path);
            }

            foreach (var item in outputs)
            {
                SourceSafeOutputFile.WriteTransactionally(item.Path, sources, item.Write, token);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ThawAnimation.Completed", animations.Tables.Count, poses.Count, sequences.Length));
            return 0;

            void PlanJson(string name, byte[] bytes)
            {
                jsonBytes += bytes.Length;
                if (jsonBytes > 64 * 1024 * 1024)
                {
                    throw new InvalidDataException("THAW animation JSON exceeds 64 MiB.");
                }

                outputs.Add((Path.Combine(output, name), path => File.WriteAllBytes(path, bytes)));
            }
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException
                                              or UnauthorizedAccessException or
                                              ArgumentException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ThawAnimation.Failure", Markup.Escape(exception.Message)));
            return 1;
        }
    }

    internal static IReadOnlyDictionary<string, string> ReadAuditedSources(string directory, string profile,
        CancellationToken token = default)
    {
        string[] expected = profile switch
        {
            "1.2.67" =>
            [
                "5732a3f3cca0aa2904d89192b023f06f9530d66a972c855e8772bc482d2133f3",
                "c86ab0bec77b80b0402bd4214d015d9c32e5b3f01110958732a3263756ae93e5",
                "f8f1ed25a5bf7acb587615497273a7adb38519bcf4c20529c0c78ec418ee4568",
                "13f735e5f5d7a7f8853813c59094b5b6f6d9a94481d473b967e8d1faa59af01d"
            ],
            "1.0.83" =>
            [
                "200253cf57281a8cadfd69b52d75f9d8e16788b0461769c3bba810cf9a8a0d8f",
                "7cbd3e3323f824a792efca505ec5a16bb5f52967fa5ff1de9fd615efdbdc61c2",
                "f8f1ed25a5bf7acb587615497273a7adb38519bcf4c20529c0c78ec418ee4568",
                "1ea07fcdf86abd722de93a441f6453b83f8f60927a5f3c612175bed0307e3a8d"
            ],
            _ => throw new InvalidDataException("THAW animation caller profile is unverified.")
        };
        string[] names = ["h.class", "a.class", "k.class", "THAW.class"];
        // The audited Motorola revisions differ only in the owner of repaint /
        // serviceRepaints calls; their clock and scheduler instructions match.
        var motorolaMain = profile == "1.2.67"
            ? "2f28c50a1e8be821a0b1f96e94d40da9acbf8fae2389fda5a63e29b5c7899cf4"
            : "054c2f5f2a771ecadc45f1edb80b9e34a7f07af9e5e3c6978c8daba92a7c5bad";
        var result = new Dictionary<string, string>();
        for (var index = 0; index < names.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var hash = Hash(ReadLoader(Path.Combine(directory, names[index])));
            if (hash != expected[index] && !(index == 3 && hash == motorolaMain))
            {
                throw new InvalidDataException(
                    $"THAW animation caller {names[index]} differs from its audited {profile} source.");
            }

            result.Add(names[index], hash);
        }

        return result;
    }

    private static byte[] ReadLoader(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 1024 * 1024)
        {
            throw new InvalidDataException("THAW loader exceeds one MiB.");
        }

        var data = new byte[checked((int)stream.Length)];
        stream.ReadExactly(data);
        if (stream.ReadByte() != -1)
        {
            throw new InvalidDataException("THAW loader changed while reading.");
        }

        return data;
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
