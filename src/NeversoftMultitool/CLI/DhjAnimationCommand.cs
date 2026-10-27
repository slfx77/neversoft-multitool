using System.CommandLine;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;
using SharpGLTF.Schema2;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class DhjAnimationCommand
{
    private static readonly IReadOnlyDictionary<string, string> SourceProfile =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ct.class"] = "bdd966fcfeefe6e8ec754b87d89343c66d25d17146dfd1d0eef4a532b68a4074",
            ["x.class"] = "8580a5dff735956a8b1ae205c449dacdae4b3bd417b5bf42bf715ca0c040bf0c",
            ["af.class"] = "6802336e6c22da8c2c03ae4bda54add8a4377838d07e63f0a2639d5cc0aaa8b5",
            ["bf.class"] = "721a37cbac20b51adabc6db77cda41a2697eebd8786d9ef423918f19661ffa39",
            ["al.class"] = "8d278c60ff7e3e2a23bea11c46486d629410d89661abffc5a2276f0378ad3826",
            ["az.class"] = "9efc514e7aa29597d1ff324698b0824acfa771aa4f2421e0023d86a783a42dfb",
            ["i.class"] = "aeda7f2b0f4023d7ef37780fa4b413b0f2c926e9433cc83224390249b0456d46"
        };

    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var input = new Argument<string>("input")
        { Description = CliHelp.Get("CLI.Help.DhjAnimationCommand.Create.input.Help") };
        var model = new Option<string>("--model")
        { Required = true, Description = CliHelp.Get("CLI.Help.DhjAnimationCommand.Create.model.Help") };
        var caller = new Option<string>("--caller")
        { Required = true, Description = CliHelp.Get("CLI.Help.DhjAnimationCommand.Create.caller.Help") };
        var ticks = new Option<string>("--ticks")
        {
            DefaultValueFactory = _ => "0",
            Description = CliHelp.Get("CLI.Help.DhjAnimationCommand.Create.ticks.Help")
        };
        var first = new Option<int>("--first")
        { DefaultValueFactory = _ => 0, Description = CliHelp.Get("CLI.Help.DhjAnimationCommand.Create.first.Help") };
        var last = new Option<int?>("--last") { Description = CliHelp.Get("CLI.Help.DhjAnimationCommand.Create.last.Help") };
        var mode = new Option<int>("--mode")
        {
            DefaultValueFactory = _ => 2,
            Description = CliHelp.Get("CLI.Help.DhjAnimationCommand.Create.mode.Help")
        };
        var texture = new Option<string?>("--texture") { Description = CliHelp.Get("CLI.Help.DhjAnimationCommand.Create.texture.Help") };
        var mask = new Option<uint>("--pattern-mask")
        {
            DefaultValueFactory = _ => 0,
            Description = CliHelp.Get("CLI.Help.DhjAnimationCommand.Create.mask.Help")
        };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/dhj-animation",
            Description = CliHelp.Get("CLI.Help.DhjAnimationCommand.Create.output.Help")
        };
        var command = new Command("dhj-animation",
            CliHelp.Get("CLI.Help.DhjAnimationCommand.Create.command.Help"));
        command.Arguments.Add(input);
        foreach (var option in new Option[] { model, caller, ticks, first, last, mode, texture, mask, output })
        {
            command.Options.Add(option);
        }

        command.SetAction((result, token) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            try
            {
                var selected = new Options(result.GetValue(model)!, result.GetValue(caller)!,
                    ParseTicks(result.GetValue(ticks)!),
                    result.GetValue(first), result.GetValue(last), result.GetValue(mode), result.GetValue(texture),
                    result.GetValue(mask));
                return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!, selected, token: token));
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException
                                           or InvalidDataException)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.DhjAnimation.Failure", Markup.Escape(ex.Message)));
                return Task.FromResult(1);
            }
        });
        return command;
    }

    internal static long[] ParseTicks(string text)
    {
        if (text.Length > 65536)
        {
            throw new InvalidDataException("Tick argument exceeds its bounded size");
        }

        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > DhjAnimationTimeline.MaximumUpdates)
        {
            throw new InvalidDataException("Expected 1–4,096 source ticks");
        }

        return parts.Select(part => long.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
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
            if (limits.MaximumSourceWork is < 1 or > 2000000 || limits.MaximumTexturePixels is < 1
                                                                 or > 64L * 1024 * 1024
                                                             || limits.MaximumOutputBytes is < 1
                                                                 or > 512L * 1024 * 1024)
            {
                throw new InvalidDataException("Only lower DHJ animation limits may be selected");
            }

            input = Path.GetFullPath(input);
            output = Path.GetFullPath(output);
            if (!Directory.Exists(input))
            {
                throw new DirectoryNotFoundException("Expected extracted DHJ Contents");
            }

            var inventory = Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories).Take(16385).ToArray();
            if (inventory.Length > 16384 || inventory.Sum(path => new FileInfo(path).Length) > 256L * 1024 * 1024)
            {
                throw new InvalidDataException("DHJ source inventory exceeds 16,384 files or 256 MiB");
            }

            var sourceClasses = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var source in SourceProfile)
            {
                var bytes = Read(source.Key, 256 * 1024);
                var hash = Hash(bytes);
                if (hash != source.Value)
                {
                    throw new InvalidDataException($"Unsupported DHJ timing source revision: {source.Key}");
                }

                sourceClasses.Add(source.Key, hash);
            }

            if (!selected.Model.EndsWith(".mbac", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Select an MBAC model");
            }

            var modelBytes = Read(selected.Model, MascotCapsuleModel.MaximumFileSize);
            var actionMember = Path.ChangeExtension(selected.Model, ".mtra").Replace('\\', '/');
            var actionBytes = Read(actionMember, MascotCapsuleActionTable.MaximumBytes);
            var model = MascotCapsuleModel.Parse(modelBytes, token);
            var actions = MascotCapsuleActionTable.Parse(actionBytes, token);
            if (actions.Actions.Length != 1 || actions.BoneCount != model.Bones.Length)
            {
                throw new InvalidDataException(
                    "Native action0 requires a single action with exactly matching model bones");
            }

            var timeline = DhjAnimationTimeline.Create(actions.Actions[0].FrameCount, selected.Caller, selected.Ticks,
                selected.First, selected.Last, selected.Mode, token);
            byte[]? textureBytes = null;
            MascotCapsuleTexture? texture = null;
            if (selected.Texture != null)
            {
                textureBytes = Read(selected.Texture, 4 * 1024 * 1024);
                texture = MascotCapsuleTexture.Parse(textureBytes);
            }

            var distinct = timeline.Updates.Select(update => update.Frame).Distinct().Count();
            if ((long)distinct * (model.Vertices.Length + model.Polygons.Length) > limits.MaximumSourceWork)
            {
                throw new InvalidDataException("Selected poses exceed the aggregate source geometry work budget");
            }

            if (texture != null && (long)distinct * texture.Width * texture.Height * 2 > limits.MaximumTexturePixels)
            {
                throw new InvalidDataException("Selected poses exceed the aggregate texture pixel budget");
            }

            var protection = SourceSafeOutputFile.PrepareSources(inventory, token);
            var names = timeline.Updates.Select(update => $"pose_{update.Order:D4}.glb").Append("animation.json")
                .ToArray();
            var paths = names
                .Select(name => ArchiveExtractionPath.GetContainedPath(output, name, "DHJ animation export")).ToArray();
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                protection.RejectAliases(path);
            }

            var cache = new Dictionary<int, DhjPoseOutput>();
            var outputs = new List<(string Path, byte[] Bytes)>();
            var poses = new List<DhjPoseRecord>();
            long bytesPlanned = 0;
            foreach (var update in timeline.Updates)
            {
                token.ThrowIfCancellationRequested();
                if (!cache.TryGetValue(update.Frame, out var pose))
                {
                    var mask = actions.PatternAt(0, update.Frame, selected.InitialPatternMask);
                    var document = MascotCapsuleGeometryWriter.BuildPosedDocument(model, actions, 0, update.Frame,
                        Path.GetFileNameWithoutExtension(selected.Model), texture, selected.InitialPatternMask, token);
                    var (glb, submitted) = ModelExportService.BuildGlbBytes(document);
                    if (glb == null || glb.Length == 0)
                    {
                        throw new InvalidDataException("Selected pose has no valid GLB carrier");
                    }

                    using var stream = new MemoryStream(glb);
                    var saved = ModelRoot.ReadGLB(stream);
                    var triangles = saved.LogicalMeshes.SelectMany(mesh => mesh.Primitives)
                        .Sum(p => p.GetTriangleIndices().Count());
                    var omitted = FindCoincident(model, mask,
                        model.BuildPosedBoneTransforms(actions.Evaluate(0, update.Frame)), token);
                    if (triangles + omitted.Count != submitted)
                    {
                        throw new InvalidDataException("Unexplained geometry loss in a saved DHJ pose");
                    }

                    pose = new DhjPoseOutput(glb, mask, submitted, triangles, omitted);
                    cache.Add(update.Frame, pose);
                }

                Add(paths[update.Order], pose.Bytes);
                poses.Add(new DhjPoseRecord(update.Order, update.Tick, update.Frame, names[update.Order],
                    Hash(pose.Bytes), pose.PatternMask,
                    pose.SubmittedTriangles, pose.SavedTriangles, pose.Omitted));
            }

            var manifest = new DhjAnimationManifest(1, selected.Model.Replace('\\', '/'), Hash(modelBytes), modelBytes,
                model,
                actionMember, Hash(actionBytes), actionBytes, actions, 0, selected.InitialPatternMask, sourceClasses,
                "Explicit caller clock selection: prop=30 or rider=80 source units per simulation tick; ct divisor32. " +
                "First update sets origin; endpoint inclusive; loop overshoot discarded. No seconds or FPS inferred.",
                "Local-model selected poses; explicit texture binding. Camera, first-visible activation, gameplay clip transitions and special constant-clock effects are outside this selected history.",
                "Authored normals and UVs preserved. Nearest/clamp texture, palette-index-zero key and double-sided flags retained. Half blend alpha0.5; add/subtract and native lighting are portable previews.",
                selected.Texture, textureBytes == null ? null : Hash(textureBytes), textureBytes,
                texture?.Width, texture?.Height, timeline, poses);
            using var json = new BoundedManifestStream();
            JsonSerializer.Serialize(json, manifest, DhjAnimationJsonContext.Default.DhjAnimationManifest);
            Add(paths[^1], json.ToArray());
            foreach (var item in outputs)
            {
                token.ThrowIfCancellationRequested();
                protection.RejectAliases(item.Path);
            }

            foreach (var item in outputs)
            {
                SourceSafeOutputFile.WriteTransactionally(item.Path, protection,
                    temporary => File.WriteAllBytes(temporary, item.Bytes), token);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.DhjAnimation.Completed", poses.Count));
            return 0;

            byte[] Read(string relative, int limit)
            {
                token.ThrowIfCancellationRequested();
                var path = ArchiveExtractionPath.GetContainedPath(input, relative, "DHJ animation source");
                using var stream = File.OpenRead(path);
                if (stream.Length > limit)
                {
                    throw new InvalidDataException($"Source exceeds bounded size: {relative}");
                }

                var data = new byte[checked((int)stream.Length)];
                stream.ReadExactly(data);
                if (stream.ReadByte() != -1)
                {
                    throw new InvalidDataException("Source changed while being read");
                }

                return data;
            }

            void Add(string path, byte[] data)
            {
                if (bytesPlanned > limits.MaximumOutputBytes - data.Length)
                {
                    throw new InvalidDataException("Complete animation output exceeds the byte budget");
                }

                bytesPlanned += data.Length;
                outputs.Add((path, data));
            }
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.DhjAnimation.Failure", Markup.Escape(ex.Message)));
            return 1;
        }
    }

    private static List<DhjOmittedTriangle> FindCoincident(MascotCapsuleModel model, uint mask,
        Matrix4x4[] transforms, CancellationToken token)
    {
        var positions = new Vector3[model.Vertices.Length];
        for (var i = 0; i < model.Bones.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var bone = model.Bones[i];
            for (var v = bone.VertexStart; v < bone.VertexStart + bone.VertexCount; v++)
            {
                positions[v] = Vector3.Transform(model.Vertices[v].ToVector3(), transforms[i]);
            }
        }

        var result = new List<DhjOmittedTriangle>();
        for (var i = 0; i < model.Polygons.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var polygon = model.Polygons[i];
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
                if (positions[ids[0]] == positions[ids[1]] || positions[ids[1]] == positions[ids[2]] ||
                    positions[ids[2]] == positions[ids[0]])
                {
                    result.Add(new DhjOmittedTriangle(i, corners, ids));
                }
            }
        }

        return result;
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal sealed record Options(
        string Model,
        string Caller,
        IReadOnlyList<long> Ticks,
        int First = 0,
        int? Last = null,
        int Mode = 2,
        string? Texture = null,
        uint InitialPatternMask = 0);

    internal sealed record Limits(
        long MaximumSourceWork = 2000000,
        long MaximumTexturePixels = 64L * 1024 * 1024,
        long MaximumOutputBytes = 512L * 1024 * 1024);

    private sealed record DhjPoseOutput(
        byte[] Bytes,
        uint PatternMask,
        int SubmittedTriangles,
        int SavedTriangles,
        IReadOnlyList<DhjOmittedTriangle> Omitted);

    private sealed class BoundedManifestStream : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Length + buffer.Length > 128L * 1024 * 1024)
            {
                throw new InvalidDataException("DHJ manifest exceeds 128 MiB");
            }

            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Length + count > 128L * 1024 * 1024)
            {
                throw new InvalidDataException("DHJ manifest exceeds 128 MiB");
            }

            base.Write(buffer, offset, count);
        }
    }
}

internal sealed record DhjOmittedTriangle(int SourcePolygonIndex, int[] Corners, int[] SourceVertexIndices);
