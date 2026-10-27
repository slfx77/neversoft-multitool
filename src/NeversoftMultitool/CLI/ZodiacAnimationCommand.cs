using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;
using SharpGLTF.Schema2;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Explicit native update samples with a static source-correct GLB for every distinct selected frame.</summary>
public static class ZodiacAnimationCommand
{
    public const string ExportGeometryPolicy =
        "Native Zodiac Q30 rigid rotations and signed frame-anchor subtraction; GLB scale 2 and axes (x,z,-y). Normals are generated facets per exported pose. Rider appearance is source-bound; other models retain diagnostic materials without invented texture bindings.";

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.input.Help") };
        var archive = new Argument<string>("archive") { Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.archive.Help") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.output.Help") };
        var index = new Option<int>("--index") { Required = true, Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.index.Help") };
        var clip = new Option<int>("--clip")
        { Required = true, Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.clip.Help") };
        var updates = new Option<string>("--updates")
        {
            Required = true,
            Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.updates.Help")
        };
        var mode = new Option<int>("--mode")
        { DefaultValueFactory = _ => 1, Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.mode.Help") };
        var step = new Option<int>("--step")
        { DefaultValueFactory = _ => 128, Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.step.Help") };
        var start = new Option<int>("--start")
        { Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.start.Help") };
        var end = new Option<int>("--end")
        { DefaultValueFactory = _ => -1, Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.end.Help") };
        var turn = new Option<int>("--turn")
        { DefaultValueFactory = _ => -1, Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.turn.Help") };
        var target = new Option<int?>("--counter-target")
        { Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.target.Help") };
        var origin = new Option<int?>("--counter-origin")
        { Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.origin.Help") };
        var counters = new Option<string?>("--counters")
        { Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.counters.Help") };
        var outfit = new Option<int?>("--outfit") { Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.outfit.Help") };
        var board = new Option<int?>("--board") { Description = CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.board.Help") };
        var command = new Command("zodiac-animation",
            CliHelp.Get("CLI.Help.ZodiacAnimationCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Arguments.Add(archive);
        foreach (var option in new Option[]
                 {
                     output, index, clip, updates, mode, step, start, end, turn, target, origin, counters, outfit, board
                 })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(archive)!,
            result.GetValue(output), result.GetValue(index), result.GetValue(clip), result.GetValue(updates)!,
            result.GetValue(mode), result.GetValue(step), result.GetValue(start), result.GetValue(end),
            result.GetValue(turn),
            result.GetValue(target), result.GetValue(origin), result.GetValue(counters), result.GetValue(outfit),
            result.GetValue(board), token));
        });
        return command;
    }

    internal static int Execute(string input, string archive, string? outputDirectory, int modelIndex, int clip,
        string updates, int mode = 1, int step = 128, int startTick = 0, int endTick = -1, int turnTick = -1,
        int? counterTarget = null, int? counterOrigin = null, string? counters = null, int? outfitIndex = null,
        int? boardIndex = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if ((uint)modelIndex >= 6 || mode is < 0 or > 3)
            {
                throw new ArgumentException("Choose model index 0..5 and source mode 0..3");
            }

            if (counterTarget.HasValue != counterOrigin.HasValue || counterTarget.HasValue != (counters != null))
            {
                throw new ArgumentException("Counter target, origin and counters must be supplied together");
            }

            if (modelIndex != 0 && (outfitIndex != null || boardIndex != null))
            {
                throw new ArgumentException("Outfit/board selection applies only to rider model 0");
            }

            var requested = ParseNumbers(updates, false);
            var counterValues = counters == null ? null : ParseNumbers(counters, true);
            using var prcStream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archiveStream = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
            var prcBytes = ZodiacNativeCommand.ReadSnapshot(prcStream, 16 * 1024 * 1024, token);
            var archiveBytes = ZodiacNativeCommand.ReadSnapshot(archiveStream, 128 * 1024 * 1024, token);
            var entries = ZodiacArchive.GetFileList(archiveBytes);

            (Resource Source, byte[] Bytes) Member(string name)
            {
                var matches = entries.Where(entry => entry.FullName == name).ToArray();
                if (matches.Length != 1 || matches[0].Size > 16 * 1024 * 1024)
                {
                    throw new InvalidDataException("Missing, ambiguous or oversized animation member: " + name);
                }

                var entry = matches[0];
                var decoded =
                    ZodiacLvc.Decompress(archiveBytes.AsSpan(checked((int)entry.Offset), checked((int)entry.Size)),
                        token);
                return (new Resource(name, entry.Offset, entry.Size, Hash(decoded)), decoded);
            }

            var bank = Member("modldata.lvc");
            if (bank.Source.DecodedSha256 != "8b20e9e22a1c902f7e8836d9fd38aff03f049ed529659a4158a4033a1c888ea3")
            {
                throw new NotSupportedException("Animation model bank revision is unverified");
            }

            var modelEntry = ZodiacModelBank.Parse(bank.Bytes, token)[modelIndex];
            var model = modelEntry.Model;
            var clock = ZodiacAnimationTimeline.Load(prcBytes, model.Data, token);
            var selection = new ZodiacAnimationTimeline.Selection(clip, (byte)mode, startTick, endTick, turnTick, step,
                counterTarget is { } target
                    ? new ZodiacAnimationTimeline.CounterTransition(target, counterOrigin!.Value)
                    : null);
            var timeline = clock.Evaluate(selection, requested, counterValues, token);
            if (timeline.Samples.Any(sample => sample.PhysicalFrame == null))
            {
                throw new InvalidDataException(
                    "At least one update selects an unavailable native frame; the complete export plan is rejected");
            }

            var distinct = timeline.Samples.Select(sample => sample.PhysicalFrame!.Value).Distinct().Order().ToArray();
            if ((long)distinct.Length * model.VertexCount > 2_000_000 ||
                (long)distinct.Length * model.Parts.Sum(part => part.FaceCount) > 2_000_000)
            {
                throw new InvalidDataException(
                    "Animation static-frame plan exceeds its two-million source vertex/face work budget");
            }

            var appearance = modelIndex == 0
                ? ZodiacRiderAppearance.TryCreate(model.Data, outfitIndex ?? 0, boardIndex ?? 0)
                : null;
            if (modelIndex == 0 && appearance == null)
            {
                throw new NotSupportedException("Rider appearance revision is unverified");
            }

            var sourcePose =
                ZodiacModelPose.TryCreate(model.Data, token)!.WithAlternatePart(
                    appearance?.SelectedOutfit.AlternatePart);
            Resource? textureSource = null;
            GbaRiderPage? page = null;
            if (appearance != null)
            {
                var texture = Member("textures.lvc");
                textureSource = texture.Source;
                page = appearance.BuildPage(texture.Bytes);
            }

            var faces = appearance?.ReadSelectedFaces(model) ?? OrdinaryFaces(model);
            var root = Path.GetFullPath(outputDirectory ??
                                        Path.Combine("TestOutput",
                                            $"zodiac_model_{modelIndex:D2}_clip_{clip:D3}_updates"));
            var protectedSources = SourceSafeOutputFile.PrepareSources(CollectSources([input, archive], token), token);
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var planned = new List<(string Path, Func<byte[]> Content)>();
            var frames = new List<Frame>();
            Add($"model_{modelIndex:D2}.s3d", () => model.Data);
            if (page is { } texturePage)
            {
                Add("texture.png", () => ImageWriter.WritePngToMemory(64, 64, texturePage.ToRgba()));
            }
            // Paths are complete before any per-frame GLB allocation. JSON is materialized last,
            // after its frame records, and before PublishOutputs publishes the first file.
            foreach (var physicalFrame in distinct)
            {
                var name = $"model_{modelIndex:D2}_frame_{physicalFrame:D5}.glb";
                Add(name, () =>
                {
                    token.ThrowIfCancellationRequested();
                    var positions = sourcePose.ReadGlbFrame(physicalFrame, token);
                    var document = BuildFrameDocument(model, positions, page, faces);
                    var (bytes, _) = ModelExportService.BuildGlbBytes(document);
                    bytes ??= EmptyGlb(document.Name);
                    using var stream = new MemoryStream(bytes);
                    var saved = ModelRoot.ReadGLB(stream);
                    var exported = saved.LogicalMeshes.SelectMany(mesh => mesh.Primitives)
                        .Sum(primitive => primitive.GetTriangleIndices().Count());
                    var bases = GbaThps4RiderGeometryWriter.PartBases(model);
                    var omitted = Enumerable.Range(0, faces.Length).Where(index =>
                    {
                        var face = faces[index].Face;
                        return ModelDocumentGeometryAdapter.IsDegenerate(positions[bases[face.Part] + face.V0],
                            positions[bases[face.Part] + face.V1], positions[bases[face.Part] + face.V2]);
                    }).ToArray();
                    if (exported + omitted.Length != faces.Length)
                    {
                        throw new InvalidDataException("Saved animation pose has unexplained triangle loss");
                    }

                    var frameOffset = model.PoseOffset + physicalFrame * model.FrameStride;
                    frames.Add(new Frame(physicalFrame, name, frameOffset, model.Data.AsSpan(frameOffset, 4).ToArray(),
                        faces.Length, exported, omitted, Hash(bytes)));
                    return bytes;
                });
            }

            Add("zodiac-animation-manifest.json", () =>
            {
                var frameNames = frames.ToDictionary(frame => frame.PhysicalFrame, frame => frame.OutputName);
                var manifest = new Manifest(1, new Carrier(Path.GetFileName(input), Hash(prcBytes), prcBytes.Length),
                    new Carrier(Path.GetFileName(archive), Hash(archiveBytes), archiveBytes.Length), bank.Source,
                    textureSource,
                    modelIndex, modelEntry.Offset, modelEntry.StoredSize, modelEntry.EncodedSize, clock.ModelSha256,
                    ExportGeometryPolicy,
                    timeline, appearance?.SelectedOutfit, appearance?.SelectedBoard, faces, frames.ToArray(),
                    timeline.Samples.Select((sample, index) => new SampleOutput(index, sample.Update,
                        sample.GlobalCounter,
                        sample.PhysicalFrame!.Value, frameNames[sample.PhysicalFrame.Value])).ToArray());
                return JsonSerializer.SerializeToUtf8Bytes(manifest, ZodiacAnimationJsonContext.Default.Manifest);
            });
            ZodiacActorSceneCommand.PublishOutputs(planned, protectedSources, token);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ZodiacAnimation.Completed", timeline.Samples.Length, distinct.Length, Markup.Escape(root)));
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.ZodiacAnimation.Guidance"));
            return 0;

            void Add(string relative, Func<byte[]> content)
            {
                var path = ArchiveExtractionPath.GetContainedPath(root, relative, "Zodiac animation");
                if (!destinations.Add(path))
                {
                    throw new InvalidDataException("Duplicate animation output path");
                }

                protectedSources.RejectAliases(path);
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

    internal static ModelDocument BuildFrameDocument(GbaThps4RiderModel.ModelInfo model, Vector3[] positions,
        GbaRiderPage? page, IReadOnlyList<ZodiacRiderAppearance.SelectedFace> faces)
    {
        var document = new ModelDocument { Name = $"zodiac_model_{model.Index:D2}", PreserveVertexNormals = true };
        GbaThps4RiderGeometryWriter.Populate(document, model, page, poseReader: _ => positions,
            selectedFaces: faces.Select(face => face.Face).ToArray());
        return document;
    }

    internal static ZodiacRiderAppearance.SelectedFace[] OrdinaryFaces(GbaThps4RiderModel.ModelInfo model)
    {
        var faces = GbaThps4RiderModel.ReadFaces(model);
        var indices = new int[model.Parts.Count];
        return faces.Select((face, index) => new ZodiacRiderAppearance.SelectedFace(face.Part, indices[face.Part]++,
            model.FaceBankOffset + index * 12, false, face)).ToArray();
    }

    internal static int[] ParseNumbers(string values, bool counters)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length > 65536)
        {
            throw new ArgumentException("Animation number list exceeds its input bound");
        }

        var fields = values.Split(',');
        if (fields.Length is < 1 or > ZodiacAnimationTimeline.MaximumSamples)
        {
            throw new ArgumentException("Select 1..4096 literal samples");
        }

        var result = fields.Select(field =>
            int.TryParse(field, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new ArgumentException("Samples must be literal signed integers")).ToArray();
        if (!counters)
        {
            for (var index = 0; index < result.Length; index++)
            {
                if ((uint)result[index] > ZodiacAnimationTimeline.MaximumUpdate ||
                    (index > 0 && result[index] < result[index - 1]))
                {
                    throw new ArgumentException("Updates must be nondecreasing and within 0..65536");
                }
            }
        }

        return result;
    }

    internal static byte[] EmptyGlb(string name)
    {
        using var jsonStream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(jsonStream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("asset");
            writer.WriteString("version", "2.0");
            writer.WriteEndObject();
            writer.WriteNumber("scene", 0);
            writer.WriteStartArray("scenes");
            writer.WriteStartObject();
            writer.WriteString("name", name);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        var json = jsonStream.ToArray();
        var padded = (json.Length + 3) & ~3;
        var result = new byte[20 + padded];
        BinaryPrimitives.WriteUInt32LittleEndian(result, 0x46546C67);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8), result.Length);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12), padded);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), 0x4E4F534A);
        result.AsSpan(20).Fill(32);
        json.CopyTo(result, 20);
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

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record Carrier(string Name, string Sha256, int Bytes);

    internal sealed record Resource(string Name, long Offset, long StoredBytes, string DecodedSha256);

    internal sealed record Frame(
        int PhysicalFrame,
        string OutputName,
        int FrameOffset,
        byte[] FrameHeader,
        int SubmittedFaces,
        int ExportedTriangles,
        int[] OmittedSelectedFaceIndices,
        string GlbSha256);

    internal sealed record SampleOutput(
        int SampleIndex,
        int Update,
        int? GlobalCounter,
        int PhysicalFrame,
        string OutputName);

    internal sealed record Manifest(
        int SchemaVersion,
        Carrier Prc,
        Carrier Archive,
        Resource ModelBank,
        Resource? TextureBank,
        int ModelIndex,
        int ModelOffset,
        int ModelStoredBytes,
        int ModelEncodedBytes,
        string ModelSha256,
        string GeometryPolicy,
        ZodiacAnimationTimeline.Result Timeline,
        ZodiacRiderAppearance.Outfit? Outfit,
        ZodiacRiderAppearance.Board? Board,
        ZodiacRiderAppearance.SelectedFace[] SelectedFaces,
        Frame[] Frames,
        SampleOutput[] Samples);
}
