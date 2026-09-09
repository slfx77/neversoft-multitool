using System.CommandLine;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;
using SharpGLTF.Schema2;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class MascotModelCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "An MBAC model or a directory of extracted models" };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/mascot-models",
            Description = "GLB and raw source metadata directory"
        };
        var texture = new Option<string?>("--texture")
        { Description = "Explicit 8-bit BMP texture for one model; no filename binding is inferred" };
        var mask = new Option<uint>("--pattern-mask")
        {
            DefaultValueFactory = _ => 0,
            Description = "Visible pattern bits; 0 keeps the unconditional pattern, bit i enables pattern i"
        };
        var action = new Option<string?>("--action")
        { Description = "Explicit MTRA binding for one model; export one source-frame pose" };
        var actionIndex = new Option<int>("--action-index")
        { DefaultValueFactory = _ => 0, Description = "MTRA action index (default 0)" };
        var frame = new Option<double?>("--frame")
        {
            Description = "Inclusive MTRA source-frame position, including fractions (default 0); this is not seconds"
        };
        var command = new Command("mascot-model",
            "Export Mascot Capsule MBAC models or explicit MTRA poses in source model coordinates");
        command.Arguments.Add(input);
        foreach (var option in new Option[] { output, texture, mask, action, actionIndex, frame })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            var actionPath = result.GetValue(action);
            var sourceFrame = result.GetValue(frame);
            var selected = actionPath != null || sourceFrame != null || result.GetValue(actionIndex) != 0
                ? new PoseOptions(actionPath ?? "", result.GetValue(actionIndex), sourceFrame ?? 0)
                : null;
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
                result.GetValue(texture), result.GetValue(mask), token: token, pose: selected));
        });
        return command;
    }

    internal static int Execute(
        string input,
        string output,
        string? textureInput = null,
        uint patternMask = 0,
        PoseOptions? pose = null,
        CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            input = Path.GetFullPath(input);
            output = Path.GetFullPath(output);
            var directory = Directory.Exists(input) ? input : Path.GetDirectoryName(input)!;
            if (!Directory.Exists(directory) || (!Directory.Exists(input) && !File.Exists(input)))
            {
                throw new FileNotFoundException("Expected an MBAC file or extracted model directory", input);
            }

            var sources = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Take(16_385).ToArray();
            if (sources.Length > 16_384 || sources.Sum(path => new FileInfo(path).Length) > 256L * 1024 * 1024)
            {
                throw new InvalidDataException("Mascot source inventory exceeds 16,384 files or 256 MiB");
            }

            var files = Directory.Exists(input)
                ? sources.Where(path => Path.GetExtension(path).Equals(".mbac", StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.Ordinal).ToArray()
                : [input];
            if (files.Length is 0 or > 4096 ||
                files.Any(path => new FileInfo(path).Length > MascotCapsuleModel.MaximumFileSize))
            {
                throw new InvalidDataException("Expected 1–4,096 MBAC files, each at most 4 MiB");
            }

            if (textureInput != null && files.Length != 1)
            {
                throw new ArgumentException("--texture is an explicit binding for exactly one model");
            }

            byte[]? textureBytes = null;
            MascotCapsuleTexture? texture = null;
            if (textureInput != null)
            {
                textureInput = Path.GetFullPath(textureInput);
                if (new FileInfo(textureInput).Length > 4 * 1024 * 1024)
                {
                    throw new InvalidDataException("Mascot texture exceeds 4 MiB");
                }

                textureBytes = File.ReadAllBytes(textureInput);
                texture = MascotCapsuleTexture.Parse(textureBytes);
            }

            PoseInput? poseInput = null;
            if (pose != null)
            {
                if (string.IsNullOrWhiteSpace(pose.ActionPath))
                {
                    throw new ArgumentException("--frame and --action-index require an explicit --action MTRA file");
                }

                if (files.Length != 1)
                {
                    throw new ArgumentException("--action is an explicit binding for exactly one model");
                }

                pose = pose with { ActionPath = Path.GetFullPath(pose.ActionPath) };
                if (new FileInfo(pose.ActionPath).Length > MascotCapsuleActionTable.MaximumBytes)
                {
                    throw new InvalidDataException("MTRA resource exceeds 4 MiB");
                }

                var actionBytes = File.ReadAllBytes(pose.ActionPath);
                var table = MascotCapsuleActionTable.Parse(actionBytes, token);
                table.PatternAt(pose.ActionIndex, pose.Frame,
                    patternMask); // Validate selection before building any output.
                poseInput = new PoseInput(pose, actionBytes, table, patternMask);
            }

            var protectedSources =
                SourceSafeOutputFile.PrepareSources(sources.Append(textureInput).Append(pose?.ActionPath), token);
            var planned = new List<(string Path, byte[] Bytes)>();
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long plannedBytes = 0;
            var totalTriangles = 0;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                var data = File.ReadAllBytes(file);
                var model = MascotCapsuleModel.Parse(data, token);
                var relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
                var stem = Path.ChangeExtension(relative, null);
                var selectedMask = poseInput == null
                    ? patternMask
                    : poseInput.Table.PatternAt(
                        poseInput.Options.ActionIndex, poseInput.Options.Frame, patternMask);
                var document = poseInput == null
                    ? MascotCapsuleGeometryWriter.BuildDocument(model, Path.GetFileNameWithoutExtension(file), texture,
                        patternMask, token)
                    : MascotCapsuleGeometryWriter.BuildPosedDocument(model, poseInput.Table,
                        poseInput.Options.ActionIndex, poseInput.Options.Frame,
                        Path.GetFileNameWithoutExtension(file), texture, patternMask, token);
                var (bytes, triangles) = ModelExportService.BuildGlbBytes(document);
                if (bytes == null || bytes.Length == 0)
                {
                    throw new InvalidDataException($"Selected pattern mask yields no exportable geometry: {relative}");
                }

                using var glbStream = new MemoryStream(bytes);
                var saved = ModelRoot.ReadGLB(glbStream);
                var exportedTriangles = saved.LogicalMeshes.SelectMany(mesh => mesh.Primitives)
                    .Sum(primitive => primitive.GetTriangleIndices().Count());
                var transforms = poseInput == null
                    ? model.BuildStaticBoneTransforms()
                    : model.BuildPosedBoneTransforms(poseInput.Table.Evaluate(poseInput.Options.ActionIndex,
                        poseInput.Options.Frame));
                var omitted = FindCoincidentTriangles(model, selectedMask, transforms);
                if (exportedTriangles + omitted.Count != triangles)
                {
                    throw new InvalidDataException(
                        $"GLB triangle loss is not explained by coincident positions: {relative}");
                }

                Add(stem + ".glb", bytes);
                Add(stem + ".json", Manifest(relative, data, model, selectedMask, triangles, exportedTriangles, omitted,
                    bytes, textureInput, textureBytes, texture, poseInput));
                totalTriangles += exportedTriangles;
            }

            foreach (var item in planned)
            {
                token.ThrowIfCancellationRequested();
                protectedSources.RejectAliases(item.Path);
            }

            foreach (var item in planned)
            {
                SourceSafeOutputFile.WriteTransactionally(item.Path, protectedSources,
                    temporary => File.WriteAllBytes(temporary, item.Bytes), token);
            }

            AnsiConsole.MarkupLine($"Exported [green]{files.Length}[/] Mascot models ({totalTriangles:N0} triangles).");
            AnsiConsole.MarkupLine("[grey]Source model coordinates; " +
                                   (poseInput == null ? "stored static pose" : "explicit MTRA source-frame pose") +
                                   "; no track placement or playback rate inferred. " +
                                   "Textures require an explicit binding. Add/subtract blend and native lighting are portable previews; raw flags remain in JSON.[/]");
            return 0;

            void Add(string relative, byte[] bytes)
            {
                var path = ArchiveExtractionPath.GetContainedPath(output, relative, "Mascot model export");
                if (!destinations.Add(path))
                {
                    throw new InvalidDataException("Mascot outputs resolve to duplicate destinations");
                }

                plannedBytes += bytes.Length;
                if (plannedBytes > 512L * 1024 * 1024)
                {
                    throw new InvalidDataException("Mascot export batch exceeds 512 MiB");
                }

                planned.Add((path, bytes));
            }
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine($"[red]Mascot model export failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static List<(int PolygonIndex, int[] Corners, int[] VertexIndices)> FindCoincidentTriangles(
        MascotCapsuleModel model, uint mask, Matrix4x4[] transforms)
    {
        var positions = new Vector3[model.Vertices.Length];
        for (var index = 0; index < model.Bones.Length; index++)
        {
            var bone = model.Bones[index];
            for (var vertex = bone.VertexStart; vertex < bone.VertexStart + bone.VertexCount; vertex++)
            {
                positions[vertex] = Vector3.Transform(model.Vertices[vertex].ToVector3(), transforms[index]);
            }
        }

        var result = new List<(int PolygonIndex, int[] Corners, int[] VertexIndices)>();
        for (var index = 0; index < model.Polygons.Length; index++)
        {
            var polygon = model.Polygons[index];
            if (!MascotCapsuleGeometryWriter.IsPatternVisible(polygon.PatternIndex, mask))
            {
                continue;
            }

            Add([0, 1, 2]);
            if (polygon.Indices.Length == 4)
            {
                Add([2, 1, 3]);
            }

            void Add(int[] corners)
            {
                var ids = corners.Select(corner => polygon.Indices[corner]).ToArray();
                var a = positions[ids[0]];
                var b = positions[ids[1]];
                var c = positions[ids[2]];
                if (a == b || b == c || c == a)
                {
                    result.Add((index, corners, ids));
                }
            }
        }

        return result;
    }

    private static byte[] Manifest(string source, byte[] bytes, MascotCapsuleModel model, uint mask,
        int submittedTriangles, int exportedTriangles,
        List<(int PolygonIndex, int[] Corners, int[] VertexIndices)> omitted,
        byte[] glb, string? texturePath, byte[]? textureBytes, MascotCapsuleTexture? texture, PoseInput? pose)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("schemaVersion", 1);
            w.WriteString("format", "MBAC v5");
            w.WriteString("source", source);
            w.WriteNumber("sourceBytes", bytes.Length);
            w.WriteString("sourceSha256", Hash(bytes));
            w.WriteString("glbSha256", Hash(glb));
            w.WriteNumber("submittedTriangles", submittedTriangles);
            w.WriteNumber("exportTriangles", exportedTriangles);
            w.WriteNumber("patternMask", mask);
            w.WriteStartArray("omittedCoincidentTriangles");
            foreach (var row in omitted)
            {
                w.WriteStartObject();
                w.WriteNumber("sourcePolygonIndex", row.PolygonIndex);
                Array("corners", row.Corners);
                Array("sourceVertexIndices", row.VertexIndices);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteString("normalPolicy", model.Normals.Length > 0
                ? "Transformed and normalized source normals preserved without coincident-position smoothing"
                : "No source normals; generated face normals receive generic coincident-position smoothing as a portable preview");
            w.WriteString("coordinates", pose == null
                ? "Original local-model coordinates; parent x stored bone, no action or track transform"
                : "Original local-model coordinates; parent x stored bone x action at the explicit source frame, no track transform");
            if (pose != null)
            {
                WritePose(w, pose);
            }

            w.WriteString("materialPolicy",
                "Double-sided and palette-index-zero key preserved. Half blend uses alpha 0.5; add/subtract use ordinary alpha blend. Native lighting, specular and Effect3D are not reproduced.");
            w.WriteString("uvPolicy",
                texture == null
                    ? "Unbound integer pixel UVs preserved"
                    : "Raw UV divided by texture dimensions; nearest sampling, clamp-to-edge, no vertex half-pixel shift");
            if (texture != null)
            {
                w.WriteStartObject("texture");
                w.WriteString("source", texturePath);
                w.WriteString("sha256", Hash(textureBytes!));
                w.WriteNumber("width", texture.Width);
                w.WriteNumber("height", texture.Height);
                w.WriteNumber("keyPaletteIndex", 0);
                w.WriteEndObject();
            }

            Array("formats", model.Formats.Select(value => (int)value));
            w.WriteNumber("triangleCount", model.TriangleCount);
            w.WriteNumber("quadCount", model.QuadCount);
            w.WriteStartObject("offsets");
            w.WriteNumber("vertices", model.VertexOffset);
            w.WriteNumber("normals", model.NormalOffset);
            w.WriteNumber("polygons", model.PolygonOffset);
            w.WriteNumber("bones", model.BoneOffset);
            w.WriteNumber("footer", model.FooterOffset);
            w.WriteEndObject();
            w.WriteStartObject("polygonBits");
            w.WriteNumber("material", model.MaterialBits);
            w.WriteNumber("index", model.IndexBits);
            w.WriteNumber("uv", model.UvBits);
            w.WriteEndObject();
            w.WriteStartArray("patterns");
            for (var i = 0; i < model.Patterns.Length; i++)
            {
                var pattern = model.Patterns[i];
                w.WriteStartObject();
                w.WriteNumber("index", i);
                w.WriteNumber("mask", i == 0 ? 0u : 1u << i);
                w.WriteBoolean("selected", MascotCapsuleGeometryWriter.IsPatternVisible(i, mask));
                w.WriteNumber("triangles", pattern.TriangleCount);
                w.WriteNumber("quads", pattern.QuadCount);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            Vectors("vertices", model.Vertices);
            Vectors("normals", model.Normals);
            w.WriteStartArray("polygons");
            foreach (var polygon in model.Polygons)
            {
                w.WriteStartObject();
                w.WriteNumber("bitOffset", polygon.BitOffset);
                w.WriteNumber("material", polygon.Material);
                w.WriteNumber("patternIndex", polygon.PatternIndex);
                w.WriteNumber("textureIndex", polygon.TextureIndex);
                Array("indices", polygon.Indices);
                w.WriteStartArray("uv");
                foreach (var uv in polygon.Uv)
                {
                    w.WriteStartArray();
                    w.WriteNumberValue(uv.U);
                    w.WriteNumberValue(uv.V);
                    w.WriteEndArray();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("bones");
            foreach (var bone in model.Bones)
            {
                w.WriteStartObject();
                w.WriteNumber("offset", bone.Offset);
                w.WriteNumber("vertexStart", bone.VertexStart);
                w.WriteNumber("vertexCount", bone.VertexCount);
                w.WriteNumber("parent", bone.Parent);
                Array("affineRaw", bone.AffineRaw.Select(value => (int)value));
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("padding");
            foreach (var pad in model.SectionPadding)
            {
                w.WriteStartObject();
                w.WriteNumber("bitOffset", pad.BitOffset);
                w.WriteNumber("bitCount", pad.BitCount);
                w.WriteNumber("value", pad.Value);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteString("footerHex", Convert.ToHexStringLower(model.Footer));
            w.WriteString("footerInterpretation", "Opaque; no integrity or semantic claim");
            w.WriteEndObject();

            void Array(string name, IEnumerable<int> values)
            {
                w.WriteStartArray(name);
                foreach (var value in values)
                {
                    w.WriteNumberValue(value);
                }

                w.WriteEndArray();
            }

            void Vectors(string name, IEnumerable<MascotCapsuleModel.IntVector> values)
            {
                w.WriteStartArray(name);
                foreach (var value in values)
                {
                    w.WriteStartArray();
                    w.WriteNumberValue(value.X);
                    w.WriteNumberValue(value.Y);
                    w.WriteNumberValue(value.Z);
                    w.WriteEndArray();
                }

                w.WriteEndArray();
            }
        }

        return stream.ToArray();
    }

    private static void WritePose(Utf8JsonWriter w, PoseInput pose)
    {
        var table = pose.Table;
        w.WriteStartObject("action");
        w.WriteString("source", pose.Options.ActionPath);
        w.WriteNumber("sourceBytes", pose.Bytes.Length);
        w.WriteString("sha256", Hash(pose.Bytes));
        w.WriteNumber("selectedAction", pose.Options.ActionIndex);
        w.WriteNumber("sourceFrame", pose.Options.Frame);
        w.WriteNumber("initialPatternMask", pose.InitialMask);
        w.WriteString("timing", "Source frames only; elapsed time and playback rate are not inferred");
        w.WriteNumber("boneCount", table.BoneCount);
        w.WriteNumber("declaredDataSize", table.DeclaredDataSize);
        Values("transformCounts", table.TransformCounts.Select(value => (int)value));
        w.WriteNumber("footerOffset", table.FooterOffset);
        w.WriteString("footerHex", Convert.ToHexStringLower(table.Footer));
        w.WriteString("footerInterpretation", "Opaque; no integrity or semantic claim");
        w.WriteStartArray("actions");
        foreach (var action in table.Actions)
        {
            w.WriteStartObject();
            w.WriteNumber("frameCount", action.FrameCount);
            w.WriteStartArray("bones");
            foreach (var bone in action.Bones)
            {
                w.WriteStartObject();
                w.WriteNumber("offset", bone.Offset);
                w.WriteNumber("type", bone.Type);
                Values("affineRaw", bone.AffineRaw?.Select(value => (int)value));
                Values("translationConstant", bone.TranslationConstant?.Select(value => (int)value));
                if (bone.RollConstant is { } roll)
                {
                    w.WriteNumber("rollConstant", roll);
                }
                else
                {
                    w.WriteNull("rollConstant");
                }

                Keys("translation", bone.Translation);
                Keys("scale", bone.Scale);
                Keys("rotationAxis", bone.RotationAxis);
                Keys("roll", bone.Roll);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("dynamicPatterns");
            foreach (var pattern in action.DynamicPatterns)
            {
                w.WriteStartObject();
                w.WriteNumber("frame", pattern.Frame);
                w.WriteNumber("mask", pattern.Mask);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();

        void Values(string name, IEnumerable<int>? values)
        {
            if (values == null)
            {
                w.WriteNull(name);
                return;
            }

            w.WriteStartArray(name);
            foreach (var value in values)
            {
                w.WriteNumberValue(value);
            }

            w.WriteEndArray();
        }

        void Keys(string name, MascotCapsuleActionTable.Key[]? keys)
        {
            if (keys == null)
            {
                w.WriteNull(name);
                return;
            }

            w.WriteStartArray(name);
            foreach (var key in keys)
            {
                w.WriteStartObject();
                w.WriteNumber("frame", key.Frame);
                Values("values", key.Values.Select(value => (int)value));
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record PoseOptions(string ActionPath, int ActionIndex = 0, double Frame = 0);

    private sealed record PoseInput(
        PoseOptions Options,
        byte[] Bytes,
        MascotCapsuleActionTable Table,
        uint InitialMask);
}
