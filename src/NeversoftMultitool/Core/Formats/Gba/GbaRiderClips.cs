using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>
///     The one place that knows which GBA cart's rider a companion ROM carries
///     and lists its animation clips: the THPS2 skater (<see cref="GbaSkaterModel" />,
///     clips named by the cart's tricks.bin where a trick uniquely owns one) or the
///     THPS3 rider (<see cref="GbaThps3RiderModel" />, anonymous clips). The CLI's
///     <c>--gba-animation(s)</c> selection, the Animations pane's discovery and
///     the rig-size probe all consult this rather than one cart's parser, so a
///     carved <c>.chr.gba</c> of either cart animates through the same route.
/// </summary>
public static class GbaRiderClips
{
    /// <summary>
    ///     Every clip of the ROM's rider in table order, or null when the ROM
    ///     carries no rider this tool decodes.
    /// </summary>
    /// <param name="rom">The cart.</param>
    /// <param name="record">
    ///     The carved character record, where the caller has it. THPS3 named profiles
    ///     share their rider's clips and must match an original roster row. THPS4
    ///     carries six models with their own tables; an empty record selects its rider.
    /// </param>
    public static IReadOnlyList<Entry>? TryList(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record = default)
    {
        if (GbaDhjCourse.IsDownhillJam(rom))
        {
            if (!record.IsEmpty && GbaDhjRiderCatalog.TryResolve(rom, record) is null) return null;
            var poses = GbaDhjRiderCatalog.ReadPoses(rom);
            if (poses is null) return null;
            var clips = new List<Entry>(poses.ClipCount);
            for (var clip = 0; clip < poses.ClipCount; clip++)
            {
                var count = poses.ClipFrameCounts[clip];
                var distinct = new List<int>();
                for (var frame = 0; frame < count; frame++)
                {
                    var offset = poses.ClipOffsets[clip] + frame * GbaDhjModel.PoseRecordSize + GbaDhjModel.PoseDataOffset;
                    if (!ContainsPartPose(rom, distinct, offset)) distinct.Add(offset);
                }
                clips.Add(new Entry(clip, count, distinct.Count, null));
            }
            return clips;
        }
        if (record.Length == GbaThps3ProRoster.RecordSize)
        {
            // The two games use the same 68-byte profile size and different clip banks.
            return GbaThps3ProRoster.IsCartridge(rom)
                ? ListThps3Clips(rom, TryFindThps3Pro(rom, record))
                : ListThps4Clips(TryFindThps4Pro(rom, record));
        }
        var thps2 = GbaSkaterModel.TryLocate(rom);
        if (thps2 != null)
        {
            var names = GbaTricksFile.TryBuildClipNames(rom, thps2.ClipCount);
            var entries = new List<Entry>(thps2.ClipCount);
            foreach (var clip in GbaSkaterModel.ReadClips(rom, thps2))
            {
                var distinct = clip.TickCount == 0
                    ? 0
                    : GbaSkaterModel.ClipFrames(rom, thps2, clip).Distinct().Count();
                entries.Add(new Entry(
                    clip.Index, clip.TickCount, distinct,
                    names != null && names.TryGetValue(clip.Index, out var trick) ? trick : null));
            }

            return entries;
        }

        var thps3 = GbaThps3RiderModel.TryLocate(rom);
        if (thps3 != null)
        {
            return MatchesThps3Directory(rom, record, thps3) ? ListThps3Clips(rom, thps3) : null;
        }

        var s3D = TryFindS3DModel(rom, record);
        if (s3D != null)
        {
            var entries = new List<Entry>(s3D.ClipCount);
            foreach (var clip in GbaS3DModel.ReadClips(s3D))
            {
                entries.Add(new Entry(clip.Index, clip.FrameCount, clip.FrameCount, null));
            }

            return entries;
        }

        return ListThps4Clips(TryFindThps4Model(rom, record));
    }

    private static bool MatchesThps3Directory(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record,
        GbaThps3RiderModel.ModelInfo model) => record.IsEmpty ||
        rom.Slice(model.DirectoryOffset, GbaThps3RiderModel.DirectoryRecordSize).SequenceEqual(record);

    private static GbaThps3RiderModel.ModelInfo? TryFindThps3Pro(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record) =>
        GbaThps3ProRoster.TryResolve(rom, record) is null ? null : GbaThps3RiderModel.TryLocate(rom);

    private static List<Entry>? ListThps3Clips(ReadOnlySpan<byte> rom, GbaThps3RiderModel.ModelInfo? model)
    {
        if (model is null) return null;
        var entries = new List<Entry>(model.ClipCount);
        foreach (var clip in GbaThps3RiderModel.ReadClips(rom, model))
        {
            var distinct = clip.TickCount == 0 ? 0 : GbaThps3RiderModel.ClipFrames(rom, model, clip).Distinct().Count();
            entries.Add(new Entry(clip.Index, clip.TickCount, distinct, null));
        }
        return entries;
    }

