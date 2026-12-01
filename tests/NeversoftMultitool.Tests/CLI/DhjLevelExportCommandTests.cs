// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class DhjLevelExportCommandTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedJarReleasesItsSource(bool hasClassMarker)
    {
        var temporary = Directory.CreateTempSubdirectory("nmt-dhj-admission-");
        try
        {
            var input = Path.Combine(temporary.FullName, "candidate.jar");
            using (var archive = ZipFile.Open(input, ZipArchiveMode.Create))
            {
                using (var manifest = new StreamWriter(archive.CreateEntry("META-INF/MANIFEST.MF").Open()))
                {
                    manifest.Write("Manifest-Version: 1.0\r\n\r\n");
                }
                archive.CreateEntry("data/3d/cn_01.track");
                if (hasClassMarker)
                {
                    archive.CreateEntry("bi.class");
                }
            }

            var token = TestContext.Current.CancellationToken;
            if (hasClassMarker)
            {
                var error = Assert.Throws<InvalidDataException>(() => DhjLevelCatalog.TryOpen(input, token));
                Assert.Contains("Unsupported DHJ source revision", error.Message);
            }
            else
            {
                Assert.Null(DhjLevelCatalog.TryOpen(input, token));
            }

            using var reopened = File.Open(input, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.True(reopened.Length > 0);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListsAndExportsAuthoredCourseAndSeparateSky(bool packed)
    {
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds is null, "Game builds unavailable.");
        var install = Path.Combine(builds, "Tony Hawk's Downhill Jam (J2ME - Final; 1.0.2)");
        var contents = Path.Combine(install, "Contents");
        Assert.SkipWhen(!File.Exists(Path.Combine(contents, "data", "3d", "cn_01.track")), "Original DHJ handset data unavailable.");
        var temporary = Directory.CreateTempSubdirectory("nmt-dhj-level-");
        try
        {
            var input = install;
            if (packed)
            {
                input = Path.Combine(temporary.FullName, "downhill.jar");
                await ZipFile.CreateFromDirectoryAsync(contents, input, TestContext.Current.CancellationToken);
            }
            var outputDir = Path.Combine(temporary.FullName, "models");
            var listing = await Invoke(input);
            Assert.True(listing.Code == 0, listing.Error);
            var rows = listing.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(10, rows.Length);
            Assert.Contains("cn_01\tcn_01\tdata/3d/cn_01.track", rows);
            var refused = await Invoke(input, "nonexistent", "-o", outputDir);
            Assert.Equal(1, refused.Code);
            Assert.False(Directory.Exists(outputDir));
            var written = await Invoke(input, "cn_01", "--format", "glb", "-o", outputDir);
            Assert.True(written.Code == 0, written.Error);
            Assert.Equal(2, Directory.GetFiles(outputDir).Length);
            var course = ModelRoot.Load(Path.Combine(outputDir, "cn_01.glb"));
            Assert.Equal(100, course.LogicalMeshes.Count(mesh => mesh.Name?.StartsWith("placement_", StringComparison.Ordinal) == true));
            Assert.NotEmpty(course.LogicalImages);
            var sky = ModelRoot.Load(Path.Combine(outputDir, "cn_01_sky.glb"));
            Assert.NotEmpty(sky.LogicalMeshes);
            Assert.NotEmpty(sky.LogicalImages);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    private static async Task<(int Code, string Output, string Error)> Invoke(string input, params string[] args)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", input, .. args]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var result = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (result, output.ToString(), error.ToString());
    }
}
