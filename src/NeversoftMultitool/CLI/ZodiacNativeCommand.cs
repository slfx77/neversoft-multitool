using System.Buffers.Binary;
using System.CommandLine;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports native Zodiac collision/rail records and authored occlusion masks.</summary>
public static class ZodiacNativeCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "Tony Hawk 4.prc from the Zodiac release" };
        var output = new Option<string?>("-o", "--output")
        { Description = "Output directory for native records, masks and source manifest" };
        var sceneArt = new Option<string?>("--scene-art")
        {
            Description = "Optional matching THSL.dat: export eight original scene PNGs with source-projected rail SVGs"
        };
        var command = new Command("zodiac-native",
            "Export verified Zodiac collision/rail data and occlusion masks from its PRC");
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(sceneArt);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output),
            token: token, sceneArt: result.GetValue(sceneArt))));
        return command;
    }

    internal static int Execute(
        string input,
        string? outputDirectory,
        string? sceneArt = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var inputStream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bytes = ReadSnapshot(inputStream, 16 * 1024 * 1024, token);
            using var artStream = sceneArt == null
                ? null
                : new FileStream(sceneArt, FileMode.Open, FileAccess.Read, FileShare.Read);
            var source = ZodiacNativeData.Parse(bytes, token);
            var projections = ZodiacProjection.ReadProfiles(source.ArmImage, token);
            var artBytes = artStream == null ? null : ReadSnapshot(artStream, 128 * 1024 * 1024, token);
            var bindings = artBytes == null
                ? null
                : ZodiacProjection.ReadSceneArchive(source.ArmImage, artBytes, token);
            var protectedSources = SourceSafeOutputFile.PrepareSources(CollectSources([input, sceneArt], token), token);
            var root = Path.GetFullPath(outputDirectory ??
                                        Path.Combine("TestOutput",
                                            Path.GetFileNameWithoutExtension(input) + "-zodiac-native"));
            var outputs = new List<(string Path, Func<byte[]> Content)>();
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var level in source.Levels)
            {
                foreach (var block in Blocks(level))
                {
                    Add(level.Name + "/" + block.Name + ".bin", () => block.Data);
                }

                Add(level.Name + "/rails.bin", () => level.Rails.SelectMany(rail => rail.Data).ToArray());
                if (level.Mask != null)
                {
                    var mask = level.Mask;
                    Add(level.Name + "/occlusion.png", () => ImageWriter.WritePngToMemory(mask.Width, mask.Height,
                        ZodiacNativeData.RenderOcclusion(mask, token)));
                }
            }

            foreach (var binding in bindings ?? [])
            {
                if (!binding.DimensionsMatch)
                {
                    continue; // Shop artwork is a separate atlas.
                }

                var level = source.Levels.Single(level => level.Index == binding.Projection.Index);
                Add(level.Name + "/scene.png", () =>
                {
                    var image = ZodiacScene.Render(binding.Scene, token: token);
                    return ImageWriter.WritePngToMemory(image.Width, image.Height, image.Rgba);
                });
                Add(level.Name + "/rails.svg", () => ZodiacProjection.WriteRailSvg(binding.Projection, level, token));
            }

            var manifest = BuildManifest(input, bytes, source, projections, bindings, sceneArt, artBytes);
            Add("zodiac-native-manifest.json", () => manifest);
            foreach (var output in outputs)
            {
                token.ThrowIfCancellationRequested();
                var content = output.Content();
                SourceSafeOutputFile.WriteTransactionally(output.Path, protectedSources,
                    temporary => File.WriteAllBytes(temporary, content), token);
            }

            AnsiConsole.MarkupLine(
                $"Exported [green]{source.Levels.Count}[/] native level records, [green]{source.Levels.Sum(level => level.Rails.Count)}[/] rails and [green]{source.Levels.Count(level => level.Mask != null)}[/] occlusion masks to [green]{Markup.Escape(root)}[/]");
            AnsiConsole.MarkupLine(
                "[grey]Rail projection uses the verified native origin and integer routine. SVGs retain every recorded gate state; occlusion PNGs remain coverage unions. Collision height routines and actor/sky placement remain separate work.[/]");
            return 0;

            void Add(string relative, Func<byte[]> content)
            {
                var path = ArchiveExtractionPath.GetContainedPath(root, relative, "Zodiac native data");
                if (!unique.Add(path))
                {
                    throw new InvalidDataException("Duplicate Zodiac native output path");
                }

                protectedSources.RejectAliases(path);
                outputs.Add((path, content));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static IEnumerable<ZodiacNativeData.Block> Blocks(ZodiacNativeData.Level level)
    {
        yield return level.CellGrid;
        yield return level.CellRecords;
        yield return level.Surfaces;
        yield return level.RailNodes;
        if (level.Mask != null)
        {
            foreach (var block in level.Mask.Blocks)
            {
                yield return block;
            }

            if (level.Mask.DepthTable != null)
            {
                yield return level.Mask.DepthTable;
            }
        }
    }

    internal static byte[] BuildManifest(string input, byte[] bytes, ZodiacNativeData.Source source,
        IReadOnlyList<ZodiacProjection.Profile>? projections = null,
        IReadOnlyList<ZodiacProjection.SceneBinding>? bindings = null, string? sceneArt = null, byte[]? artBytes = null)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("schemaVersion", 2);
            w.WriteString("source", Path.GetFileName(input));
            w.WriteString("sourceSha256", Hash(bytes));
            w.WriteString("armSha256", Hash(source.ArmImage));
            w.WriteNumber("armResourceOffset", source.ResourceOffset);
            w.WriteNumber("armResourceStoredBytes", source.ResourceSize);
            w.WriteNumber("armDecodedBytes", source.ArmImage.Length);
            w.WriteString("offsetBasis", "All level offsets refer to the decompressed ARMZ image");
            w.WriteString("limitations",
                "Collision height functions and their initialization are not executed; actor raster origin/scale and sky bindings remain unresolved. Native raw coordinates project to the unscrolled baked image. Rail states remain explicit; no arc/ground path is invented. Occlusion exports remain authored coverage unions rather than a selected runtime depth/gate result.");
            if (sceneArt != null && artBytes != null)
            {
                w.WriteString("sceneArchiveSource", Path.GetFileName(sceneArt));
                w.WriteString("sceneArchiveSha256", Hash(artBytes));
            }

            w.WriteString("projectionArithmetic",
                "ARM 0x15330: signed 32-bit wrapping; U=originU+Y-X; V=originV+truncateTowardZero((X+Y)/2)-Z; D=-X-Y. Image coordinates are U>>8,V>>8. The signed sum wraps before halving.");
            w.WriteString("riderOcclusionCaller",
                "ARM 0x5FCA8: predicate U=imageX; V=(D+255)>>8, minus 3 for actor state byte 3 or minus 9 for state byte 5. These actor states are distinct from rail gate indices. ARM 0x5A1B0 chooses the first enabled passing object in the selected cell chain; final-profile lookahead remains unevaluated. No actor state or gate values are selected by this export.");
            w.WriteString("collisionCellLayout",
                "12 bytes: s32 base height at 0, u16 surface index at 4, u16 material at 6, u16 rail-node index at 8 (65535 means none), shape byte at 10; all source bytes retained");
            w.WriteString("surfaceLayout",
                "40-byte native objects including three function pointers and seven parameter words; raw bytes are before runtime initialization");
            w.WriteString("railNodeLayout", "8 bytes: u32 ARM-relative rail offset and next-node offset; zero is null");
            w.WriteString("railLayout",
                "48 bytes: two handler offsets, u32 flags, then three signed integer XYZ triples; rails.bin concatenates records in ascending source-offset order");
            w.WriteString("coordinateEvidence",
                "Flags and all nine coordinate words match GBA THPS4 byte-for-byte. Native ARM 0x15330 and its source origin setter establish the unscrolled image projection; raw coordinates are retained without a portable 3D unit conversion");
            w.WriteStartArray("levels");
            foreach (var level in source.Levels)
            {
                w.WriteStartObject();
                w.WriteNumber("index", level.Index);
                w.WriteString("name", level.Name);
                w.WriteNumber("parentOffset", level.ParentOffset);
                var projection = projections?.Single(item => item.Index == level.Index);
                var binding = bindings?.Single(item => item.Projection.Index == level.Index);
                if (projection != null)
                {
                    w.WriteStartObject("projection");
                    w.WriteNumber("routineOffset", ZodiacProjection.ProjectionRoutineOffset);
                    w.WriteNumber("definitionOffset", projection.DefinitionOffset);
                    w.WriteNumber("originOffset", projection.OriginOffset);
                    w.WriteNumber("originU", projection.OriginU);
                    w.WriteNumber("originV", projection.OriginV);
                    w.WriteNumber("nativeImageWidth", projection.ImageWidth);
                    w.WriteNumber("nativeImageHeight", projection.ImageHeight);
                    if (binding != null)
                    {
                        w.WriteString("sceneMember", binding.Entry.FullName);
                        w.WriteNumber("sceneOffset", binding.Entry.Offset);
                        w.WriteNumber("sceneStoredBytes", binding.Entry.Size);
                        w.WriteString("sceneDecodedSha256", Hash(binding.Scene.Data));
                        w.WriteNumber("sceneWidth", binding.Scene.Width);
                        w.WriteNumber("sceneHeight", binding.Scene.Height);
                        w.WriteBoolean("dimensionsMatch", binding.DimensionsMatch);
                        if (binding.DimensionsMatch)
                        {
                            w.WriteString("sceneOutputName", level.Name + "/scene.png");
                            w.WriteString("railOutputName", level.Name + "/rails.svg");
                        }
                        else
                        {
                            w.WriteString("unmatchedReason",
                                "Native shop parent is 240x160; its 480x960 scene member is an atlas. No scene projection overlay is assigned.");
                        }
                    }

                    w.WriteEndObject();
                }

                w.WriteNumber("collisionHeaderOffset", level.HeaderOffset);
                w.WriteNumber("cellsWide", level.Width);
                w.WriteNumber("cellsHigh", level.Height);
                w.WriteNumber("cellRecordSpanCount", level.CellRecords.Data.Length / 12);
                w.WriteNumber("surfaceObjectSpanCount", level.Surfaces.Data.Length / 40);
                w.WriteNumber("railNodeSpanCount", level.RailNodes.Data.Length / 8);
                w.WriteString("spanMeaning",
                    "Pools cover through the greatest referenced index; bytes after those spans are not assigned an inferred role");
                w.WriteStartArray("blocks");
                foreach (var block in Blocks(level))
                {
                    w.WriteStartObject();
                    w.WriteString("name", block.Name);
                    w.WriteString("outputName", level.Name + "/" + block.Name + ".bin");
                    w.WriteNumber("offset", block.Offset);
                    w.WriteNumber("storedBytes", block.StoredSize);
                    w.WriteNumber("decodedBytes", block.Data.Length);
                    w.WriteBoolean("lz77", block.Compressed);
                    w.WriteString("decodedSha256", Hash(block.Data));
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                if (level.Mask != null)
                {
                    w.WriteStartObject("occlusion");
                    w.WriteNumber("tableOffset", level.Mask.TableOffset);
                    w.WriteNumber("width", level.Mask.Width);
                    w.WriteNumber("height", level.Mask.Height);
                    w.WriteString("outputName", level.Name + "/occlusion.png");
                    w.WriteString("meaning",
                        "Union of authored one-bit coverage; white covered, transparent uncovered. This is not a runtime draw-order simulation.");
                    w.WriteString("objectLayout",
                        "12 bytes: unsigned left/top/right/bottom at 0..3, grid row stride at4, terminal flag at5, runtime gate index at6, reserved byte at7, u16 grid byte offset at8, u16 depth-profile byte offset at10 (low bits cleared by native code)");
                    w.WriteString("depthPredicate",
                        "For the rider caller U is projected image X, V is the rounded ground depth plus the explicit actor-state adjustment documented at the manifest root. Point count includes the first absolute pair. Advance signed delta pairs while U >= segment end; within a segment accept when deltaV*(U-startU) <= deltaU*(V-startV), using signed 32-bit arithmetic. Below StartU reject. At or beyond the final endpoint native lookahead reaches neighboring records; this reader reports evaluation unavailable there. Runtime gate state is an additional condition.");
                    w.WriteStartArray("depthProfiles");
                    foreach (var profile in level.Mask.DepthProfiles ?? [])
                    {
                        w.WriteStartObject();
                        w.WriteNumber("relativeOffset", profile.RelativeOffset);
                        w.WriteNumber("offset", profile.Offset);
                        w.WriteNumber("startU", profile.StartU);
                        w.WriteNumber("startV", profile.StartV);
                        w.WriteString("sha256", Hash(profile.Data));
                        w.WriteStartArray("steps");
                        foreach (var step in profile.Steps)
                        {
                            w.WriteStartArray();
                            w.WriteNumberValue(step.DeltaU);
                            w.WriteNumberValue(step.DeltaV);
                            w.WriteEndArray();
                        }

                        w.WriteEndArray();
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                    w.WriteStartArray("objects");
                    var objects = level.Mask.Blocks[1];
                    for (var i = 0; i < objects.Data.Length / 12; i++)
                    {
                        var rec = objects.Data.AsSpan(i * 12, 12);
                        w.WriteStartObject();
                        w.WriteNumber("index", i);
                        w.WriteNumber("decodedByteOffset", i * 12);
                        w.WriteStartArray("bounds");
                        for (var j = 0; j < 4; j++)
                        {
                            w.WriteNumberValue(rec[j]);
                        }

                        w.WriteEndArray();
                        w.WriteNumber("gridStride", rec[4]);
                        w.WriteBoolean("terminal", rec[5] != 0);
                        w.WriteNumber("runtimeGateIndex", rec[6]);
                        w.WriteNumber("gridByteOffset", BinaryPrimitives.ReadUInt16LittleEndian(rec[8..]) & ~1);
                        w.WriteNumber("depthProfileRelativeOffset",
                            BinaryPrimitives.ReadUInt16LittleEndian(rec[10..]) & ~1);
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                    w.WriteEndObject();
                }

                w.WriteStartArray("rails");
                foreach (var rail in level.Rails)
                {
                    w.WriteStartObject();
                    w.WriteNumber("offset", rail.Offset);
                    w.WriteString("kind", rail.Kind);
                    w.WriteNumber("snapHandler", rail.SnapHandler);
                    w.WriteNumber("tangentHandler", rail.TangentHandler);
                    w.WriteNumber("flags", rail.Flags);
                    w.WriteNumber("enableIndex", rail.Flags >> 8);
                    Point("p0", rail.P0);
                    Point("p1", rail.P1);
                    Point("centre", rail.Centre);
                    if (projection != null)
                    {
                        w.WriteStartObject("projected");
                        Projected("p0", projection.ProjectRaw(rail.P0));
                        Projected("p1", projection.ProjectRaw(rail.P1));
                        Projected("centre", projection.ProjectRaw(rail.Centre));
                        w.WriteEndObject();
                    }

                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteStartArray("cellRailOffsets");
                foreach (var pointers in level.CellRails)
                {
                    w.WriteStartArray();
                    foreach (var pointer in pointers)
                    {
                        w.WriteNumberValue(pointer);
                    }

                    w.WriteEndArray();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();

            void Projected(string name, ZodiacProjection.ProjectedPoint point)
            {
                w.WriteStartObject(name);
                w.WriteNumber("fixedU", point.FixedU);
                w.WriteNumber("fixedV", point.FixedV);
                w.WriteNumber("fixedDepth", point.FixedDepth);
                w.WriteNumber("imageX", point.ImageX);
                w.WriteNumber("imageY", point.ImageY);
                w.WriteNumber("occlusionDepth", point.OcclusionDepth);
                w.WriteEndObject();
            }

            void Point(string name, ZodiacNativeData.Point point)
            {
                w.WriteStartArray(name);
                w.WriteNumberValue(point.X);
                w.WriteNumberValue(point.Y);
                w.WriteNumberValue(point.Z);
                w.WriteEndArray();
            }
        }

        return stream.ToArray();
    }

    internal static byte[] ReadSnapshot(Stream stream, int maximumBytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var length = stream.Length;
        if (length < 0 || length > maximumBytes)
        {
            throw new InvalidDataException("Zodiac input exceeds its snapshot size bound");
        }

        var bytes = new byte[(int)length];
        var position = 0;
        while (position < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            var count = stream.Read(bytes, position, Math.Min(65536, bytes.Length - position));
            if (count == 0)
            {
                throw new InvalidDataException("Zodiac input changed length during its snapshot read");
            }

            position += count;
        }

        token.ThrowIfCancellationRequested();
        if (stream.ReadByte() != -1)
        {
            throw new InvalidDataException("Zodiac input grew during its snapshot read");
        }

        return bytes;
    }

    private static string[] CollectSources(IEnumerable<string?> selectedPaths, CancellationToken token)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = selectedPaths.Where(path => path != null)
            .Select(path => Path.GetDirectoryName(Path.GetFullPath(path!))!)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach (var directory in directories)
        {
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                if (!files.Add(path))
                {
                    continue;
                }

                if (files.Count > 16384)
                {
                    throw new InvalidDataException("Zodiac adjacent-source inventory exceeds 16,384 files");
                }

                totalBytes += new FileInfo(path).Length;
                if (totalBytes > 512L * 1024 * 1024)
                {
                    throw new InvalidDataException("Zodiac adjacent-source inventory exceeds 512 MiB");
                }
            }
        }

        return files.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
