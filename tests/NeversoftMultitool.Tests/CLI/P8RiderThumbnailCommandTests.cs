using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8RiderThumbnailCommandTests(TestPaths paths)
{
    private const string RetailPackage = "02d89f19a3f890f851ab06b1fe42b8be770e15b2dfe13305d8b767a2c730f4b6";

    [CorpusFact]
    public async Task OriginalRiderThumbnailUsesTheSamePoseFromJarInstallAndZip()
    {
        var original = ReadOriginalPath();
        var token = TestContext.Current.CancellationToken;
        var file = P8PoseAssemblyFile.Read(original, token);
        var plan = P8PoseAssemblyRenderer.Plan(file, new P8PoseRenderRequest(3, Phase: 0), token);
        var rgba = P8PoseAssemblyRenderer.Render(plan, token);
        Assert.Contains(Enumerable.Range(0, rgba.Length / 4), index => rgba[index * 4 + 3] != 0);
        var expected = PngExporter.Encode(ImageThumbnailFitter.Fit(
            new DecodedImage(plan.View.Width, plan.View.Height, rgba), 64, token), token);

        var scratch = Directory.CreateTempSubdirectory("nmt-p8-thumbnails-");
        try
        {
            var install = Directory.CreateDirectory(Path.Combine(scratch.FullName, "install")).FullName;
            var jar = Path.Combine(install, "game.jar");
            File.Copy(original, jar);
            var zip = Path.Combine(scratch.FullName, "game.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                archive.CreateEntryFromFile(jar, "apps/game.jar");
            }

            foreach (var (input, name) in new[] { (jar, "direct"), (install, "folder"), (zip, "nested") })
            {
                var destination = Path.Combine(scratch.FullName, name);
                var (code, error) = await RunAsync(input, destination, token);
                Assert.True(code == 0, error);
                var png = Assert.Single(Directory.GetFiles(destination));
                Assert.Equal("rider.png", Path.GetFileName(png));
                Assert.Equal(expected, File.ReadAllBytes(png));
            }

            var protectedDestination = Directory.CreateDirectory(Path.Combine(scratch.FullName, "protected")).FullName;
            var protectedOutput = Path.Combine(protectedDestination, "rider.png");
            File.Copy(zip, protectedOutput);
            var rejection = await RunAsync(zip, protectedDestination, token);
            Assert.Equal(1, rejection.Code);
            Assert.Equal(File.ReadAllBytes(zip), File.ReadAllBytes(protectedOutput));

            File.Copy(jar, Path.Combine(install, "other.jar"));
            var ambiguous = Path.Combine(scratch.FullName, "ambiguous");
            rejection = await RunAsync(install, ambiguous, token);
            Assert.Equal(1, rejection.Code);
            Assert.False(Directory.Exists(ambiguous));
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public async Task ExtractedRiderPreservesClipReferencesAndProtectsItsBundlesOnExport()
    {
        var original = ReadOriginalPath();
        var token = TestContext.Current.CancellationToken;
        var originalPose = P8PoseAssemblyFile.Read(original, token);
        var scratch = Directory.CreateTempSubdirectory("nmt-p8-rider-pose-");
        try
        {
            var contents = Directory.CreateDirectory(Path.Combine(scratch.FullName, "Contents")).FullName;
            using (var archive = ZipFile.OpenRead(original))
            {
                foreach (var entry in archive.Entries.Where(entry => entry.FullName == "a.class" ||
                             entry.Name.StartsWith("res", StringComparison.Ordinal) && entry.Name.EndsWith(".raw", StringComparison.Ordinal)))
                {
                    entry.ExtractToFile(Path.Combine(contents, entry.Name));
                }
            }

            var canvas = Path.Combine(contents, "a.class");
            var source = new FileSystemAssetSource(canvas);
            Assert.True(P8RiderPoseSource.IsOriginal(source, token));
            IJ2meRiderPoseSource rider = P8RiderPoseSource.Open(source, token);
            Assert.Equal(originalPose.Poses.ClipReferences.Select(reference => reference.Id), rider.ClipIds);
            Assert.Equal(3, rider.DefaultClipId);
            Assert.Equal(0, rider.DefaultPhase);
            Assert.True(rider.SupportsPhase(28, 32767));
            Assert.False(rider.SupportsPhase(28, 65535));
            Assert.Contains(rider.GetKeys(28), key => key.Phase == 65535);

            var expected = P8PoseAssemblyRenderer.Plan(originalPose, new P8PoseRenderRequest(28, 32767, Mirror: true), token);
            var actual = rider.Render(28, 32767, true, token);
            Assert.Equal((expected.View.Width, expected.View.Height), (actual.Width, actual.Height));
            Assert.Equal(P8PoseAssemblyRenderer.Render(expected, token), actual.Pixels.ToArray());

            var thumbnail = PngExporter.Encode(ImageThumbnailFitter.Fit(rider.RenderDefault(token), 64, token), token);
            var destination = Path.Combine(scratch.FullName, "thumbnail");
            foreach (var input in new[] { scratch.FullName, contents, canvas })
            {
                var (code, error) = await RunAsync(input, destination, token);
                Assert.True(code == 0, error);
                Assert.Equal(thumbnail, File.ReadAllBytes(Path.Combine(destination, "rider.png")));
            }

            var bundle = Path.Combine(contents, "res.raw");
            var protectedOutput = Path.Combine(destination, "rider.png");
            File.Copy(bundle, protectedOutput, overwrite: true);
            var rejection = await RunAsync(scratch.FullName, destination, token);
            Assert.Equal(1, rejection.Code);
            Assert.Equal(File.ReadAllBytes(bundle), File.ReadAllBytes(protectedOutput));
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private string ReadOriginalPath()
    {
        var original = MobileCorpus.Package(paths.SampleBuildsDir, RetailPackage);
        Assert.SkipUnless(File.Exists(original), "The original Project 8 J2ME build is unavailable.");
        return original;
    }

    private static async Task<(int Code, string Error)> RunAsync(string input, string destination,
        CancellationToken token)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var command = ActorThumbnailsCommand.Create().Parse([input, "-o", destination, "--size", "64"]);
        Assert.Empty(command.Errors);
        var result = await command.InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, token);
        return (result, error.ToString());
    }
}
