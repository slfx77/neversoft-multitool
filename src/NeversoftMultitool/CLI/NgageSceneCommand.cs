using System.CommandLine;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class NgageSceneCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input")
        { Description = "N-Gage game_data.dz or its extracted resource directory" };
        var output = new Option<string>("-o", "--output") { DefaultValueFactory = _ => "TestOutput/ngage-scenes" };
        var root = new Option<string?>("--root")
        { Description = "Available geometry member, such as SkVen_2.psx; default all 22 regions" };
        var players = new Option<int>("--players")
        { DefaultValueFactory = _ => 1, Description = "Explicit native player count, 1 or 2" };
        var mode = new Option<int>("--mode")
        {
            DefaultValueFactory = _ => 0,
            Description = "Raw native mode value; mode 10 uses AUTOEXEC even with two players"
        };
        var command = new Command("ngage-scene", "Export N-Gage authored scenes with explicit startup-bank state");
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(root);
        command.Options.Add(players);
        command.Options.Add(mode);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            result.GetValue(root), result.GetValue(players), result.GetValue(mode), token)));
        return command;
    }

    internal static int Execute(string input, string output, string? selectedRoot = null, int players = 1, int mode = 0,
        CancellationToken token = default)
    {
        ArchiveAssetBackend? archive = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (players is not (1 or 2))
            {
                throw new ArgumentOutOfRangeException(nameof(players), "Player count must be one or two");
            }

            input = Path.GetFullPath(input);
            output = Path.GetFullPath(output);
            var catalog = new Dictionary<string, Resource>(StringComparer.OrdinalIgnoreCase);
            string[] protectedPaths;
            long loaded = 0;
            if (Directory.Exists(input))
            {
                protectedPaths = Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories).Take(4097).ToArray();
                if (protectedPaths.Length > 4096 ||
                    protectedPaths.Sum(path => new FileInfo(path).Length) > 128L * 1024 * 1024)
                {
                    throw new InvalidDataException("N-Gage source inventory exceeds its bounded profile");
                }

                foreach (var path in protectedPaths.Where(IsMember))
                {
                    token.ThrowIfCancellationRequested();
                    if (new FileInfo(path).Length > 4 * 1024 * 1024)
                    {
                        throw new InvalidDataException("N-Gage member exceeds four MiB");
                    }

                    Add(Path.GetFileName(path), File.ReadAllBytes(path));
                }
            }
            else
            {
                if (!File.Exists(input) || new FileInfo(input).Length > 128L * 1024 * 1024)
                {
                    throw new InvalidDataException("Expected a bounded N-Gage DTRZ archive");
                }

                archive = ArchiveAssetBackend.TryOpen(input);
                if (archive == null || archive.Type != ArchiveAssetType.Dtrz)
                {
                    throw new InvalidDataException("Expected an N-Gage DTRZ archive");
                }

                if (archive.Entries.Count > 4096)
                {
                    throw new InvalidDataException("N-Gage archive entry budget exceeded");
                }
                // The whole original carrier and adjacent originals are protected,
                // even though this command reads only PSX/TRG resource members.
                protectedPaths = Directory
                    .EnumerateFiles(Path.GetDirectoryName(input)!, "*", SearchOption.TopDirectoryOnly).Take(4097)
                    .ToArray();
                if (protectedPaths.Length > 4096 ||
                    protectedPaths.Sum(path => new FileInfo(path).Length) > 256L * 1024 * 1024)
                {
                    throw new InvalidDataException("Adjacent N-Gage source inventory exceeds its bounded profile");
                }

                foreach (var entry in archive.Entries.Where(entry => IsMember(entry.Name)))
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Size > 4 * 1024 * 1024)
                    {
                        throw new InvalidDataException("N-Gage member exceeds four MiB");
                    }

                    Add(Path.GetFileName(entry.Name.Replace('\\', '/')), archive.ReadEntryBytes(entry));
                }
            }

            if (catalog.Count is 0 or > 256)
            {
                throw new InvalidDataException("N-Gage PSX/TRG inventory budget exceeded");
            }

            var workCounts = new Dictionary<string, NgageSceneWorkBudget.Counts>(StringComparer.OrdinalIgnoreCase);
            long sourceWork = 0;
            foreach (var resource in catalog.Values.Where(resource =>
                         resource.Name.EndsWith(".psx", StringComparison.OrdinalIgnoreCase)))
            {
                var counts = NgageSceneWorkBudget.Inspect(resource.Bytes, token);
                workCounts.Add(resource.Name, counts);
                sourceWork += counts.SourceWork;
                NgageSceneWorkBudget.Reject(sourceWork);
            }

            workCounts.TryGetValue("items.psx", out var itemWork);
            string[] trafficNames =
                ["c_taxi.psx", "taxi.psx", "c_police.psx", "c_van.psx", "c_cable.psx", "c_kart.psx", "c_mar.psx"];
            var trafficWork = trafficNames.Where(workCounts.ContainsKey).Select(name => workCounts[name].PlacedWork)
                .DefaultIfEmpty().Max();
            var state = new NgageStartupSelection(players, mode);
            var roots = selectedRoot == null
                ? catalog.Values.Where(resource => resource.Name.EndsWith(".psx", StringComparison.OrdinalIgnoreCase))
                    .Where(resource => catalog.TryGetValue(LevelStem(resource.Name) + "_t.trg", out var trigger)
                                       && NgageSceneProfile.IsKnownTriggerRevision(trigger.Bytes))
                    .Select(resource => resource.Name).Order(StringComparer.OrdinalIgnoreCase).ToArray()
                : [selectedRoot];
            if (roots.Length is 0 or > 32)
            {
                throw new InvalidDataException("Expected one to 32 source-registered geometry roots");
            }

            var sources = SourceSafeOutputFile.PrepareSources(protectedPaths, token);
            var plans = new List<(string Path, byte[] Bytes)>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long outputBytes = 0;
            var totalTriangles = 0;
            foreach (var root in roots)
            {
                token.ThrowIfCancellationRequested();
                if (!catalog.TryGetValue(root, out var resource))
                {
                    throw new InvalidDataException("Selected geometry root is absent");
                }

                var source = new CatalogSource(catalog, resource, token);
                var resolution = NgageStartupScene.Resolve(source, resource.Name, state, token);
                workCounts.TryGetValue(resolution.BankName, out var bankWork);
                NgageSceneWorkBudget.CheckScene(workCounts[resource.Name], bankWork, itemWork, trafficWork,
                    resolution.Trigger.Nodes.Count, token);
                var document = new MeshModelParser().Parse(new MeshImportRequest
                {
                    Source = source,
                    SourceKind = ModelSourceKind.Psx,
                    FileName = resource.Name,
                    OutputStem = Path.GetFileNameWithoutExtension(resource.Name),
                    IncludeLevelObjects = true,
                    NgageStartupSelection = state,
                    CancellationToken = token
                });
                token.ThrowIfCancellationRequested();
                var (glb, submitted) = ModelExportService.BuildGlbBytes(document);
                if (glb == null)
                {
                    throw new InvalidDataException("Selected N-Gage scene has no GLB document");
                }

                using var stream = new MemoryStream(glb);
                var saved = ModelRoot.ReadGLB(stream).LogicalMeshes.SelectMany(mesh => mesh.Primitives)
                    .Sum(primitive => primitive.GetTriangleIndices().Count());
                var json = Manifest(resource, source, resolution, document, submitted, saved, glb);
                var folder = Path.GetFileNameWithoutExtension(resource.Name);
                Plan(folder + "/scene.glb", glb);
                Plan(folder + "/scene.json", json);
                totalTriangles += saved;
            }

            foreach (var plan in plans)
            {
                token.ThrowIfCancellationRequested();
                sources.RejectAliases(plan.Path);
            }

            foreach (var plan in plans)
            {
                SourceSafeOutputFile.WriteTransactionally(plan.Path, sources,
                    temporary => File.WriteAllBytes(temporary, plan.Bytes), token);
            }

            AnsiConsole.MarkupLine(
                $"Exported [green]{roots.Length}[/] N-Gage regions, {totalTriangles:N0} saved triangles; players={players}, native mode={mode}.");
            AnsiConsole.MarkupLine(
                "[grey]Authored placement overview with explicit startup bank selection. Event visibility and gameplay are not simulated; raw triggers, flags and source bindings are preserved.[/]");
            return 0;

            void Add(string name, byte[] bytes)
            {
                loaded += bytes.Length;
                if (bytes.Length > 4 * 1024 * 1024 || loaded > 64L * 1024 * 1024)
                {
                    throw new InvalidDataException("N-Gage decoded scene resources exceed 64 MiB");
                }

                if (!catalog.TryAdd(name, new Resource(name, bytes, Hash(bytes))))
                {
                    throw new InvalidDataException("Ambiguous N-Gage member basename");
                }
            }

            void Plan(string name, byte[] bytes)
            {
                var path = ArchiveExtractionPath.GetContainedPath(output, name, "N-Gage scene output");
                if (!names.Add(path))
                {
                    throw new InvalidDataException("N-Gage output collision");
                }

                outputBytes += bytes.Length;
                if (outputBytes > 512L * 1024 * 1024)
                {
                    throw new InvalidDataException("N-Gage output plan exceeds 512 MiB");
                }

                plans.Add((path, bytes));
            }
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException
                                       or InvalidOperationException or NotSupportedException or OverflowException)
        {
            AnsiConsole.MarkupLine($"[red]N-Gage scene export failed:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
        finally
        {
            archive?.FileSystem.Dispose();
        }
    }

    private static byte[] Manifest(Resource geometry, CatalogSource source, NgageStartupScene.Resolution resolution,
        ModelDocument document, int submitted, int saved, byte[] glb)
    {
        using var buffer = new MemoryStream();
        using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", 1);
        writer.WriteString("format", "N-Gage authored scene");
        writer.WriteString("geometry", geometry.Name);
        writer.WriteString("geometrySha256", geometry.Sha256);
        writer.WriteNumber("players", resolution.State.Players);
        writer.WriteNumber("nativeMode", resolution.State.NativeMode);
        writer.WriteString("startupPolicy",
            "AUTOEXEC2 only if players == 2, mode != 10 and AUTOEXEC2 exists; otherwise AUTOEXEC. Last SetObjFile wins; no filename bank fallback.");
        writer.WriteString("placementPolicy",
            "Existing PS1 authored overview: stored bank placements plus authored TRG overlays, pickups and optional traffic state groups. Does not simulate startup visibility, computed script targets or gameplay.");
        writer.WriteString("skyPolicy",
            "The exact supplied TRGs register no BackgroundCreate. Bank geometry keeps its original placements; flat backdrop colour is separate.");
        writer.WriteString("coordinates",
            "Existing PS1 glTF basis and per-file source scale; source object words, TRG coordinates and final node matrices are retained below.");
        writer.WriteBoolean("usesAutoexec2", resolution.UsesAutoexec2);
        Integers("bootNodeIndices", resolution.BootNodeIndices.Select(value => (long)value));
        writer.WriteStartArray("startupSpooledRegions");
        foreach (var region in resolution.SpooledRegions)
        {
            writer.WriteStringValue(region);
        }

        writer.WriteEndArray();
        writer.WriteString("bank", resolution.BankName);
        writer.WriteString("bankSha256", resolution.BankSha256);
        writer.WriteString("trigger", resolution.TriggerName);
        writer.WriteString("triggerSha256", resolution.TriggerSha256);
        var triggerBytes = source.TryReadCompanion(resolution.TriggerName)!;
        writer.WriteBase64String("originalTriggerBytes", triggerBytes);
        writer.WriteStartArray("triggerNodes");
        foreach (var node in resolution.Trigger.Nodes)
        {
            writer.WriteStartObject();
            writer.WriteNumber("index", node.Index);
            writer.WriteNumber("offset", node.Offset);
            writer.WriteNumber("typeId", node.TypeId);
            writer.WriteString("type", node.Type);
            if (node.SubType is { } subtype)
            {
                writer.WriteNumber("subType", subtype);
            }

            if (node.BaddyFlags != null)
            {
                Integers("baddyFlags", node.BaddyFlags.Select(value => (long)value));
                writer.WriteBoolean("startupCreateFlagOne", node.BaddyFlags.Contains(1));
            }

            if (node.Position is { } p)
            {
                Integers("positionRaw", [p.RawX, p.RawY, p.RawZ]);
            }

            if (node.Angles is { } a)
            {
                Integers("anglesRaw", [a.RawX, a.RawY, a.RawZ]);
            }

            if (node.ModelChecksum is { } model)
            {
                writer.WriteNumber("modelChecksum", model);
            }

            if (node.AlternateModelChecksums != null)
            {
                Integers("alternateModelChecksums", node.AlternateModelChecksums.Select(value => (long)value));
            }

            if (node.Script != null)
            {
                // Preserve every model-reference operand without collapsing
                // conditional alternatives into an invented runtime state.
                writer.WriteStartArray("scriptModelReferences");
                foreach (var op in node.Script.Where(op => op.Opcode == "0x212F"))
                {
                    writer.WriteStringValue(Convert.ToString(op.Value, CultureInfo.InvariantCulture));
                }

                writer.WriteEndArray();
            }

            if (node.RawHex != null)
            {
                writer.WriteString("rawHex", node.RawHex);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("bankObjects");
        if (resolution.Bank is { } bank)
        {
            for (var i = 0; i < bank.Objects.Count; i++)
            {
                var obj = bank.Objects[i];
                writer.WriteStartObject();
                writer.WriteNumber("index", i);
                writer.WriteNumber("flags", obj.Flags);
                writer.WriteNumber("meshIndex", obj.MeshIndex);
                Integers("positionRaw", [obj.RawX, obj.RawY, obj.RawZ]);
                if (obj.MeshIndex < bank.MeshNameHashes.Length)
                {
                    writer.WriteNumber("modelChecksum", bank.MeshNameHashes[obj.MeshIndex]);
                }

                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
        writer.WriteStartArray("authoredBankPlacements");
        if (resolution.Bank is { } placedBank)
        {
            foreach (var pair in PsxLevelObjectPlacementResolver.Resolve(resolution.Trigger, placedBank))
            {
                foreach (var placement in pair.Value)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("bankObjectIndex", pair.Key);
                    writer.WriteNumber("triggerNodeIndex", placement.TriggerNodeIndex);
                    Matrix("matrix", placement.Transform);
                    writer.WriteEndObject();
                }
            }
        }

        writer.WriteEndArray();
        writer.WriteStartArray("sceneMeshes");
        for (var i = 0; i < document.Meshes.Count; i++)
        {
            var mesh = document.Meshes[i];
            writer.WriteStartObject();
            writer.WriteNumber("index", i);
            writer.WriteString("name", mesh.Name);
            writer.WriteBoolean("isSkinned", mesh.Primitives.Any(primitive => primitive.Skin != null));
            writer.WriteNumber("submittedTriangles", mesh.Primitives.Sum(primitive => primitive.TriangleCount));
            // The generic exporter flattens rigid parent transforms and applies
            // this existing local separation before the authored world matrix.
            var drawOrder = mesh.Primitives.SelectMany(primitive => primitive.NativeMetadata)
                .OfType<IMeshDrawOrderExtras>()
                .FirstOrDefault(metadata => metadata.DrawIndex >= 0 &&
                                            metadata.BlendOffsetX * metadata.BlendOffsetX +
                                            metadata.BlendOffsetY * metadata.BlendOffsetY
                                            + metadata.BlendOffsetZ * metadata.BlendOffsetZ > 1e-12f);
            writer.WriteStartArray("exportLocalSeparation");
            writer.WriteNumberValue(drawOrder?.BlendOffsetX ?? 0);
            writer.WriteNumberValue(drawOrder?.BlendOffsetY ?? 0);
            writer.WriteNumberValue(drawOrder?.BlendOffsetZ ?? 0);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("sceneNodes");
        for (var i = 0; i < document.Nodes.Count; i++)
        {
            var node = document.Nodes[i];
            writer.WriteStartObject();
            writer.WriteNumber("index", i);
            writer.WriteString("name", node.Name);
            if (node.MeshIndex is { } mesh)
            {
                writer.WriteNumber("meshIndex", mesh);
            }

            Matrix("matrix", node.Transform);
            Integers("children", node.ChildNodeIndices.Select(value => (long)value));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("visibilityGroups");
        foreach (var group in document.VisibilityGroups)
        {
            writer.WriteStartObject();
            writer.WriteString("id", group.Id);
            writer.WriteString("label", group.Label);
            writer.WriteBoolean("defaultEnabled", group.DefaultEnabled);
            writer.WriteBoolean("isEnabled", group.IsEnabled);
            writer.WriteString("source", group.Source.ToString());
            writer.WriteString("sourceReference", group.SourceReference);
            writer.WriteString("exclusiveSetId", group.ExclusiveSetId);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("sourceMembers");
        foreach (var resource in source.ReadMembers.Values.OrderBy(value => value.Name,
                     StringComparer.OrdinalIgnoreCase))
        {
            writer.WriteStartObject();
            writer.WriteString("name", resource.Name);
            writer.WriteString("sha256", resource.Sha256);
            writer.WriteNumber("bytes", resource.Bytes.Length);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("textures");
        foreach (var texture in document.Textures)
        {
            writer.WriteStartObject();
            writer.WriteString("name", texture.Name);
            if (texture.PngBytes is { } png)
            {
                writer.WriteString("pngSha256", Hash(png));
                writer.WriteNumber("pngBytes", png.Length);
            }

            if (texture.NativeChecksum is { } checksum)
            {
                writer.WriteNumber("nativeChecksum", checksum);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("materials");
        foreach (var material in document.Materials)
        {
            writer.WriteStartObject();
            writer.WriteString("name", material.Name);
            if (material.TextureIndex is { } textureIndex)
            {
                writer.WriteNumber("textureIndex", textureIndex);
            }

            writer.WriteString("alphaMode", material.AlphaMode.ToString());
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteNumber("submittedTriangles", submitted);
        writer.WriteNumber("exportTriangles", saved);
        writer.WriteNumber("glbBytes", glb.Length);
        writer.WriteString("glbSha256", Hash(glb));
        writer.WriteEndObject();
        writer.Flush();
        return buffer.ToArray();

        void Integers(string property, IEnumerable<long> values)
        {
            writer.WriteStartArray(property);
            foreach (var value in values)
            {
                writer.WriteNumberValue(value);
            }

            writer.WriteEndArray();
        }

        void Matrix(string property, Matrix4x4 matrix)
        {
            float[] values =
            [
                matrix.M11, matrix.M12, matrix.M13, matrix.M14, matrix.M21, matrix.M22, matrix.M23, matrix.M24,
                matrix.M31, matrix.M32, matrix.M33, matrix.M34, matrix.M41, matrix.M42, matrix.M43, matrix.M44
            ];
            writer.WriteStartArray(property);
            foreach (var value in values)
            {
                writer.WriteNumberValue(value);
            }

            writer.WriteEndArray();
        }
    }

    private static string LevelStem(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        return stem.EndsWith("_2", StringComparison.OrdinalIgnoreCase) ||
               stem.EndsWith("_h", StringComparison.OrdinalIgnoreCase)
            ? stem[..^2]
            : stem;
    }

    private static bool IsMember(string name)
    {
        return Path.GetExtension(name).Equals(".psx", StringComparison.OrdinalIgnoreCase)
               || Path.GetExtension(name).Equals(".trg", StringComparison.OrdinalIgnoreCase);
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private sealed record Resource(string Name, byte[] Bytes, string Sha256);

    private sealed class CatalogSource(
        IReadOnlyDictionary<string, Resource> catalog,
        Resource selected,
        CancellationToken token) : AssetSource
    {
        internal Dictionary<string, Resource> ReadMembers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public override string DisplayName => selected.Name;
        public override string EntryName => selected.Name;

        public override byte[] ReadBytes()
        {
            token.ThrowIfCancellationRequested();
            ReadMembers[selected.Name] = selected;
            return selected.Bytes;
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            token.ThrowIfCancellationRequested();
            return catalog.ContainsKey(nameWithExtension);
        }

        public override byte[]? TryReadCompanion(string nameWithExtension)
        {
            token.ThrowIfCancellationRequested();
            if (!catalog.TryGetValue(nameWithExtension, out var resource))
            {
                return null;
            }

            ReadMembers[resource.Name] = resource;
            return resource.Bytes;
        }

        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            foreach (var extension in extensions)
            {
                var bytes = TryReadCompanion(stem + extension);
                if (bytes != null)
                {
                    return bytes;
                }
            }

            return null;
        }
    }
}
