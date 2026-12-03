using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgSceneAllViewsTests(TestPaths paths)
{
    [CorpusFact]
    public void EveryAuditedHandsetRetainsIndependentOrderedCallsAndNativeViewPixels()
    {
        Assert.SkipUnless(paths.HasSampleBuilds && paths.HasGoldenFiles,
            "Original mobile corpus and golden references required.");
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobilePgSceneAllViews.json")));
        var viewsByPackage = golden.RootElement.GetProperty("views").EnumerateArray()
            .ToLookup(view => view.GetProperty("package").GetString()!);
        var packages = 0;
        var views = 0;
        var calls = 0;
        var pixels = 0;
        var edgeDifferences = 0;
        var cachedViews = 0;
        foreach (var profileRow in golden.RootElement.GetProperty("profiles").EnumerateArray())
        {
            var package = profileRow.GetProperty("package").GetString()!;
            var source = PgSceneSource.Read(MobileCorpus.Package(paths.SampleBuildsDir, profileRow.GetProperty("package").GetString()!));
            Assert.Equal(package, source.PackageSha256);
            Assert.True(source.IsKnownOriginalPackage);
            foreach (var view in viewsByPackage[package])
            {
                var camera = Ints(view.GetProperty("camera"));
                var viewport = Ints(view.GetProperty("viewport"));
                var plan = PgSceneRenderer.Prepare(source, view.GetProperty("area").GetInt32(),
                    new PgSceneCamera(camera[0], camera[1]), TestContext.Current.CancellationToken);
                Assert.Equal(viewport, new[] { plan.Profile.Width, plan.Profile.Height });
                Assert.Equal(profileRow.GetProperty("projection").GetInt32(), plan.Profile.Projection);
                Assert.Equal(profileRow.GetProperty("pointChainMode").GetString(), plan.Profile.PointChainMode);
                Assert.Equal(profileRow.GetProperty("clipColoredRectangleX").GetBoolean(),
                    plan.Profile.ClipColoredRectangleX);
                Assert.Equal(profileRow.GetProperty("rectangleRepair").GetString() != "none",
                    plan.Profile.RepairColoredRectangles);
                var cached = plan.Profile.PointChainMode == "cached-indexed-triangles";
                Assert.Equal(cached ? "cached-images" : profileRow.GetProperty("triangleApi").GetString(),
                    plan.Profile.TriangleApi);
                Assert.Equal(view.GetProperty("drawCalls").GetInt32(), plan.Calls.Count);
                Assert.True(
                    view.GetProperty("orderedCallsSha256").GetString() ==
                    Hash(Encoding.ASCII.GetBytes(Canonical(plan.Calls))),
                    $"Ordered calls differ in {package}, area {plan.Area}, camera {plan.Camera}.");
                var triangles = view.GetProperty("trianglePoints").EnumerateArray()
                    .Select(row =>
                        row.EnumerateArray()
                            .Select(point => new PgSceneScreenPoint(point[0].GetInt32(), point[1].GetInt32()))
                            .ToArray()).ToArray();
                Assert.Equal(triangles.Length, plan.Calls.Count(call => call.Kind == "fillTriangle"));
                if (cached)
                {
                    Assert.Empty(triangles);
                }

                var png = view.GetProperty("pngBase64").GetBytesFromBase64();
                Assert.Equal(view.GetProperty("pngSha256").GetString(), Hash(png));
                var parsed = StandardImageFile.Parse(png);
                Assert.True(parsed.Success);
                var expected = Assert.Single(parsed.Textures).Pixels!;
                Assert.Equal(view.GetProperty("rgbaSha256").GetString(), Hash(expected));
                var rendered = PgSceneRenderer.Render(plan, TestContext.Current.CancellationToken);
                Assert.Equal(expected.Length, rendered.Composite.Length);
                for (var pixel = 0; pixel < viewport[0] * viewport[1]; pixel++)
                {
                    if (expected.AsSpan(pixel * 4, 4).SequenceEqual(rendered.Composite.AsSpan(pixel * 4, 4)))
                    {
                        continue;
                    }

                    var x = pixel % viewport[0];
                    var y = pixel / viewport[0];
                    Assert.True(!cached && triangles.Any(points => NearEdge(x, y, points)),
                        $"Non-edge mismatch in {package}, area {plan.Area}, camera {plan.Camera}, pixel {x},{y}.");
                    edgeDifferences++;
                }

                Assert.All(rendered.Layers[4], value => Assert.Equal((byte)0, value));
                views++;
                calls += plan.Calls.Count;
                pixels += viewport[0] * viewport[1];
                if (cached)
                {
                    cachedViews++;
                }
            }

            packages++;
        }

        // Every view the golden describes was rendered; the golden's own totals must add up to it.
        Assert.Equal((golden.RootElement.GetProperty("viewCount").GetInt32(), golden.RootElement.GetProperty("drawCalls").GetInt32(),
                golden.RootElement.GetProperty("pixels").GetInt32()), (views, calls, pixels));
        Assert.True(packages > 0 && cachedViews > 0);
        Console.WriteLine(
            $"PG all-profile views: {views}, ordered calls: {calls}, pixels: {pixels}, exact cached views: {cachedViews}, declared direct-triangle edge differences: {edgeDifferences}.");
    }

    private static string Canonical(IReadOnlyList<PgSceneDrawCall> calls)
    {
        var text = new StringBuilder();
        foreach (var call in calls)
        {
            var triangle = call.Kind == "fillTriangle";
            var source = call.Source;
            string[] fields =
            [
                N(call.Layer), N(call.Placement), call.Kind, N(call.Clip.Left), N(call.Clip.Top), N(call.Clip.Right),
                N(call.Clip.Bottom),
                triangle ? "-" : N(call.X), triangle ? "-" : N(call.Y), triangle ? "-" : N(call.Width),
                triangle ? "-" : N(call.Height),
                call.Kind == "drawImage" ? "-" : Convert.ToHexStringLower(call.Color), source?.Kind ?? "-",
                source == null ? "-" : N(source.Layer), source == null ? "-" : N(source.Index),
                source == null ? "-" : N(source.Segment),
                triangle ? call.Api! : "-",
                triangle ? string.Join(',', call.Points.SelectMany(point => new[] { N(point.X), N(point.Y) })) : "-"
            ];
            text.AppendJoin('|', fields).Append('\n');
        }

        return text.ToString();
    }

    private static bool NearEdge(int x, int y, PgSceneScreenPoint[] points)
    {
        for (var i = 0; i < 3; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % 3];
            if (x < Math.Min(a.X, b.X) - 1 || x > Math.Max(a.X, b.X) + 1 || y < Math.Min(a.Y, b.Y) - 1 ||
                y > Math.Max(a.Y, b.Y) + 1)
            {
                continue;
            }

            var dx = (long)b.X - a.X;
            var dy = (long)b.Y - a.Y;
            if (Math.Abs(dx * (y - a.Y) - dy * (x - a.X)) <= Math.Abs(dx) + Math.Abs(dy))
            {
                return true;
            }
        }

        return false;
    }

    private static string N(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static int[] Ints(JsonElement value)
    {
        return value.EnumerateArray().Select(item => item.GetInt32()).ToArray();
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}