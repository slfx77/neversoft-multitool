// SPDX-License-Identifier: 0BSD
using System.Buffers;
using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.CLI;

internal static class QbGhostCommand
{
    internal static Command Create()
    {
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.QbGhost.Input") };
        var output = new Option<string?>("-o", "--output") { Description = CliHelp.Get("CLI.QbGhost.Output") };
        var frames = new Option<bool>("--frames") { Description = CliHelp.Get("CLI.QbGhost.Frames") };
        var appearance = new Option<string?>("--appearance-source") { Description = CliHelp.Get("CLI.QbGhost.AppearanceSource") };
        var assets = new Option<bool>("--appearance-assets") { Description = CliHelp.Get("CLI.QbGhost.AppearanceAssets") };
        var clips = new Option<bool>("--animation-clips") { Description = CliHelp.Get("CLI.QbGhost.AnimationClips") };
        var samples = new Option<float[]>("--sample-times")
        {
            Description = CliHelp.Get("CLI.QbGhost.SampleTimes"),
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true
        };
        var deltas = new Option<float[]>("--frame-deltas")
        {
            Description = CliHelp.Get("CLI.QbGhost.FrameDeltas"),
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true
        };
        var command = new Command("ghost", CliHelp.Get("CLI.QbGhost.Help"))
            { input, output, frames, appearance, assets, clips, samples, deltas };
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!,
            result.GetValue(output), result.GetValue(frames), result.GetValue(appearance), result.GetValue(assets), result.GetValue(clips),
            result.GetValue(samples) ?? [], result.GetValue(deltas) ?? [], result.InvocationConfiguration, token)));
        return command;
    }

    private static int Execute(string input, string? output, bool includeFrames, string? appearanceSource,
        bool includeAssets, bool includeClips,
        float[] sampleTimes, float[] frameDeltas, InvocationConfiguration invocation, CancellationToken token)
    {
        try
        {
            if (sampleTimes.Length != 0 && frameDeltas.Length != 0)
            {
                throw new ArgumentException("Use either --sample-times or --frame-deltas for one replay.");
            }
            includeClips |= frameDeltas.Length != 0;
            var path = Path.GetFullPath(input);
            var packagePath = appearanceSource is null ? null : Path.GetFullPath(appearanceSource);
            if ((includeAssets || includeClips) && packagePath is null)
            {
                throw new ArgumentException("Loading replay assets or frame deltas requires --appearance-source from the Wii installation.");
            }
            var (record, replay, appearance) = Read(path, includeFrames || includeClips || sampleTimes.Length != 0, packagePath, token);
            var rig = includeAssets || includeClips ? DhjWiiGhostRig.Read(packagePath!, appearance!, token) : null;
            var clips = includeClips ? DhjWiiGhostClips.Read(packagePath!, rig!, replay!, token) : null;
            var assets = includeAssets ? DhjWiiGhostAssets.Read(packagePath!, appearance!, token) : null;
            var model = assets is not null ? DhjWiiGhostModel.Build(assets, rig!, token) : null;
            var courseCatalog = packagePath is null ? null : DhjWiiGhostCourseCatalog.Read(packagePath, token);
            (string? Install, DhjWiiGhostCourseMatch Match)? course = courseCatalog is null ? null
                : (courseCatalog.Install, courseCatalog.Resolve(record.Id, token));
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                Write(writer, record, replay, appearance, clips, model, course, includeFrames, sampleTimes, frameDeltas, token);
            }
            var json = Encoding.UTF8.GetString(buffer.WrittenSpan);
            token.ThrowIfCancellationRequested();
            if (output is null)
            {
                invocation.Output.WriteLine(json);
            }
            else
            {
                var destination = Path.GetFullPath(output);
                List<string?> sources = [path, packagePath, rig?.Package, courseCatalog?.TextPackage,
                    course?.Match.Course?.PackagePath, .. (clips?.SourcePaths ?? [])];
                if (assets is not null)
                {
                    sources.AddRange([assets.TextPackage, assets.Body.Mesh, assets.Body.Texture, assets.Board.Mesh, assets.Board.Texture]);
                }
                SourceSafeOutputFile.WriteAllTextTransactionally(destination, json, sources, token);
                invocation.Output.WriteLine(destination);
            }
            return 0;
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException or
                                      UnauthorizedAccessException or NotSupportedException or ArithmeticException)
        {
            invocation.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static (DhjWiiGhostFile Ghost, DhjWiiGhostReplay? Replay, IReadOnlyList<QbStructBuffer.Component>? Appearance)
        Read(string path, bool includeReplay, string? packagePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var source = File.OpenRead(path);
        var ghost = DhjWiiGhostFile.Read(source, token);
        IReadOnlyList<QbStructBuffer.Component>? appearance = null;
        if (packagePath is not null)
        {
            var table = DhjWiiGhostAppearance.ReadNameTable(packagePath, token);
            token.ThrowIfCancellationRequested();
            var bytes = new byte[ghost.AppearanceBytes];
            source.Position = ghost.AppearanceOffset;
            source.ReadExactly(bytes);
            appearance = QbStructBuffer.Parse(bytes, table);
        }
        return (ghost, includeReplay ? DhjWiiGhostReplay.Read(source, ghost, token) : null, appearance);
    }

    private static void Write(Utf8JsonWriter writer, DhjWiiGhostFile record, DhjWiiGhostReplay? replay,
        IReadOnlyList<QbStructBuffer.Component>? appearance, DhjWiiGhostClips? clips, DhjWiiGhostModel? model,
        (string? Install, DhjWiiGhostCourseMatch Match)? course, bool includeFrames,
        float[] sampleTimes, float[] frameDeltas, CancellationToken token)
    {
        writer.WriteStartObject();
        writer.WriteString("schema", "neversoft.qb.wiiGhost");
        writer.WriteNumber("schemaVersion", 1);
        writer.WriteString("ghostId", Hex(record.Id));
        writer.WriteString("headerWord08", Hex(record.HeaderWord08));
        writer.WriteNumber("metadataBytes", record.MetadataBytes);
        writer.WriteNumber("interveningBytes", record.AppearanceBytes);
        writer.WriteNumber("replayOffset", record.ReplayOffset);
        writer.WriteNumber("replayBytes", record.ReplayBytes);
        WriteComponents(writer, "metadata", record.Metadata, token);
        if (appearance is not null)
        {
            WriteComponents(writer, "appearance", appearance, token);
        }
        if (course is { } match)
        {
            WriteCourse(writer, match.Install, match.Match);
        }
        if (replay is not null)
        {
            WriteReplay(writer, replay, clips, model, includeFrames, sampleTimes, frameDeltas, token);
        }
        if (model is not null)
        {
            WriteModel(writer, model);
        }
        writer.WriteEndObject();
    }

    private static void WriteCourse(Utf8JsonWriter writer, string? install, DhjWiiGhostCourseMatch match)
    {
        writer.WriteStartObject("course");
        writer.WriteString("status", match.Status switch
        {
            DhjWiiGhostCourseStatus.Resolved => "resolved",
            DhjWiiGhostCourseStatus.Ambiguous => "ambiguous",
            _ => "missing"
        });
        if (match.Reason is { } reason)
        {
            writer.WriteString("reason", reason);
        }
        if (install is not null && match.Course is { } course)
        {
            writer.WriteString("name", course.DisplayName);
            writer.WriteString("zone", course.Zone);
            writer.WriteString("sky", course.Sky);
            writer.WriteString("loadScriptChecksum", Hex(course.LoadScriptChecksum));
            writer.WriteString("levelChecksum", Hex(course.LevelChecksum));
            writer.WriteString("package", Path.GetRelativePath(install!, course.PackagePath).Replace('\\', '/'));
            WriteMember("scene", course.Scene);
            WriteMember("texture", course.Texture);
        }
        writer.WriteEndObject();

        void WriteMember(string property, ArchiveEntry entry)
        {
            writer.WriteStartObject(property);
            writer.WriteString("checksum", Hex(entry.PakAssetChecksum));
            writer.WriteNumber("offset", entry.Offset);
            writer.WriteNumber("size", entry.Size);
            writer.WriteEndObject();
        }
    }

    private static void WriteModel(Utf8JsonWriter writer, DhjWiiGhostModel model)
    {
        writer.WriteStartObject("appearanceAssets");
        writer.WriteNumber("jointCount", model.Document.Skeletons[0].Bones.Count);
        writer.WriteNumber("textureCount", model.Document.Textures.Count);
        WritePart("body", model.Assets.Body, model.BodyTriangles);
        WritePart("board", model.Assets.Board, model.Document.TriangleCount - model.BodyTriangles);
        writer.WriteEndObject();

        void WritePart(string role, DhjWiiGhostPart part, int triangles)
        {
            writer.WriteStartObject(role);
            writer.WriteString("descriptorChecksum", Hex(part.Descriptor));
            writer.WriteString("mesh", Path.GetRelativePath(model.Assets.Install, part.Mesh).Replace('\\', '/'));
            writer.WriteString("texture", Path.GetRelativePath(model.Assets.Install, part.Texture).Replace('\\', '/'));
            writer.WriteNumber("triangleCount", triangles);
            writer.WriteEndObject();
        }
    }

    private static void WriteComponents(Utf8JsonWriter writer, string property,
        IReadOnlyList<QbStructBuffer.Component> fields, CancellationToken token)
    {
        writer.WriteStartArray(property);
        foreach (var field in fields)
        {
            token.ThrowIfCancellationRequested();
            writer.WriteStartObject();
            writer.WriteString("key", Hex(field.NameChecksum));
            if (FieldName(field.NameChecksum) is { } fieldName)
            {
                writer.WriteString("name", fieldName);
            }
            switch (field.Value)
            {
                case int number:
                    writer.WriteString("type", "integer");
                    writer.WriteNumber("value", number);
                    break;
                case string name:
                    writer.WriteString("type", "string");
                    writer.WriteString("value", name);
                    break;
                case uint key:
                    writer.WriteString("type", "name");
                    writer.WriteString("value", Hex(key));
                    break;
                case IReadOnlyList<QbStructBuffer.Component> elements:
                    writer.WriteString("type", "structure");
                    WriteComponents(writer, "value", elements, token);
                    break;
                default:
                    throw new InvalidDataException("The Downhill Jam Wii ghost contains an unsupported component type.");
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static string? FieldName(uint checksum) => checksum switch
    {
        0xF643BDFD => "ver",
        0x15688AD7 => "ghost_save_index",
        0x677CC9B5 => "event_checksum",
        0x814F7F9C => "character_index",
        0xDD317FD5 => "board_index",
        0xED488C02 => "outfit_index",
        DhjWiiGhostFile.PlayerNameKey => "playername",
        DhjWiiGhostFile.ScoreKey => "score",
        0x1CF5719C => "sleeves",
        0x8F6221EE => "shoe_laces",
        0x4BB2084E => "desc_id",
        0x0571DA24 => "skater_m_lower_legs",
        0x74E37E2A => "skater_f_lower_legs",
        0xA921D236 => "bare_torso",
        0x1E662979 => "creation_params",
        0x703E8DEF => "pedlogic_params",
        0xE2B4534C => "Extra_Anims",
        0xEBE654FD => "Load_Anims",
        0x7255CFF7 => "anim_pak",
        0x3CC913BC => "ped_body",
        0x6D0B88D5 => "ped_board",
        0xBF7D9FA5 => "defaultboard",
        _ => null
    };

    private static void WriteReplay(Utf8JsonWriter writer, DhjWiiGhostReplay replay, DhjWiiGhostClips? clips,
        DhjWiiGhostModel? model, bool includeFrames, float[] sampleTimes, float[] frameDeltas, CancellationToken token)
    {
        writer.WriteStartObject("replay");
        writer.WriteString("headerWord04", Hex(replay.HeaderWord04));
        writer.WriteNumber("endTick", replay.EndTick);
        writer.WriteString("headerWord10", Hex(replay.HeaderWord10));
        writer.WriteNumber("frameCount", replay.Keys.Count);
        if (includeFrames)
        {
            WriteFrames(writer, replay.Keys, token);
        }
        if (sampleTimes.Length != 0 || frameDeltas.Length != 0)
        {
            QbGhostSampleReport.Write(writer, replay, model, clips, sampleTimes, frameDeltas, token);
        }
        if (clips is not null)
        {
            WriteClips(writer, clips, token);
        }
        writer.WriteEndObject();
    }

    private static void WriteClips(Utf8JsonWriter writer, DhjWiiGhostClips clips, CancellationToken token)
    {
        var rig = clips.Rig;
        writer.WriteStartObject("animationRig");
        writer.WriteString("creationProfile", Hex(rig.Profile));
        writer.WriteString("targetSkeleton", Hex(rig.Skeleton));
        writer.WriteString("referenceSkeleton", Hex(rig.Reference));
        writer.WriteString("loader", Hex(rig.Loader));
        writer.WriteNumber("mappedBones", rig.BoneMap.MappedBoneCount);
        writer.WriteNumber("requestedBlendSeconds", DhjWiiGhostPlayback.AnimationBlendSeconds);
        writer.WriteNumber("playTimerSeconds", DhjWiiGhostPlayback.AnimationTimerSeconds);
        writer.WriteEndObject();
        writer.WriteStartArray("animationClips");
        foreach (var clip in clips.Clips)
        {
            token.ThrowIfCancellationRequested();
            writer.WriteStartObject();
            writer.WriteString("cueChecksum", Hex(clip.Cue));
            writer.WriteString("assetChecksum", Hex(clip.Asset));
            if (clip.Animation is { } animation)
            {
                writer.WriteString("status", "resolved");
                WriteClipSource(writer, clip, animation);
            }
            else
            {
                writer.WriteString("status", clip.Ambiguous ? "ambiguous" : "missing");
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        if (clips.DefaultFallback is { Animation: { } defaultAnimation } fallback)
        {
            writer.WriteStartObject("missingClipFallback");
            writer.WriteString("cueChecksum", Hex(fallback.Cue));
            writer.WriteString("assetChecksum", Hex(fallback.Asset));
            WriteClipSource(writer, fallback, defaultAnimation);
            writer.WriteEndObject();
        }
    }

    private static void WriteClipSource(Utf8JsonWriter writer, DhjWiiGhostClip clip, SkaAnimation animation)
    {
        writer.WriteString("package", clip.Package);
        writer.WriteNumber("trackCount", animation.BoneTracks.Length);
        writer.WriteNumber("durationSeconds", animation.Duration);
    }

    private static void WriteFrames(Utf8JsonWriter writer, IReadOnlyList<DhjWiiGhostKey> keys, CancellationToken token)
    {
        writer.WriteStartArray("frames");
        foreach (var key in keys)
        {
            token.ThrowIfCancellationRequested();
            writer.WriteStartObject();
            writer.WriteNumber("tick", key.Tick);
            writer.WriteNumber("timeSeconds", key.TimeSeconds);
            writer.WriteNumber("ghostDistance", key.GhostDistance);
            writer.WriteString("animationChecksum", Hex(key.AnimationChecksum));
            QbGhostSampleReport.WriteVector(writer, "position", key.Position);
            QbGhostSampleReport.WriteVector(writer, "anglesRadians", key.AnglesRadians);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static string Hex(uint value) => value.ToString("X8", CultureInfo.InvariantCulture);
}
