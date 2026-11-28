using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThawWorldzoneCaptureCommandTests(TestPaths paths)
{
    [Theory]
    [InlineData("--camera-target=1,2,3", "both --camera-eye and --camera-target")]
    [InlineData("--camera-eye=0,0,0 --camera-target=1,X,0", "--camera-target requires three finite")]
    [InlineData("--camera-eye=0,0,0 --camera-target=0,0,1 --elevation=10", "orbit")]
    [InlineData("--sky-background", "--sky-background requires an explicit perspective")]
    [InlineData("--sky-background --camera-target=0,0,1", "both --camera-eye and --camera-target")]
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
    [InlineData("z_sm.pak.ps2", "--sky-background requires the original sky package")]
    [InlineData("actor.skin.xen", "--sky-background requires a direct THAW PS2 WorldZone")]
    public async Task RequestedBackdropErrorsWithoutAnOwnedSkyOrADirectWorldzone(string name, string expected)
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

    [CorpusFact]
    public async Task MeshRenderCapturesOriginalSantaMonicaOnPortableBuild()
    {
        var input = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_sm.pak.ps2");
        Assert.SkipWhen(input == null, "Santa Monica retail PS2 PAK is unavailable.");
        var temp = Directory.CreateTempSubdirectory("nmt-thaw-worldzone-");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            var result = await MeshRenderCommand.Create(null, output)
                .Parse([input, "--worldzone-time-of-day", "day", "--azimuth", "55", "--elevation", "30",
                    "--size", "128", "-o", temp.FullName])
                .InvokeAsync(new InvocationConfiguration(), TestContext.Current.CancellationToken);
            Assert.Equal(0, result);
            var png = Assert.Single(temp.EnumerateFiles());
            Assert.Equal("z_sm.png", png.Name);
            Assert.True(png.Length > 1_000);
            Assert.Contains("skipped 0 ", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
