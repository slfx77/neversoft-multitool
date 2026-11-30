using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgSceneRendererTests(TestPaths paths)
{
    [CorpusFact]
    public void NativeViewsRetainAllIndependentDrawCallsAndPixelsExceptDeclaredTriangleEdges()
    {
        using var golden = Golden();
        var sources = golden.RootElement.GetProperty("profiles").EnumerateArray().ToDictionary(
            row => row.GetProperty("package").GetString()!, Read);
        var views = 0;
        var count = 0;
        var pixels = 0;
        var edgeDifferences = 0;
        foreach (var view in golden.RootElement.GetProperty("views").EnumerateArray())
        {
            var source = sources[view.GetProperty("package").GetString()!];
            var viewport = Ints(view.GetProperty("viewport"));
            var camera = Ints(view.GetProperty("camera"));
            var profile = new PgSceneRenderProfile(viewport[0], viewport[1], 12000, "direct-triangles");
            Assert.Equal(source.Profile.ViewportWidth, profile.Width);
            Assert.Equal(source.Profile.ViewportHeight, profile.Height);
            var plan = PgSceneRenderer.Prepare(source.Data, view.GetProperty("area").GetInt32(), profile,
                new PgSceneCamera(camera[0], camera[1]));
            var expectedCalls = view.GetProperty("calls").EnumerateArray().ToArray();
            Assert.Equal(expectedCalls.Length, plan.Calls.Count);
            for (var index = 0; index < plan.Calls.Count; index++)
            {
                CompareCall(expectedCalls[index], plan.Calls[index]);
            }

            var rendered = PgSceneRenderer.Render(plan, TestContext.Current.CancellationToken);
            var png = view.GetProperty("referencePng").GetBytesFromBase64();
            Assert.Equal(view.GetProperty("referencePngSha256").GetString(), Hash(png));
            var parsed = StandardImageFile.Parse(png);
            Assert.True(parsed.Success);
            var expected = Assert.Single(parsed.Textures).Pixels!;
            Assert.Equal(view.GetProperty("rgbaSha256").GetString(), Hash(expected));
            Assert.Equal(expected.Length, rendered.Composite.Length);
            var triangles = plan.Calls.Where(call => call.Kind == "fillTriangle").ToArray();
            for (var pixel = 0; pixel < viewport[0] * viewport[1]; pixel++)
            {
                if (expected.AsSpan(pixel * 4, 4).SequenceEqual(rendered.Composite.AsSpan(pixel * 4, 4)))
                {
                    continue;
                }

                var x = pixel % viewport[0];
                var y = pixel / viewport[0];
                Assert.True(triangles.Any(call => NearEdge(x, y, call.Points)),
                    $"Non-edge mismatch in {source.PackageSha256}, area {plan.Area}, camera {plan.Camera}, pixel {x},{y}.");
                edgeDifferences++;
            }

            Assert.All(rendered.Layers[4], value => Assert.Equal((byte)0, value));
            views++;
            count += plan.Calls.Count;
            pixels += viewport[0] * viewport[1];
        }

        Assert.Equal((96, 4638, 1898496), (views, count, pixels));
        Console.WriteLine(
            $"PG native views: {views}, ordered calls: {count}, pixels: {pixels}, declared triangle-edge differences: {edgeDifferences}.");
    }

    [CorpusFact]
    public void UnsupportedNativeViewsAndCancellationFailBeforeRasterization()
    {
        using var golden = Golden();
        var source = Read(golden.RootElement.GetProperty("profiles")[0]);
        var profile = new PgSceneRenderProfile(128, 149, 12000, "direct-triangles");

        void Reject(PgSceneRenderProfile changed, int area = 0, PgSceneCamera? camera = null)
        {
            Assert.Throws<InvalidDataException>(() =>
                PgSceneRenderer.Prepare(source.Data, area, changed, camera ?? new PgSceneCamera(0, 0)));
        }

        Reject(profile, -1);
        Reject(profile, source.Data.Areas.Count);
        Reject(profile with { Width = 1025 });
        Reject(profile with { Height = 0 });
        Reject(profile with { Projection = 0 });
        Reject(profile with { PointChainMode = "cached-indexed-triangles" });
        Reject(profile, camera: new PgSceneCamera(int.MinValue, 0));
        Reject(profile, camera: new PgSceneCamera(0, 1_000_001));
        Assert.Throws<OperationCanceledException>(() =>
            PgSceneRenderer.Prepare(source.Data, 0, profile, new PgSceneCamera(0, 0), new CancellationToken(true)));
        var plan = PgSceneRenderer.Prepare(source.Data, 0, profile, new PgSceneCamera(0, 0));
        Assert.Throws<OperationCanceledException>(() => PgSceneRenderer.Render(plan, new CancellationToken(true)));
    }

    [Fact]
    public void BoundsRetainNativeMaximumThenElseMinimumOrder()
    {
        Assert.Equal(new PgSceneScreenPoint(unchecked(2 - int.MaxValue), unchecked(4 - int.MaxValue)),
            PgSceneRenderer.NativeBounds([new PgPoint(1, 2), new PgPoint(2, 4)]));
        Assert.Equal(new PgSceneScreenPoint(7, 5),
            PgSceneRenderer.NativeBounds([new PgPoint(-7, -5), new PgPoint(-3, -1)]));
        Assert.Equal(new PgSceneScreenPoint(3, 6),
            PgSceneRenderer.NativeBounds([new PgPoint(3, 6), new PgPoint(0, 0)]));
    }

    private JsonDocument Golden()
    {
        Assert.SkipUnless(paths.HasSampleBuilds && paths.HasGoldenFiles,
            "Original mobile corpus and golden references required.");
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobilePgSceneRenders.json")));
    }

    private PgSceneSource Read(JsonElement row)
    {
        var package = row.GetProperty("package").GetString()!;
        var original = MobileCorpus.Package(paths.SampleBuildsDir, package,
            row.TryGetProperty("outputPath", out var legacyDirectory) ? legacyDirectory.GetString() : null);
        var source = PgSceneSource.Read(original);
        Assert.Equal(package, source.PackageSha256);
        Assert.True(source.IsKnownOriginalPackage);
        return source;
    }

    private static void CompareCall(JsonElement expected, PgSceneDrawCall actual)
    {
        Assert.Equal(expected.GetProperty("layer").GetInt32(), actual.Layer);
        Assert.Equal(expected.GetProperty("placement").GetInt32(), actual.Placement);
        Assert.Equal(expected.GetProperty("kind").GetString(), actual.Kind);
        Assert.Equal(Ints(expected.GetProperty("clip")),
            new[] { actual.Clip.Left, actual.Clip.Top, actual.Clip.Right, actual.Clip.Bottom });
        if (actual.Kind == "fillTriangle")
        {
            Assert.Equal(expected.GetProperty("points").EnumerateArray().SelectMany(Ints),
                actual.Points.SelectMany(point => new[] { point.X, point.Y }));
        }
        else
        {
            Assert.Equal(expected.GetProperty("x").GetInt32(), actual.X);
            Assert.Equal(expected.GetProperty("y").GetInt32(), actual.Y);
            Assert.Equal(expected.GetProperty("width").GetInt32(), actual.Width);
            Assert.Equal(expected.GetProperty("height").GetInt32(), actual.Height);
        }

        if (actual.Kind == "drawImage")
        {
            var reference = expected.GetProperty("source");
            Assert.NotNull(actual.Source);
            Assert.NotNull(actual.Image);
            if (reference[0].ValueKind == JsonValueKind.String)
            {
                Assert.Equal("backdrop", actual.Source.Kind);
                Assert.Equal(-1, actual.Source.Layer);
            }
            else
            {
                Assert.Equal("bank", actual.Source.Kind);
                Assert.Equal(reference[0].GetInt32(), actual.Source.Layer);
            }

            Assert.Equal(reference[1].GetInt32(), actual.Source.Index);
        }
        else
        {
            Assert.Equal(Ints(expected.GetProperty("color")), actual.Color.Select(value => (int)value));
        }
    }

    private static bool NearEdge(int x, int y, IReadOnlyList<PgSceneScreenPoint> points)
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

    private static int[] Ints(JsonElement value)
    {
        return value.EnumerateArray().Select(item => item.GetInt32()).ToArray();
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
