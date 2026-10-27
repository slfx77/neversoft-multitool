using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Source-bound pedestrian artwork, authored clips and placement inventory.</summary>
public static class ZodiacPedestriansCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.ZodiacPedestriansCommand.Create.input.Help") };
        var archive = new Argument<string>("archive") { Description = CliHelp.Get("CLI.Help.ZodiacPedestriansCommand.Create.archive.Help") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.Help.ZodiacPedestriansCommand.Create.output.Help") };
        var config = new Option<int?>("--config")
        { Description = CliHelp.Get("CLI.Help.ZodiacPedestriansCommand.Create.config.Help") };
        var clip = new Option<int?>("--clip")
        { Description = CliHelp.Get("CLI.Help.ZodiacPedestriansCommand.Create.clip.Help") };
        var updates = new Option<string?>("--updates")
        {
            Description =
                CliHelp.Get("CLI.Help.ZodiacPedestriansCommand.Create.updates.Help")
        };
        var step = new Option<int?>("--step")
        {
            Description =
                CliHelp.Get("CLI.Help.ZodiacPedestriansCommand.Create.step.Help")
        };
        var command = new Command("zodiac-pedestrians",
            CliHelp.Get("CLI.Help.ZodiacPedestriansCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Arguments.Add(archive);
        foreach (var option in new Option[] { output, config, clip, updates, step })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(archive)!,
            result.GetValue(output), result.GetValue(config), result.GetValue(clip), result.GetValue(updates),
            result.GetValue(step), token));
        });
        return command;
    }

    internal static int Execute(string input, string archive, string? outputDirectory, int? configIndex = null,
        int? clipIndex = null, string? updates = null, int? step = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (configIndex is < 0 or > 30)
            {
                throw new ArgumentException("Configuration must be within 0..30");
            }

            if (clipIndex.HasValue != (updates != null) || (clipIndex.HasValue && configIndex == null))
            {
                throw new ArgumentException("Clip and updates must be supplied together with a configuration");
            }

            if (step != null && clipIndex == null)
            {
                throw new ArgumentException("Step requires an explicit clip and updates");
            }

            var requested = updates == null ? null : ZodiacAnimationCommand.ParseNumbers(updates, false);
            using var prcStream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archiveStream = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
            var prcBytes = ZodiacNativeCommand.ReadSnapshot(prcStream, 16 * 1024 * 1024, token);
            var archiveBytes = ZodiacNativeCommand.ReadSnapshot(archiveStream, 128 * 1024 * 1024, token);
            var entries = ZodiacArchive.GetFileList(archiveBytes).Where(entry => entry.FullName == "peddata.lvc")
                .ToArray();
            if (entries.Length != 1 || entries[0].Size > 16 * 1024 * 1024)
            {
                throw new InvalidDataException("Missing, ambiguous or oversized pedestrian bank");
            }

            var entry = entries[0];
            var decoded =
                ZodiacLvc.Decompress(archiveBytes.AsSpan(checked((int)entry.Offset), checked((int)entry.Size)), token);
            var bank = ZodiacPedestrianBank.Load(prcBytes, decoded, token);
            var member = new Member(entry.FullName, entry.Offset, entry.Size, decoded.Length, Hash(decoded));
            var timeline = clipIndex is { } clip
                ? bank.SampleClip(configIndex!.Value, clip, requested!, step, token)
                : null;
            if (timeline != null && timeline.Samples.Any(sample => sample.PhysicalFrameIndex == null))
            {
                throw new InvalidDataException(
                    "At least one update selects an unavailable native frame; the complete export plan is rejected");
            }

            var selections = new Dictionary<(int Config, int Frame, uint Flags), ImageSelection>();

            void Select(int config, int reference, int physical, uint flags)
            {
                selections.TryAdd((config, physical, flags), new ImageSelection(config, reference, physical, flags));
            }

            if (timeline != null)
            {
                foreach (var sample in timeline.Samples)
                {
                    Select(timeline.ConfigIndex, sample.FrameReferenceIndex, sample.PhysicalFrameIndex!.Value,
                        sample.DrawFlags);
                }
            }
            else
            {
                foreach (var config in bank.Configs.Where(config => configIndex == null || config.Index == configIndex))
                {
                    var table = bank.FrameTables[config.FrameTableIndex];
                    foreach (var flags in config.Clips.Select(item => item.DrawFlags).Distinct().Order())
                    {
                        for (var reference = 0; reference < table.PhysicalFrames.Count; reference++)
                        {
                            Select(config.Index, reference, table.PhysicalFrames[reference], flags);
                        }
                    }
                }
            }

            var ordered = selections.Values.OrderBy(image => image.ConfigIndex)
                .ThenBy(image => image.PhysicalFrameIndex)
                .ThenBy(image => image.DrawFlags).ToArray();
            var root = Path.GetFullPath(outputDirectory ?? Path.Combine("TestOutput", "zodiac-pedestrians"));
            var sources = SourceSafeOutputFile.PrepareSources(CollectSources([input, archive], token), token);
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var planned = new List<(string Path, Func<byte[]> Content)>();
            var images = new List<ImageOutput>();
            long totalPixels = 0;
            Add("peddata.bin", bank.ReadBankBytes);
            Add("palette.bin", () => bank.PaletteSource.Data);
            // Preflight every destination before allocating a raster. All PNGs and the complete
            // manifest are then materialized and bounded before publishing the first output.
            foreach (var selection in ordered)
            {
                Add(selection.OutputName, () =>
                {
                    var rendered = bank.Render(selection.ConfigIndex, selection.FrameReferenceIndex,
                        selection.DrawFlags, token);
                    totalPixels += (long)rendered.Bounds.Width * rendered.Bounds.Height;
                    if (totalPixels > 16 * 1024 * 1024)
                    {
                        throw new InvalidDataException("Pedestrian raster plan exceeds 16 million pixels");
                    }

                    var png = ImageWriter.WritePngToMemory(rendered.Bounds.Width, rendered.Bounds.Height,
                        rendered.Rgba);
                    images.Add(new ImageOutput(selection.ConfigIndex, selection.FrameReferenceIndex,
                        selection.PhysicalFrameIndex,
                        selection.DrawFlags, selection.OutputName, rendered.Bounds, rendered.Draws, Hash(rendered.Rgba),
                        Hash(png)));
                    return png;
                });
            }

            Add("zodiac-pedestrians-manifest.json", () =>
            {
                var samples = timeline?.Samples.Select((sample, index) => new SampleOutput(index, sample.Update,
                        selections[(timeline.ConfigIndex, sample.PhysicalFrameIndex!.Value, sample.DrawFlags)]
                            .OutputName))
                    .ToArray() ?? [];
                var manifest = new Manifest(1, new Carrier(Path.GetFileName(input), Hash(prcBytes), prcBytes.Length),
                    new Carrier(Path.GetFileName(archive), Hash(archiveBytes), archiveBytes.Length), member,
                    bank.ArmSha256, bank.ArmResourceOffset, bank.ArmResourceSize, ZodiacPedestrianBank.RasterPolicy,
                    ZodiacPedestrianBank.NativeTimingPolicy, bank.FrameTables, bank.Configs, bank.Frames, bank.PaletteSource,
                    bank.Palette, bank.Placements, timeline, images, samples);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest,
                    ZodiacPedestriansJsonContext.Default.Manifest);
                if (bytes.Length > 16 * 1024 * 1024)
                {
                    throw new InvalidDataException("Pedestrian manifest exceeds 16 MiB");
                }

                return bytes;
            });
            ZodiacActorSceneCommand.PublishOutputs(planned, sources, token, 128L * 1024 * 1024);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ZodiacPedestrians.Completed", images.Count, timeline?.Samples.Count ?? 0, Markup.Escape(root)));
            return 0;

            void Add(string relative, Func<byte[]> content)
            {
                var path = ArchiveExtractionPath.GetContainedPath(root, relative, "Zodiac pedestrians");
                if (!destinations.Add(path))
                {
                    throw new InvalidDataException("Duplicate pedestrian output path");
                }

                sources.RejectAliases(path);
                planned.Add((path, content));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static string[] CollectSources(IEnumerable<string> inputs, CancellationToken token)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        foreach (var directory in inputs.Select(path => Path.GetDirectoryName(Path.GetFullPath(path))!)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                if (!files.Add(file))
                {
                    continue;
                }

                bytes += new FileInfo(file).Length;
                if (files.Count > 16384 || bytes > 512L * 1024 * 1024)
                {
                    throw new InvalidDataException("Zodiac adjacent original inventory exceeds 16,384 files or 512 MiB");
                }
            }
        }

        return files.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record Carrier(string Name, string Sha256, int Bytes);

    internal sealed record Member(string Name, long Offset, long StoredBytes, int DecodedBytes, string DecodedSha256);

    internal sealed record ImageSelection(
        int ConfigIndex,
        int FrameReferenceIndex,
        int PhysicalFrameIndex,
        uint DrawFlags)
    {
        public string OutputName => $"config_{ConfigIndex:D2}/frame_{PhysicalFrameIndex:D4}_flags_{DrawFlags:x8}.png";
    }

    internal sealed record ImageOutput(
        int ConfigIndex,
        int FrameReferenceIndex,
        int PhysicalFrameIndex,
        uint DrawFlags,
        string OutputName,
        ZodiacPedestrianBank.Bounds Bounds,
        IReadOnlyList<ZodiacPedestrianBank.TileDraw> TileSubmissionOrder,
        string RgbaSha256,
        string PngSha256);

    internal sealed record SampleOutput(int SampleIndex, int Update, string OutputName);

    internal sealed record Manifest(
        int SchemaVersion,
        Carrier Prc,
        Carrier Archive,
        Member BankMember,
        string ArmSha256,
        int ArmResourceOffset,
        int ArmResourceSize,
        string RasterPolicy,
        string TimingPolicy,
        IReadOnlyList<ZodiacPedestrianBank.FrameTable> FrameTables,
        IReadOnlyList<ZodiacPedestrianBank.Config> Configs,
        IReadOnlyList<ZodiacPedestrianBank.Frame> Frames,
        ZodiacPedestrianBank.SourceBytes PaletteSource,
        IReadOnlyList<ZodiacPedestrianBank.PaletteColor> Palette,
        IReadOnlyList<ZodiacPedestrianBank.LevelPlacements> Placements,
        ZodiacPedestrianBank.Timeline? Timeline,
        IReadOnlyList<ImageOutput> Images,
        IReadOnlyList<SampleOutput> Samples);
}