    private static GbaThps4RiderModel.ModelInfo? TryFindThps4Pro(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record)
    {
        if (GbaThps4ProRoster.TryResolve(rom, record) is not { } pro) return null;
        try
        {
            return GbaThps4ProGeometry.ReadModel(rom, pro);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static List<Entry>? ListThps4Clips(GbaThps4RiderModel.ModelInfo? model)
    {
        if (model == null) return null;
        var entries = new List<Entry>(model.ClipCount);
        foreach (var clip in GbaThps4RiderModel.ReadClips(model))
        {
            var distinct = clip.TickCount == 0
                ? 0
                : GbaThps4RiderModel.ClipFrames(model, clip).Distinct().Count();
            entries.Add(new Entry(clip.Index, clip.TickCount, distinct, null));
        }
        return entries;
    }

    /// <summary>
    ///     The S3D model whose header this record is, or the cart's rider
    ///     (the only multi-part model) when none is given.
    /// </summary>
    private static GbaS3DModel.ModelInfo? TryFindS3DModel(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record)
    {
        if (record.Length == GbaS3DProRoster.RecordSize)
        {
            var pro = GbaS3DProRoster.TryResolve(rom, record);
            return pro is null ? null : GbaS3DModel.TryReadAt(rom.ToArray(), pro.ModelOffset);
        }

        var models = GbaS3DModel.FindModels(rom.ToArray());
        if (models.Count == 0)
        {
            return null;
        }

        if (record.Length == GbaS3DModel.HeaderSize)
        {
            foreach (var model in models)
            {
                if (rom.Slice(model.Offset, GbaS3DModel.HeaderSize).SequenceEqual(record))
                {
                    return model;
                }
            }
        }

        return models.FirstOrDefault(m => m.Parts.Count > 1) ?? models[0];
    }

    /// <summary>The THPS4 model a carved record names, or model 0 when none is given.</summary>
    private static GbaThps4RiderModel.ModelInfo? TryFindThps4Model(
        ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record)
    {
        var complex = GbaThps4RiderModel.TryLocate(rom);
        if (complex == null)
        {
            return null;
        }

        if (record.Length != GbaThps4RiderModel.DirectoryRecordSize)
        {
            return complex.Rider;
        }

        foreach (var model in complex.Models)
        {
            var at = complex.DirectoryOffset + model.Index * GbaThps4RiderModel.DirectoryRecordSize;
            if (rom.Slice(at, GbaThps4RiderModel.DirectoryRecordSize).SequenceEqual(record))
            {
                return model;
            }
        }

        return complex.Rider;
    }

    /// <summary>
    ///     The rider's morph-mesh vertex count — what the Animations pane reports
    ///     as the rig size, since a morph model has no skeleton and every clip
    ///     always fits the one mesh.
    /// </summary>
    public static int? TryGetVertexCount(ReadOnlySpan<byte> rom, ReadOnlySpan<byte> record = default)
    {
        if (GbaDhjCourse.IsDownhillJam(rom))
            return record.IsEmpty ? GbaDhjRiderCatalog.List(rom).FirstOrDefault()?.Model.VertexCount
                : GbaDhjRiderCatalog.TryResolve(rom, record)?.Model.VertexCount;
        if (record.Length == GbaThps3ProRoster.RecordSize)
        {
            return GbaThps3ProRoster.IsCartridge(rom)
                ? TryFindThps3Pro(rom, record)?.Rider.VertexCount
                : TryFindThps4Pro(rom, record)?.VertexCount;
        }
        var thps2 = GbaSkaterModel.TryLocate(rom);
        if (thps2 != null)
        {
            return thps2.VertCounts.Sum(static count => count);
        }

        var thps3 = GbaThps3RiderModel.TryLocate(rom);
        if (thps3 != null)
        {
            return MatchesThps3Directory(rom, record, thps3) ? thps3.Rider.VertexCount : null;
        }

        return TryFindS3DModel(rom, record)?.VertexCount
               ?? TryFindThps4Model(rom, record)?.VertexCount;
    }

    private static bool ContainsPartPose(ReadOnlySpan<byte> rom, IReadOnlyList<int> previous, int offset)
    {
        const int size = GbaDhjModel.PartPoseSize * GbaDhjModel.GroupCount;
        var candidate = rom.Slice(offset, size);
        foreach (var existing in previous)
            if (candidate.SequenceEqual(rom.Slice(existing, size))) return true;
        return false;
    }

    /// <summary>The clip's export name: the trick where one owns it, else the synthetic label.</summary>
    public static string ExportName(Entry entry)
    {
        return entry.TrickName != null
            ? AnimationExportName.ForMesh(string.Empty, entry.TrickName)
            : $"anim_{entry.Index}";
    }

    /// <summary>
    ///     The export name of one clip index, or the synthetic label when the
    ///     ROM carries no decodable rider.
    /// </summary>
    public static string ExportName(ReadOnlySpan<byte> rom, int clipIndex, ReadOnlySpan<byte> record = default)
    {
        var entries = TryList(rom, record);
        return entries != null && clipIndex >= 0 && clipIndex < entries.Count
            ? ExportName(entries[clipIndex])
            : $"anim_{clipIndex}";
    }

    /// <summary>
    ///     One clip: its table index, tick count (0 = authored-empty),
    ///     distinct pose frames, and the proven trick name if one owns it.
    /// </summary>
    public readonly record struct Entry(int Index, int TickCount, int DistinctFrames, string? TrickName);
}
