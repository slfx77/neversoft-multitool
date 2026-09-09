using System.CommandLine;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Exports Zodiac's actual S3D06 payloads through the shared GBA model writers.</summary>
public static class ZodiacModelCommand
{
    internal static readonly (int PartId, string Name)[] HawkParts =
    [
        (0, "hawk_body"), (3, "hawk_shirt01"), (2, "hawk_shorts01"),
        (1, "hawk_shoes01"), (5, "hawk_board01")
    ];

    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "THSL.dat, modldata.lvc or its decoded .bin bank" };
        var output = new Option<string?>("-o", "--output")
        { Description = "Output directory for GLB, S3D payloads and manifest" };
        var index = new Option<int?>("--index") { Description = "One model index; default exports every model" };
        var clip = new Option<int?>("--clip")
        { Description = "Export one animation clip; defaults to model 0 when --index is omitted" };
        var fps = new Option<float>("--fps")
        { Description = "Animation ticks per second (export policy; default 60)", DefaultValueFactory = _ => 60f };
        var textures = new Option<string?>("--textures")
        { Description = "Companion textures.lvc or decoded bank; THSL.dat supplies it automatically" };
        var outfit = new Option<int?>("--outfit")
        { Description = "Native full-outfit record 0..35 for rider model 0; default 0 (Hawk)" };
        var board = new Option<int?>("--board")
        { Description = "Native board record 0..189 (owner*10 + local index); default 0 (Hawk board 1)" };
        var pages = new Option<bool>("--texture-pages")
        { Description = "Also export 64x64 indexed pages and 128x128 direct-colour overlays as PNG" };
        var command = new Command("zodiac-model", "Export Zodiac THPS4 models and morph animation clips to GLB");
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(index);
        command.Options.Add(clip);
        command.Options.Add(fps);
        command.Options.Add(textures);
        command.Options.Add(pages);
        command.Options.Add(outfit);
        command.Options.Add(board);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!,
            result.GetValue(output), result.GetValue(index), result.GetValue(clip), result.GetValue(fps),
            result.GetValue(textures), result.GetValue(pages), token: token, outfitIndex: result.GetValue(outfit),
            boardIndex: result.GetValue(board))));
        return command;
    }

    internal static int Execute(
        string input,
        string? outputDirectory,
        int? selectedIndex = null,
        int? clipIndex = null,
        float ticksPerSecond = 60,
        string? textureInput = null,
        bool exportTexturePages = false,
        int? outfitIndex = null,
        int? boardIndex = null,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!float.IsFinite(ticksPerSecond) || ticksPerSecond <= 0 || ticksPerSecond > 1000)
            {
                throw new ArgumentException("--fps must be finite and greater than zero, at most 1000");
            }

            var source = File.ReadAllBytes(input);
            var archived = ZodiacArchive.IsArchive(source.AsSpan());
            var modelBank = DecodeResource(archived ? ReadMember(source, "modldata.lvc") : source, token);
            byte[]? textureBank = null;
            if (textureInput != null)
            {
                textureBank = DecodeResource(File.ReadAllBytes(textureInput), token);
            }
            else if (archived)
            {
                textureBank = DecodeResource(ReadMember(source, "textures.lvc"), token);
            }

            var models = ZodiacModelBank.Parse(modelBank, token);
            var textures = textureBank == null ? [] : ZodiacTextureBank.Parse(textureBank);
            if (exportTexturePages && textureBank == null)
            {
                throw new ArgumentException("--texture-pages requires THSL.dat or --textures");
            }

            var index = selectedIndex ?? (clipIndex.HasValue ? 0 : null);
            if (index is < 0 || index >= models.Count)
            {
                throw new ArgumentException($"--index must be in 0..{models.Count - 1}");
            }

            ZodiacModelBank.Entry[] selected = index.HasValue ? [models[index.Value]] : models.ToArray();
            if (clipIndex.HasValue)
            {
                var model = selected[0].Model;
                if (clipIndex < 0 || clipIndex >= model.ClipCount
                                  || GbaThps4RiderModel.ReadClips(model)[clipIndex.Value].TickCount == 0)
                {
                    throw new ArgumentException("--clip must identify a nonempty clip in the selected model");
                }
            }

            if (outfitIndex is < 0 or >= ZodiacRiderAppearance.OutfitCount ||
                boardIndex is < 0 or >= ZodiacRiderAppearance.BoardCount)
            {
                throw new ArgumentException("--outfit must be 0..35 and --board must be 0..189");
            }

            var rider = selected.SingleOrDefault(entry => entry.Index == 0);
            var appearance = rider == null
                ? null
                : ZodiacRiderAppearance.TryCreate(rider.Model.Data, outfitIndex ?? 0, boardIndex ?? 0);
            if ((outfitIndex.HasValue || boardIndex.HasValue) && appearance == null)
            {
                throw new ArgumentException("Native appearance selectors require the exact audited rider model 0");
            }

            GbaRiderPage? riderPage = null;
            if (textureBank != null && rider != null)
            {
                riderPage = appearance?.BuildPage(textureBank) ?? ZodiacTextureBank.BuildPage(textures, HawkParts);
            }
            var root = Path.GetFullPath(outputDirectory ??
                                        Path.Combine("TestOutput",
                                            Path.GetFileNameWithoutExtension(input) + "-zodiac-models"));
            string?[] sources = [input, textureInput];
            var planned = new List<(string Path, byte[] Bytes)>();
            foreach (var entry in selected)
            {
                token.ThrowIfCancellationRequested();
                var name = $"model_{entry.Index:D2}";
                var stem = clipIndex.HasValue ? name + $"_anim_{clipIndex.Value:D3}" : name;
                var document = BuildDocument(entry.Model, clipIndex, ticksPerSecond,
                    entry.Index == 0 ? riderPage : null, token: token, outfitIndex: outfitIndex ?? 0, boardIndex: boardIndex ?? 0);
                var (bytes, _) = ModelExportService.BuildGlbBytes(document);
                if (bytes == null || bytes.Length == 0)
                {
                    throw new InvalidDataException($"Model {entry.Index} produced no GLB geometry");
                }

                planned.Add((Path.Combine(root, stem + ".glb"), bytes));
                planned.Add((Path.Combine(root, name + ".s3d"), entry.Model.Data));
            }

            if (exportTexturePages)
            {
                foreach (var entry in textures.Where(entry => entry.IsGbaPage || entry.IsOverlay))
                {
                    token.ThrowIfCancellationRequested();
                    var page = ZodiacTextureBank.DecodeImage(entry, token);
                    var path = ArchiveExtractionPath.GetContainedPath(root, "textures/" + entry.Name + ".png",
                        "Zodiac texture");
                    planned.Add((path, ImageWriter.WritePngToMemory(page.Width, page.Height, page.Rgba)));
                }
            }

            planned.Add((Path.Combine(root, "zodiac-model-manifest.json"), BuildManifest(input, source,
                modelBank, textureBank, models, textures, selected, clipIndex, ticksPerSecond, riderPage != null,
                exportTexturePages, appearance)));
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in planned.Select(item => item.Path))
            {
                if (!destinations.Add(path))
                {
                    throw new InvalidDataException("Zodiac exports resolve to duplicate output paths");
                }

                SourceSafeOutputFile.RejectSourceAliases(path, sources);
            }

            foreach (var item in planned)
            {
                token.ThrowIfCancellationRequested();
                SourceSafeOutputFile.WriteTransactionally(item.Path, sources,
                    temporary => File.WriteAllBytes(temporary, item.Bytes), token);
            }

            AnsiConsole.MarkupLine(
                $"Exported [green]{selected.Length}[/] Zodiac models to [green]{Markup.Escape(root)}[/]");
            AnsiConsole.MarkupLine(
                "[grey]Audited Zodiac payloads apply native rigid rotations and signed XYZ frame anchors. " +
                "Native outfit masks select authored face variants. Morph animation retains generated base-pose normals; playback rate and appearance remain explicit export choices.[/]");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    internal static ModelDocument BuildDocument(
        GbaThps4RiderModel.ModelInfo model,
        int? clip,
        float ticksPerSecond = 60,
        GbaRiderPage? page = null,
        int outfitIndex = 0,
        int boardIndex = 0,
        CancellationToken token = default)
    {
        var document = new ModelDocument { Name = $"zodiac_model_{model.Index:D2}" };
        var appearance = model.Index == 0 ? ZodiacRiderAppearance.TryCreate(model.Data, outfitIndex, boardIndex) : null;
        var selectedFaces = appearance?.ReadSelectedFaces(model).Select(row => row.Face).ToArray();
        var sourcePose = ZodiacModelPose.TryCreate(model.Data, token)
            ?.WithAlternatePart(appearance?.SelectedOutfit.AlternatePart);
        Func<int, Vector3[]>? poseReader = sourcePose == null
            ? null
            : frame => sourcePose.ReadGlbFrame(frame, token);
        if (clip.HasValue)
        {
            if (!GbaThps4RiderAnimatedWriter.TryPopulate(document, model, clip.Value, page, ticksPerSecond, poseReader,
                    selectedFaces))
            {
                throw new InvalidDataException($"Cannot export model {model.Index}, clip {clip.Value}");
            }
        }
        else
        {
            GbaThps4RiderGeometryWriter.Populate(document, model, page, poseReader: poseReader,
                selectedFaces: selectedFaces);
        }

        return document;
    }

    private static byte[] DecodeResource(byte[] source, CancellationToken token)
    {
        return source.Length > 0 && source[0] == 0x70 ? ZodiacLvc.Decompress(source, token) : source;
    }

    private static byte[] ReadMember(byte[] archive, string name)
    {
        var entries = ZodiacArchive.GetFileList(archive)
            .Where(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (entries.Length != 1)
        {
            throw new InvalidDataException($"Expected one {name} member in Zodiac archive");
        }

        return archive.AsSpan((int)entries[0].Offset, (int)entries[0].Size).ToArray();
    }

    private static byte[] BuildManifest(string input, byte[] source, byte[] bank, byte[]? textureBank,
        IReadOnlyList<ZodiacModelBank.Entry> models, IReadOnlyList<ZodiacTextureBank.Entry> textures,
        ZodiacModelBank.Entry[] selected, int? clip, float fps, bool textured, bool pages,
        ZodiacRiderAppearance? appearance)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", 3);
            writer.WriteString("source", Path.GetFileName(input));
            writer.WriteString("sourceSha256", Hash(source));
            writer.WriteString("modelBankSha256", Hash(bank));
            if (textureBank != null)
            {
                writer.WriteString("textureBankSha256", Hash(textureBank));
            }

            writer.WriteNumber("animationTicksPerSecond", fps);
            writer.WriteString("animationTiming",
                "Explicit export policy; Zodiac runtime playback rate is not established");
            writer.WriteString("nativePoseArmSha256", ZodiacModelPose.ArmImageSha256);
            writer.WriteString("nativePoseQuarterWaveSha256", ZodiacModelPose.QuarterWaveSha256);
            writer.WriteString("nativePoseConvention",
                "Q30 Rz(-C) Rx(-A) Ry(-B) times signed vertices + rigid translation - signed frame XYZ; GLB scale 2 and axes (x,z,-y), before native camera/rasterizer projection");
            writer.WriteString("normalPolicy",
                "S3D stores no normals; static facets and animation base-pose normals are generated from corrected geometry. Morph targets contain position deltas only");
            writer.WriteString("limitations",
                "Rigid rotations and XYZ frame anchors are applied only to exact known Zodiac payloads; unknown payloads retain translation-only geometry. The fourth frame byte remains opaque; individual clothing/decal combinations and scene placement remain unresolved; the alternate extra face block is used only by its two source-defined full outfits. Morph normals stay at their generated base pose");
            var riderTextureSelection = (textured, appearance) switch
            {
                (false, _) => "None; diagnostic material colours",
                (_, null) => "GBA-compatible Hawk fallback for unknown model payload",
                _ => $"Native full-outfit record {appearance.SelectedOutfit.Index}, board record {appearance.SelectedBoard.Index}; explicit selection"
            };
            writer.WriteString("riderTextureSelection", riderTextureSelection);
            WriteAppearance(writer, appearance, models);
            writer.WriteStartArray("models");
            foreach (var entry in models)
            {
                var model = entry.Model;
                writer.WriteStartObject();
                writer.WriteNumber("index", entry.Index);
                writer.WriteNumber("bankOffset", entry.Offset);
                writer.WriteNumber("storedBytes", entry.StoredSize);
                writer.WriteNumber("encodedBytes", entry.EncodedSize);
                writer.WriteNumber("decodedBytes", model.Data.Length);
                writer.WriteString("sha256", Hash(model.Data));
                writer.WriteBoolean("nestedLz77", model.Compressed);
                writer.WriteNumber("vertices", model.VertexCount);
                writer.WriteNumber("triangles", model.Parts.Sum(part => part.FaceCount));
                writer.WriteNumber("unclaimedFaces", model.UnclaimedFaceCount);
                if (appearance != null && entry.Index == 0)
                {
                    writer.WriteNumber("selectedFaces", appearance.ReadSelectedFaces(model).Length);
                }

                writer.WriteNumber("poseFrames", model.FrameCount);
                var sourcePose = ZodiacModelPose.TryCreate(model.Data);
                writer.WriteBoolean("nativePoseSupported", sourcePose != null);
                writer.WriteBoolean("nativePoseApplied",
                    sourcePose != null && selected.Any(item => item.Index == entry.Index));
                writer.WriteNumber("frameHeaderOffset", model.PoseOffset);
                writer.WriteNumber("frameStride", model.FrameStride);
                var headers = new byte[model.FrameCount * 4];
                for (var frame = 0; frame < model.FrameCount; frame++)
                {
                    model.Data.AsSpan(model.PoseOffset + frame * model.FrameStride, 4)
                        .CopyTo(headers.AsSpan(frame * 4));
                }

                writer.WriteBase64String("rawFrameHeaders", headers);
                writer.WriteString("rawFrameHeaderLayout",
                    "Four bytes per physical frame: signed XYZ anchor, opaque fourth byte; original byte order");
                writer.WriteBoolean("exported", selected.Any(item => item.Index == entry.Index));
                if (clip.HasValue && selected.Any(item => item.Index == entry.Index))
                {
                    writer.WriteNumber("exportedClip", clip.Value);
                }

                writer.WriteStartArray("clips");
                foreach (var animation in GbaThps4RiderModel.ReadClips(model))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("index", animation.Index);
                    writer.WriteNumber("firstTick", animation.TickStart);
                    writer.WriteNumber("tickCount", animation.TickCount);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("textures");
            foreach (var texture in textures)
            {
                writer.WriteStartObject();
                writer.WriteString("name", texture.Name);
                writer.WriteNumber("paletteOffset", texture.PaletteOffset);
                writer.WriteNumber("paletteBytes", texture.Palette.Length);
                writer.WriteNumber("artOffset", texture.ArtOffset);
                writer.WriteNumber("artBytes", texture.Art.Length);
                writer.WriteString("paletteSha256", Hash(texture.Palette));
                writer.WriteString("artSha256", Hash(texture.Art));
                writer.WriteNumber("codec", texture.Codec);
                writer.WriteNumber("decodedBytes", texture.DecodedSize);
                var status = (texture.IsGbaPage, texture.IsOverlay) switch
                {
                    (true, _) => "64x64 indexed BGR555 page",
                    (_, true) => "128x128 direct BGR555 overlay; 0x7C1F transparent key",
                    _ => "Unsupported representation"
                };
                writer.WriteString("status", status);
                writer.WriteBoolean("pngExported", pages && (texture.IsGbaPage || texture.IsOverlay));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteAppearance(Utf8JsonWriter writer, ZodiacRiderAppearance? appearance,
        IReadOnlyList<ZodiacModelBank.Entry> models)
    {
        writer.WritePropertyName("nativeAppearance");
        if (appearance == null)
        {
            writer.WriteNullValue();
            return;
        }

        var outfit = appearance.SelectedOutfit;
        var board = appearance.SelectedBoard;
        writer.WriteStartObject();
        writer.WriteString("armSha256", ZodiacModelPose.ArmImageSha256);
        writer.WriteNumber("outfitIndex", outfit.Index);
        writer.WriteNumber("outfitRecordOffset", outfit.RecordOffset);
        writer.WriteNumber("faceMask", outfit.FaceMask);
        writer.WriteStartArray("outfitRawWords");
        foreach (var word in outfit.RawWords)
        {
            writer.WriteNumberValue(word);
        }

        writer.WriteEndArray();
        if (outfit.AlternatePart is { } alternate)
        {
            writer.WriteNumber("alternatePart", alternate);
            writer.WriteNumber("alternateVertexOffset", 0xD60);
            writer.WriteNumber("alternateReferencedVertices", 20);
            writer.WriteNumber("alternateFaceOffset", 0xB80);
            writer.WriteString("alternateScope",
                "Replaces part2 using its existing frame translation/rotation; native count stays24 but only20 alternate vertices are referenced");
        }

        writer.WriteNumber("boardIndex", board.Index);
        writer.WriteNumber("boardOwnerIndex", board.OwnerIndex);
        writer.WriteNumber("boardLocalIndex", board.LocalIndex);
        writer.WriteString("textureRepresentation",
            "Native selected indexed64x64page; portable BGR555 pixels before native128x128 postprocessing");
        writer.WriteStartArray("parts");
        foreach (var part in outfit.Parts.Append(board.Part))
        {
            writer.WriteStartObject();
            writer.WriteNumber("part", part.Part);
            writer.WriteString("name", part.Name);
            writer.WriteNumber("recordOffset", part.RecordOffset);
            writer.WriteNumber("artDescriptorOffset", part.ArtDescriptorOffset);
            writer.WriteNumber("artLabelIndex", part.ArtLabelIndex);
            writer.WriteNumber("storedArtOffset", part.StoredArtOffset);
            writer.WriteNumber("paletteDescriptorOffset", part.PaletteDescriptorOffset);
            writer.WriteNumber("paletteLabelIndex", part.PaletteLabelIndex);
            writer.WriteNumber("storedPaletteOffset", part.StoredPaletteOffset);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("selectedFaces");
        foreach (var selected in appearance.ReadSelectedFaces(models[0].Model))
        {
            writer.WriteStartObject();
            writer.WriteNumber("part", selected.Part);
            writer.WriteNumber("partFaceIndex", selected.PartFaceIndex);
            writer.WriteNumber("sourceOffset", selected.SourceOffset);
            writer.WriteBoolean("alternate", selected.Alternate);
            writer.WriteNumber("flag", selected.Face.Flag);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}
