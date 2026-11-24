using System.Numerics;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class GbaThps3RiderClipPoseTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Clip226RetainsTheFaceThatUnfoldsOnItsSecondTick(bool named)
    {
        var path = paths.FindRetailThpsGbaRom(3);
        Assert.SkipWhen(path is null, "THPS3 GBA cartridge unavailable.");
        var rom = File.ReadAllBytes(path);
        var model = GbaThps3RiderModel.TryLocate(rom);
        Assert.NotNull(model);
        var pro = named ? GbaThps3ProRoster.Read(rom).First() : null;
        var record = pro is null
            ? rom.AsSpan(model.DirectoryOffset, GbaThps3RiderModel.DirectoryRecordSize).ToArray()
            : rom.AsSpan(pro.RecordOffset, GbaThps3ProRoster.RecordSize).ToArray();
        var native = new GbaThps3RiderNativeSource(record, rom) { Pro = pro };
        var document = ModelDocument.CreateNative(pro?.Name ?? "rider", ModelSourceKind.GbaModel, native);
        Assert.True(GbaThps3RiderAnimatedWriter.TryPopulate(document, native, 226));

        // The seventh triangle in material 1 is source face 22, using vertices 13,15,14.
        // In physical frame 4676 the points lie on one line. In 4677 they span an area.
        var primitive = Assert.Single(document.Meshes.Single().Primitives, value => value.Name == "m01");
        var start = primitive.Indices[18];
        Assert.NotNull(primitive.MorphTargets);
        var next = Assert.Single(primitive.MorphTargets, target => target.Name == "anim_226_f4677");
        Vector3[] initial = named
            ? [new(-6, 86, 20), new(-4, 88, 18), new(2, 94, 12)]
            : [new(-6, 138, -4), new(-6, 142, -2), new(0, 146, -10)];
        Vector3[] second = [new(-8, 88, 20), new(-6, 90, 20), new(0, 96, 14)];
        for (var i = 0; i < 3; i++)
        {
            var position = primitive.Vertices[start + i].Position;
            Assert.Equal(initial[i], position);
            Assert.Equal(second[i], position + next.PositionDeltas[start + i]);
        }
        var track = Assert.Single(document.Animations).MorphChannel;
        Assert.NotNull(track);
        Assert.Equal(named ? 0f : 1f, track.Weights.Take(track.TargetCount).Sum());
    }
}
