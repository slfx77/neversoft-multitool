using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class FoundryCaptureCommandTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";

    [CorpusFact]
    public async Task FoundryIncludesTheOriginalStartupPropsUnlessLevelObjectsAreDisabled()
    {
        var input = paths.FindSampleFile(Build, "SKATE3.WAD");
        Assert.SkipWhen(input is null, "The original Foundry archive is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var composedDirectory = Directory.CreateTempSubdirectory("nmt-foundry-composed-");
        var terrainDirectory = Directory.CreateTempSubdirectory("nmt-foundry-terrain-");
        try
        {
            using var composed = await Capture(composedDirectory, false);
            using var terrain = await Capture(terrainDirectory, true);
            Assert.Equal((640, 448), (composed.Width, composed.Height));
            Assert.Equal((composed.Width, composed.Height), (terrain.Width, terrain.Height));
            var changedPixels = 0;
            var discardedBits = 0;
            composed.ProcessPixelRows(terrain, (composedRows, terrainRows) =>
            {
                for (var y = 0; y < composedRows.Height; y++)
                {
                    var after = composedRows.GetRowSpan(y);
                    var before = terrainRows.GetRowSpan(y);
                    for (var x = 0; x < after.Length; x++)
                    {
                        discardedBits |= (after[x].R | after[x].G | after[x].B |
                                          before[x].R | before[x].G | before[x].B) & 7;
                        if (after[x].R != before[x].R || after[x].G != before[x].G || after[x].B != before[x].B)
                        {
                            changedPixels++;
                        }
                    }
                }
            });
            Assert.Equal(0, discardedBits);
            Assert.True(changedPixels > 500, $"Only {changedPixels} pixels changed when the startup props were enabled.");
        }
        finally
        {
            foreach (var outputFile in composedDirectory.EnumerateFiles())
                outputFile.Delete();
            composedDirectory.Delete();
            foreach (var outputFile in terrainDirectory.EnumerateFiles())
                outputFile.Delete();
            terrainDirectory.Delete();
        }

        async Task<Image<Rgba32>> Capture(DirectoryInfo directory, bool terrainOnly)
        {
            // The same prop-facing camera as the original-source draw-order regression.
            string[] objects = terrainOnly ? ["--no-level-objects"] : [];
            string[] arguments = [input!, "--level", "Foundry", .. objects, "-o", directory.FullName,
                "--camera-eye=-3860,-42,535", "--camera-target=-3530,-267,785", "--camera-up=0,1,0",
                "--camera-fov=58", "--camera-size=640x448"];
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var parsed = MeshRenderCommand.Create(null, output).Parse(arguments);
            Assert.Empty(parsed.Errors);
            var status = await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, token);
            Assert.True(status == 0, output.ToString());
            var png = Assert.Single(directory.EnumerateFiles("*.png"));
            Assert.Equal("Foun.png", png.Name);
            return Image.Load<Rgba32>(png.FullName);
        }
    }

    [CorpusTheory]
    [InlineData("WAD")]
    [InlineData("Install")]
    [InlineData("BSP")]
    public async Task FoundryCapturesTheOriginalGsColorDomainWithoutAWindowsRenderer(string source)
    {
        var loose = source == "BSP";
        var input = loose
            ? paths.FindSampleFiles(Build, "Foun.bsp").SingleOrDefault(path =>
                path.Replace('\\', '/').EndsWith("/SKATE3/pre/FounBSP/Levels/Foun/Foun.bsp", StringComparison.OrdinalIgnoreCase))
            : paths.FindSampleFile(Build, "SKATE3.WAD");
        if (source == "Install" && input is not null)
        {
            input = Path.GetDirectoryName(input);
        }
        Assert.SkipWhen(input is null, "The original Foundry input is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("nmt-foundry-render-");
        try
        {
            string[] level = loose ? [] : ["--level", "Foundry"];
            string[] arguments = [input!, .. level, "--no-level-objects", "-o", directory.FullName,
                "--camera-eye=-4846.329,-6.637,-1725.380", "--camera-yaw=-83.85", "--camera-pitch=-10.30",
                "--camera-fov=54.42", "--camera-size=256x192"];
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var parsed = MeshRenderCommand.Create(null, output).Parse(arguments);
            Assert.Empty(parsed.Errors);
            var status = await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, token);
            Assert.True(status == 0, output.ToString());
            var png = Assert.Single(directory.EnumerateFiles("*.png"));
            using var image = Image.Load<Rgba32>(png.FullName);
            Assert.Equal((256, 192), (image.Width, image.Height));
            var colored = 0;
            var discardedBits = 0;
            image.ProcessPixelRows(accessor =>
            {
                for (var row = 0; row < accessor.Height; row++)
                {
                    foreach (var pixel in accessor.GetRowSpan(row))
                    {
                        var rgb = pixel.R | pixel.G | pixel.B;
                        discardedBits |= rgb & 7;
                        if (rgb != 0)
                            colored++;
                    }
                }
            });
            Assert.Equal(0, discardedBits);
            Assert.True(colored > 10_000);
        }
        finally
        {
            foreach (var outputFile in directory.EnumerateFiles())
                outputFile.Delete();
            directory.Delete();
        }
    }
}
