using System.CommandLine;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.CLI;
using SixLabors.ImageSharp.PixelFormats;
using Image = SixLabors.ImageSharp.Image;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThawWorldzoneCaptureCommandTests(TestPaths paths)
{
    [Theory]
    [InlineData("--camera-target=1,2,3", "both --camera-eye and --camera-target")]
    [InlineData("--camera-eye=0,0,0 --camera-target=1,X,0", "--camera-target requires three finite")]
    [InlineData("--camera-eye=0,0,0 --camera-target=0,0,1 --camera-up=0,X,0", "--camera-up requires three finite")]
    [InlineData("--camera-eye=0,0,0 --camera-target=0,0,1 --camera-up=0,0,2", "Camera up must not be parallel")]
    [InlineData("--camera-eye=0,0,0 --camera-target=0,0,1 --camera-aspect=-0.1", "aspect must be finite and positive")]
    [InlineData("--camera-eye=0,0,0 --camera-target=0,0,1 --elevation=10", "orbit")]
    [InlineData("--camera-eye=0,0,0 --camera-yaw=30", "requires both --camera-yaw and --camera-pitch")]
    [InlineData("--camera-eye=0,0,0 --camera-yaw=30 --camera-pitch=20 --camera-target=0,0,1", "Choose either")]
    [InlineData("--camera-eye=0,0,0 --camera-yaw=30 --camera-pitch=20 --camera-size=4097x448", "between 16 and 4096")]
    [InlineData("--sky-background", "--sky-background requires an explicit perspective")]
    [InlineData("--sky-background --camera-target=0,0,1", "both --camera-eye and --camera-target")]
    [InlineData("--time=4300000", "4294967295 milliseconds")]
    [InlineData("--worldzone-state NOT_A_STATE=on", "Invalid or repeated WorldZone state")]
    [InlineData("--worldzone-state TEST=visible --worldzone-state test=hidden", "Invalid or repeated WorldZone state")]
    public async Task CameraErrorsPrecedeOpeningAWorldzone(string arguments, string expected)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var temp = Directory.CreateTempSubdirectory("nmt-worldzone-camera-");
        try
        {
            var input = Path.Combine(temp.FullName, "z_sm.pak.ps2");
            await File.WriteAllBytesAsync(input, [], TestContext.Current.CancellationToken);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var result = await MeshRenderCommand.Create(null, output).Parse([input, .. arguments.Split(' ')])
                .InvokeAsync(new InvocationConfiguration(), TestContext.Current.CancellationToken);
            Assert.Equal(1, result);
            Assert.Contains(expected, output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("-12373.79,417.5575,15750.3", -4.19f, -89.9f)]
    [InlineData("-12861.95,-122.9364,19591.78", -178.9f, -69.1f)]
    public void CopiedB13PoseRetainsWorldBasisAndProjection(string eye, float yaw, float pitch)
    {
        var options = new MeshRenderOptions("z_sm_net.pak.ps2", null, 512, null, 10, null, null, null, null)
        {
            CameraEye = eye,
            CameraAngles = (yaw, pitch),
            CameraFov = 45,
            CameraSize = "1237x1105"
        };
        var camera = ThawWorldzoneCaptureCommand.GetCamera(options);
        Assert.NotNull(camera);
        Assert.Equal((1237, 1105), (camera.Width, camera.Height));
        var pose = MeshRenderPerspective.ParseClipboardPose(options);
        var (right, up, forward) = pose.GetBasis();
        Assert.InRange(Vector3.Distance(camera.ToClipPosition(forward), Vector3.UnitZ), 0, 1e-6f);
        var tanY = MathF.Tan(float.DegreesToRadians(45) / 2);
        Assert.InRange(Vector3.Distance(camera.ToClipPosition(up * tanY), Vector3.UnitY), 0, 1e-6f);
        Assert.InRange(Vector3.Distance(camera.ToClipPosition(right * (tanY * 1237 / 1105)), Vector3.UnitX), 0, 1e-6f);
    }

    [CorpusFact]
    public async Task CopiedMudPoseReplaysTheOrderedCpuPixelTrace()
    {
        var input = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_sm_net.pak.ps2");
        Assert.SkipWhen(input is null, "Retail Santa Monica multiplayer park is unavailable.");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var command = MeshRenderCommand.Create(null, output);
        var parsed = command.Parse([input, "--camera-eye=-12373.79,417.5575,15750.3", "--camera-yaw=-4.19",
            "--camera-pitch=-89.9", "--camera-fov=45", "--camera-size=1237x1105", "--worldzone-pixel=618,552"]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration(), TestContext.Current.CancellationToken));
        Assert.Contains("x=618 y=552", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("final_rgba=00366767", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("z_sm.pak.ps2", "--sky-background requires the original sky package")]
    [InlineData("actor.skin.xen", "--sky-background requires a THAW PS2 WorldZone")]
    public async Task RequestedBackdropErrorsWithoutAnOwnedSkyOrAWorldzone(string name, string expected)
    {
        var temp = Directory.CreateTempSubdirectory("nmt-worldzone-sky-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var input = Path.Combine(temp.FullName, name);
            await File.WriteAllBytesAsync(input, Ps2SceneCommandTests.CreateEmptyRecognizedWorldzonePak(), token);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var command = MeshRenderCommand.Create(null, output);
            var parsed = command.Parse([input, "--sky-background", "--camera-eye=0,0,0", "--camera-target=0,0,1",
                "-o", temp.FullName]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(1, await parsed.InvokeAsync(new InvocationConfiguration(), token));
            Assert.Contains(expected, output.ToString(), StringComparison.Ordinal);
            Assert.Empty(temp.EnumerateFiles("*.png"));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("z_sm.pak.ps2", "has no authored story flag")]
    [InlineData("actor.skin.xen", "--worldzone-state requires a THAW PS2 WorldZone")]
    public async Task StateSelectionRejectsUnownedFlags(string name, string expected)
    {
        var temp = Directory.CreateTempSubdirectory("nmt-worldzone-flag-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var input = Path.Combine(temp.FullName, name);
            await File.WriteAllBytesAsync(input, Ps2SceneCommandTests.CreateEmptyRecognizedWorldzonePak(), token);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var parsed = MeshRenderCommand.Create(null, output).Parse([input, "--worldzone-state", "UNKNOWN=hidden"]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(1, await parsed.InvokeAsync(new InvocationConfiguration(), token));
            Assert.Contains(expected, output.ToString(), StringComparison.Ordinal);
            Assert.Empty(temp.EnumerateFiles("*.png"));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public void PerspectiveCameraUsesItsUpAndProjectionRatioWithoutChangingOutputDimensions()
    {
        var options = new MeshRenderOptions("z_sm.pak.ps2", null, 512, null, 10, null, null, null, null)
        {
            CameraEye = "0,0,0",
            CameraTarget = "0,0,-1",
            CameraUp = "1,0,0",
            CameraFov = 90,
            CameraAspect = 2,
            CameraSize = "640x448"
        };
        var camera = ThawWorldzoneCaptureCommand.GetCamera(options);
        Assert.NotNull(camera);
        Assert.Equal((640, 448), (camera.Width, camera.Height));
        var point = new Vector3(2, -4, -4);
        Assert.InRange(Vector3.Distance(camera.ToClipPosition(point), new Vector3(2, 2, 4)), 0, 1e-6f);
        var view = camera.CreateView(1);
        Assert.Equal(-Vector3.UnitY, view.Right);
        Assert.Equal(Vector3.UnitX, view.Up);

        var displayDefault = ThawWorldzoneCaptureCommand.GetCamera(options with
        {
            CameraUp = null,
            CameraAspect = null
        });
        Assert.NotNull(displayDefault);
        Assert.InRange(Vector3.Distance(displayDefault.ToClipPosition(point), new Vector3(1.4f, -4, 4)), 0, 1e-6f);
    }

    [CorpusFact]
    public async Task SantaMonicaCanCaptureTheCourthouseAfterTheRoofBreaks()
    {
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds is null, "Santa Monica retail PS2 install is unavailable.");
        var buildName = paths.ResolveBuildName("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)");
        var input = Path.Combine(builds, buildName, "DATAP", "worlds", "worldzones", "z_sm", "z_sm.pak.ps2");
        Assert.SkipWhen(!File.Exists(input), "Santa Monica retail PS2 PAK is unavailable.");
        var temp = Directory.CreateTempSubdirectory("nmt-courthouse-state-");
        try
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var parsed = MeshRenderCommand.Create(null, output).Parse([input,
                "--worldzone-time-of-day", "night", "--worldzone-state", "NODEFLAG_Z_SM_COURTHOUSEROOF_BEFORE=hidden",
                "--worldzone-state", "NODEFLAG_Z_SM_COURTHOUSEROOF_AFTER=visible",
                "--camera-eye=-10088.336457,-64.342395,13220.620246",
                "--camera-target=-10557.43,-364.82,12390.16", "--camera-up=-0.169700,0.953485,-0.249136",
                "--camera-size=640x448", "--camera-fov=57.175449", "--camera-aspect=1.7777778", "-o", temp.FullName]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration(), TestContext.Current.CancellationToken));
            using var image = Image.Load<Rgba32>(Assert.Single(temp.EnumerateFiles("*.png")).FullName);
            // The May 7 23:39:34 retail frame shows the facade (59,64,56) at this sample.
            // At the same camera the fresh-story roof covers it with (7,16,24).
            var pixel = image[500, 64];
            Assert.InRange((int)pixel.R, 55, 65);
            Assert.InRange((int)pixel.G, 60, 70);
            Assert.InRange((int)pixel.B, 52, 62);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public async Task NamedSantaMonicaMatchesDirectCaptureFromExtractedAndPackedSources()
    {
        var input = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_sm.pak.ps2");
        Assert.SkipWhen(input == null, "Santa Monica retail PS2 PAK is unavailable.");
        var temp = Directory.CreateTempSubdirectory("nmt-thaw-worldzone-");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            var token = TestContext.Current.CancellationToken;
            var datap = Directory.GetParent(input)!.Parent!.Parent!.Parent!;
            var install = datap.Parent!.FullName;
            string[] captureOptions = ["--worldzone-time-of-day", "day", "--azimuth", "55", "--elevation", "30",
                "--time", "1.5", "--size", "128"];
            var command = MeshRenderCommand.Create(null, output);
            var directPng = await CaptureAsync("direct", input);
            Assert.Equal(directPng, await CaptureAsync("named", datap.FullName, "--level", "Santa Monica"));

            var fromInstall = new MeshRenderOptions(install, null, 128, null, 30, null, null, null, null)
            {
                LevelName = "z_sm"
            };
            Assert.Equal(input, ThawWorldzoneNamedInput.Resolve(fromInstall, token).Input);

            var wad = Path.Combine(install, "DATAP.WAD");
            if (File.Exists(wad))
            {
                Assert.Equal(directPng, await CaptureAsync("packed", wad, "--level", "z_sm"));
                var fromWad = ThawWorldzoneNamedInput.Resolve(fromInstall with { Input = wad, LevelName = "z_sm_net" }, token);
                Assert.Equal(wad, fromWad.Input);
                Assert.Equal("worlds/worldzones/z_sm/z_sm_net.pak.ps2", fromWad.EntryPath);
                Assert.Null(fromWad.LevelName);
                Assert.True(fromWad.IsWorldzone);
            }

            async Task<byte[]> CaptureAsync(string directory, params string[] sources)
            {
                var destination = temp.CreateSubdirectory(directory);
                output.GetStringBuilder().Clear();
                var result = await command.Parse([.. sources, .. captureOptions, "-o", destination.FullName])
                    .InvokeAsync(new InvocationConfiguration(), token);
                Assert.True(result == 0, output.ToString());
                Assert.Contains("skipped 0 ", output.ToString(), StringComparison.Ordinal);
                var png = Assert.Single(destination.EnumerateFiles());
                Assert.Equal("z_sm.png", png.Name);
                Assert.True(png.Length > 1_000);
                return await File.ReadAllBytesAsync(png.FullName, token);
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
