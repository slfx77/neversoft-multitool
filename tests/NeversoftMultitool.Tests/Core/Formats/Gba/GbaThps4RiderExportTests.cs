using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins THPS4's models reaching the shipping routes: the carve, the generic
///     mesh parser, the shared clip catalogue and the archive-filesystem open path
///     the Meshes &amp; Characters tab uses.
/// </summary>
public sealed class GbaThps4RiderExportTests(TestPaths paths)
{
    private string? RomPath => paths.FindSampleFile(
        "Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)", "Tony Hawk's Pro Skater 4 (USA, Europe).gba");

    [CorpusFact]
    public void CarveEmitsEveryModelBesideTheLevels()
    {
        var romPath = RomPath;
        Assert.SkipWhen(romPath == null, "THPS4 GBA ROM sample not available");
        var rom = File.ReadAllBytes(romPath);

        var carve = GbaLevelCarver.Carve(rom);
        // Eight levels, six generic models, 18 named skaters, two ROM companion entries.
        Assert.Equal(34, carve.Count);
        Assert.Equal(
            [
                "models/00_rider.chr.gba", "models/01_model.chr.gba", "models/02_model.chr.gba",
                "models/03_model.chr.gba", "models/04_model.chr.gba", "models/05_model.chr.gba"
            ],
            carve.Where(c => c.Data.Length == GbaThps4RiderModel.DirectoryRecordSize)
                .Select(c => c.Path).ToArray());
        var named = carve.Where(c => c.Data.Length == GbaThps4ProRoster.RecordSize).ToArray();
        Assert.Equal(18, named.Length);
        Assert.Equal("models/00_tony_hawk.chr.gba", named[0].Path);
        Assert.Equal("models/17_roger.chr.gba", named[^1].Path);
        Assert.Equal(GbaLevelCarver.RomEntryPath, carve[^1].Path);
    }

    [CorpusFact]
    public void TheRiderConvertsThroughTheMeshParserStaticallyAndPerClip()
    {
        var romPath = RomPath;
        Assert.SkipWhen(romPath == null, "THPS4 GBA ROM sample not available");

        using var temp = new TempDirectory();
        GbaLevelCarver.ExtractFiles(romPath, temp.Path);
        var record = Path.Combine(temp.Path, "models", "00_rider.chr.gba");
        Assert.True(File.Exists(record));

        var parser = new MeshModelParser();

        MeshImportRequest Request(int? clip)
        {
            return new MeshImportRequest
            {
                Source = new FileSystemAssetSource(record),
                FileName = "00_rider.chr.gba",
                OutputStem = "00_rider",
                SourceKind = ModelSourceKind.GbaModel,
                GbaAnimationIndices = clip == null ? null : [clip.Value]
            };
        }

        // 239 declared faces: 166 body + 45 head + 28 deck. The 28 unclaimed ones
        // are deliberately not exported.
        var stat = parser.Parse(Request(null));
        Assert.Equal(239, stat.TriangleCount);
        Assert.Empty(stat.Animations);
        // The rider wears its rebuilt page now, so nothing is a diagnostic colour.
        Assert.All(stat.Materials, m => Assert.DoesNotContain("_debug", m.Name, StringComparison.Ordinal));
        Assert.All(stat.Meshes.SelectMany(m => m.Primitives).SelectMany(p => p.Vertices), v =>
        {
            Assert.InRange(v.TexCoord.X, 0f, 1f);
            Assert.InRange(v.TexCoord.Y, 0f, 1f);
        });

        var animated = parser.Parse(Request(0));
        var animation = Assert.Single(animated.Animations);
        Assert.Equal("anim_0", animation.Name);
        Assert.Equal(239, animated.TriangleCount);
        Assert.True(animation.MorphChannel!.TargetCount > 0);
        Assert.Equal(animation.MorphChannel.Times.Length * animation.MorphChannel.TargetCount,
            animation.MorphChannel.Weights.Length);

        // Fail-closed: a clip index this model does not have falls back to the
        // static export rather than producing an empty animation.
        var beyond = parser.Parse(Request(9999));
        Assert.Empty(beyond.Animations);
        Assert.Equal(239, beyond.TriangleCount);
    }

    /// <summary>
    ///     The six models have their own clip tables, so the shared catalogue must
    ///     answer per record — model 0 has 202 clips, model 2 none.
    /// </summary>
    [CorpusFact]
    public void TheClipCatalogueAnswersPerModel()
    {
        var romPath = RomPath;
        Assert.SkipWhen(romPath == null, "THPS4 GBA ROM sample not available");
        var rom = File.ReadAllBytes(romPath);
        var complex = GbaThps4RiderModel.TryLocate(rom)!;

        byte[] Record(int index)
        {
            return rom.AsSpan(
                complex.DirectoryOffset + index * GbaThps4RiderModel.DirectoryRecordSize,
                GbaThps4RiderModel.DirectoryRecordSize).ToArray();
        }

        Assert.Equal(202, GbaRiderClips.TryList(rom, Record(0))!.Count);
        Assert.Single(GbaRiderClips.TryList(rom, Record(1))!);
        Assert.Empty(GbaRiderClips.TryList(rom, Record(2))!);
        Assert.Equal(141, GbaRiderClips.TryGetVertexCount(rom, Record(0)));
        Assert.Equal(139, GbaRiderClips.TryGetVertexCount(rom, Record(1)));

        var pro = GbaThps4ProRoster.Read(rom).Single(p => p.Name == "Mindy");
        var rosterRecord = rom.AsSpan(pro.RecordOffset, GbaThps4ProRoster.RecordSize).ToArray();
        Assert.Equal(202, GbaRiderClips.TryList(rom, rosterRecord)!.Count);
        Assert.Equal(135, GbaRiderClips.TryGetVertexCount(rom, rosterRecord));
        rosterRecord[0] ^= 255;
        Assert.Null(GbaRiderClips.TryList(rom, rosterRecord));

        // With no record the catalogue answers for the playable rider.
        Assert.Equal(202, GbaRiderClips.TryList(rom)!.Count);
        Assert.Equal("anim_7", GbaRiderClips.ExportName(rom, 7, Record(0)));
    }

    [CorpusFact]
    public void ArchiveFileSystemOpensTheRomWithItsModels()
    {
        var romPath = RomPath;
        Assert.SkipWhen(romPath == null, "THPS4 GBA ROM sample not available");

        using var fs = ArchiveFileSystem.TryOpen(romPath);
        Assert.NotNull(fs);
        Assert.Equal(34, fs.Entries.Count);

        var rider = fs.FindByName("00_rider.chr.gba");
        Assert.NotNull(rider);
        Assert.Equal(GbaThps4RiderModel.DirectoryRecordSize, fs.ReadEntry(rider).Length);
        Assert.Equal("models", rider.Directory);
        Assert.Equal(MeshFileKind.GbaModel, MeshTypeDetector.DetectByName("00_rider.chr.gba").Kind);

        var mindy = Assert.Single(fs.Entries, entry => entry.FullName == "models/14_mindy.chr.gba");
        Assert.Equal(GbaThps4ProRoster.RecordSize, fs.ReadEntry(mindy).Length);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"nmt-gba-thps4-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
