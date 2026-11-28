// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneSkySourceTests(TestPaths paths)
{
    private const string Game = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string Zone = "worlds/worldzones/z_sm/z_sm.pak.ps2";
    private const string Sky = "skies/default_sky/default_sky.pak.ps2";
    private static readonly (uint Texture, ulong Tex0, int Vertices, int Indices)[] OriginalLeaves =
    [
        (0x80ABB525, 0x2006B305D930AC00, 60, 96),
        (0xB143AFB8, 0x2006B205D930AC80, 32, 48),
        (0x1734A40C, 0x2006B285D930AC40, 32, 48),
        (0xD2939A82, 0x2006B385D930ABC0, 32, 48)
    ];

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalSantaMonicaRetainsFourSkyTreeLeavesFromItsOwnDatap(bool packed)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original PS2 game unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Game));
        var data = Path.Combine(root, "DATAP");
        var zone = Path.Combine(data, Zone);
        var wad = Path.Combine(root, "DATAP.WAD");
        Assert.SkipUnless(packed ? File.Exists(wad) : File.Exists(zone) && File.Exists(Path.Combine(data, Sky)),
            "Original PS2 Santa Monica sky unavailable.");
        var token = TestContext.Current.CancellationToken;
        const float scale = 0.0254f;
        Ps2WorldzonePreparedSky? sky;
        if (packed)
        {
            var backend = ArchiveAssetBackend.TryOpen(wad);
            Assert.NotNull(backend);
            using (backend.FileSystem)
            {
                var member = Assert.Single(backend.Entries, e => e.FullName == Zone);
                var source = new ArchiveAssetSource(backend, member);
                sky = Ps2WorldzoneSkySource.TryPrepare(source, source.ReadBytes(), WorldzoneTimeOfDay.Day, scale, token);
            }
        }
        else
        {
            sky = Ps2WorldzoneSkySource.TryPrepare(new FileSystemAssetSource(zone), File.ReadAllBytes(zone),
                WorldzoneTimeOfDay.Day, scale, token);
        }
        Assert.NotNull(sky);
        Assert.Equal(0x809B8076u, sky.Colour);
        Assert.EndsWith(packed ? "DATAP.WAD::" + Sky : "/DATAP/" + Sky, sky.SourceName.Replace('\\', '/'));
        Assert.Equal(OriginalLeaves.Length, sky.Draws.Count);
        for (var i = 0; i < OriginalLeaves.Length; i++)
        {
            var draw = sky.Draws[i];
            var expected = OriginalLeaves[i];
            Assert.Equal(new Ps2WorldzoneDrawId("00009700", i, "sky", 0), draw.Id);
            Assert.Equal(i, draw.DrawOrdinal);
            Assert.Equal(expected.Vertices, draw.Vertices.Length);
            Assert.Equal(expected.Indices, draw.Indices.Length);
            Assert.Equal(expected.Texture, draw.TextureResolution.Checksum);
            Assert.Equal("default_sky.pak.ps2::00000170", draw.TextureResolution.EntryLabel);
            Assert.NotNull(draw.Texture);
            Assert.Equal(expected.Tex0, draw.State.Tex0);
            Assert.Equal(0xAUL, draw.State.Alpha);
            Assert.Equal(0x50000UL, draw.State.Test);
            Assert.Equal(0x7CUL, draw.State.DrawPrimTemplate);
            Assert.Equal(Matrix4x4.CreateScale(scale), draw.Transform);
        }
        Assert.Equal(new Vector3(44185.53125f, -39823.4375f, -44185.59375f), sky.Draws[0].Vertices.Span[0].Position);
        Assert.Null(Ps2WorldzoneSkySource.TryPrepare(new BufferedAssetSource(zone, "z_sm.pak.ps2", []), [],
            WorldzoneTimeOfDay.Day, scale, token));
    }
}
