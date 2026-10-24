using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgPoseRendererCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void All76ProfilesMatch2432NativeViewsAndAll44680SourceCacheOrientations()
    {
        Assert.SkipUnless(paths.HasSampleBuilds && paths.HasGoldenFiles, "Mobile corpus and golden files required.");
        using var document =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobilePgPoseRender.json")));
        var packages = 0;
        var views = 0;
        var images = 0;
        long pixels = 0;
        long cachePixels = 0;
        foreach (var row in document.RootElement.GetProperty("variants").EnumerateArray())
        {
            var file = PgBodyFile.Read(MobileCorpus.Package(paths.SampleBuildsDir, row.GetProperty("package").GetString()!),
                TestContext.Current.CancellationToken);
            Assert.Equal(row.GetProperty("package").GetString(), file.Data.Package);
            PgPoseRenderPlan? last = null;
            foreach (var view in row.GetProperty("views").EnumerateArray())
            {
                var state = view.GetProperty("state");
                var plan = PgPoseRenderer.Plan(file, new PgPoseState(view.GetProperty("clip").GetInt32(),
                        view.GetProperty("phase").GetInt32(),
                        view.GetProperty("mirror").GetBoolean(), state[0].GetInt32(), state[1].GetInt32(),
                        state[2].GetInt32(), state[3].GetInt32()),
                    true, TestContext.Current.CancellationToken);
                Assert.Equal((view.GetProperty("width").GetInt32(), view.GetProperty("height").GetInt32()),
                    (plan.View.Width, plan.View.Height));
                Assert.Equal(view.GetProperty("commandsSha256").GetString(), Hash(Canonical(plan.Components)));
                Assert.Equal(view.GetProperty("worldBounds").EnumerateArray().Select(v => v.GetInt32()),
                    [
                        plan.WorldBounds.Left, plan.WorldBounds.Top, plan.WorldBounds.Right, plan.WorldBounds.Bottom
                   ]);
                Assert.Equal(view.GetProperty("rgbaSha256").GetString(),
                    Hash(PgPoseRenderer.Render(plan, TestContext.Current.CancellationToken)));
                views++;
                pixels += (long)plan.View.Width * plan.View.Height;
                last = plan;
            }

            Assert.NotNull(last);
            var atlases = file.Data.Atlases.ToDictionary(atlas => (atlas.Part, atlas.Variant));
            var raw = file.Data.Resources.Single(resource => resource.ResourceId == file.Data.ResourceBase + 7).Bytes;
            foreach (var expected in row.GetProperty("cacheImages").EnumerateArray())
            {
                var atlas = atlases[
                    (expected.GetProperty("part").GetInt32(), expected.GetProperty("variant").GetInt32())];
                var orientation = expected.GetProperty("orientation").GetInt32();
                var turn = orientation / atlas.CellCount;
                var cell = atlas.Cells[orientation % atlas.CellCount];
                var width = expected.GetProperty("width").GetInt32();
                var height = expected.GetProperty("height").GetInt32();
                var offset = atlas.ImageOffset;
                var zero = (raw[offset + 5] << 16) | (raw[offset + 6] << 8) | raw[offset + 7];
                var view = new PgPoseView(0, 0, width, height);
                var draw = new PgPoseDraw(0, 0, width, height, cell, turn, atlas.Mirror != 0, zero, zero == 0xff00ff);
                var plan = new PgPoseRenderPlan(last.Profile, last.Pose, last.State, view, view, last.WorldBounds, [],
                    [draw]);
                var rendered = PgPoseRenderer.Render(plan, TestContext.Current.CancellationToken);
                // The source cache retains RGB beneath alpha zero; a composited
                // canvas discards those hidden colors. Compare the cache through
                // the same transparent-canvas operation in the independent golden.
                Assert.Equal(expected.GetProperty("compositedRgbaSha256").GetString(), Hash(rendered));
                images++;
                cachePixels += (long)width * height;
            }

            packages++;
        }

        Assert.Equal((76, 2432, 44680, 129821184L, 7229640L), (packages, views, images, pixels, cachePixels));
    }

    internal static byte[] Canonical(IReadOnlyList<PgPoseComponentSelection> components)
    {
        var text = new StringBuilder();
        foreach (var c in components)
        {
            object?[] values =
            [
                c.Component, c.Part, c.Direction[0], c.Direction[1], c.Length, c.Bend, c.Extent, c.Angle16,
                c.World[0], c.World[1], c.Center[0], c.Center[1], c.Variant, c.MetricError, c.Orientation, c.Cell,
                c.Turn,
                c.VariantMirror switch { true => 1, false => 0, null => (int?)null }, c.X, c.Y, c.Width, c.Height, c.Transform,
                c.NativeSheetX, c.NativeSheetWidth, c.NativeSheetHeight
            ];
            text.AppendJoin('|',
                values.Select(value => value switch
                {
                    null => "-",
                    IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                    _ => value.ToString()
                }));
            text.Append('\n');
        }

        return Encoding.ASCII.GetBytes(text.ToString());
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}