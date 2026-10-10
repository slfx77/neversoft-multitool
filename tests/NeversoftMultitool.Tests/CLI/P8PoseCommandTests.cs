using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8PoseCommandTests(TestPaths paths)
{
    [Fact]
    public void OriginalJarExportsTypedJsonAndExactResourcesAndSupportsRepeatOutput()
    {
        WithJar((input, output, resources, _) =>
        {
            var source = File.ReadAllBytes(input);
            Assert.Equal(0, P8PoseCommand.Execute(input, output));
            var manifestPath = Path.Combine(output, "poses.json");
            using var json = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            var data = json.RootElement.GetProperty("data");
            Assert.Equal(2, data.GetProperty("poses").GetArrayLength());
            Assert.Equal(5, data.GetProperty("levels").GetArrayLength());
            Assert.True(data.GetProperty("clips")[0].GetProperty("nonmonotonicPhases").GetBoolean());
            Assert.Equal(64, json.RootElement.GetProperty("profile").GetProperty("classSha256").GetString()!.Length);
            Assert.Equal(11, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            foreach (var resource in P8PoseFile.Read(input).Data.Resources)
            {
                Assert.Equal(resources[resource.Id], File.ReadAllBytes(Path.Combine(output, resource.FileName)));
            }

            Assert.Equal(0, P8PoseCommand.Execute(input, output));
            Assert.Equal(source, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void AFinalManifestAliasFailsBeforeAnyResourceWrite()
    {
        WithJar((input, output, _, _) =>
        {
            Assert.Equal(0, P8PoseCommand.Execute(input, output + "-control"));
            Directory.CreateDirectory(output);
            var destination = Path.Combine(output, "poses.json");
            // The existing shared helper conservatively rejects equal source bytes.
            File.Copy(input, destination);
            var source = File.ReadAllBytes(input);
            Assert.Equal(1, P8PoseCommand.Execute(input, output));
            Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(source, File.ReadAllBytes(input));
            Assert.Equal(source, File.ReadAllBytes(destination));
        });
    }

    [Fact]
    public void AFinalManifestMatchingAnAdjacentOriginalFailsBeforeAnyResourceWrite()
    {
        WithJar((input, output, _, _) =>
        {
            var adjacent = Path.Combine(Path.GetDirectoryName(input)!, "original-data.bin");
            byte[] adjacentBytes = [0x13, 0x37, 0, 0xff, 0x81];
            File.WriteAllBytes(adjacent, adjacentBytes);
            Assert.Equal(0, P8PoseCommand.Execute(input, output + "-control"));
            var originalJar = File.ReadAllBytes(input);
            Directory.CreateDirectory(output);
            var destination = Path.Combine(output, "poses.json");
            File.Copy(adjacent, destination);

            Assert.Equal(1, P8PoseCommand.Execute(input, output));
            Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(adjacentBytes, File.ReadAllBytes(destination));
            Assert.Equal(adjacentBytes, File.ReadAllBytes(adjacent));
            Assert.Equal(originalJar, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void MalformedSourceUnknownRevisionAndCancellationDoNotCreateOutput()
    {
        WithJar((input, output, resources, canvas) =>
        {
            Assert.Equal(0, P8PoseCommand.Execute(input, output + "-control"));
            resources[55] = resources[55][..^1];
            var malformed = Path.Combine(Path.GetDirectoryName(input)!, "malformed.jar");
            P8SceneFileTests.WriteJar(malformed, resources, canvasBytes: canvas);
            Assert.Throws<InvalidDataException>(() => P8PoseFile.Read(malformed, TestContext.Current.CancellationToken));
            Assert.Equal(1, P8PoseCommand.Execute(malformed, output));
            Assert.False(Directory.Exists(output));
            var unknown = Path.Combine(Path.GetDirectoryName(input)!, "unknown.jar");
            P8SceneFileTests.WriteJar(unknown, P8PoseFileTests.Fixture());
            var error = Assert.Throws<InvalidDataException>(() => P8PoseFile.Read(unknown, TestContext.Current.CancellationToken));
            Assert.Contains("source profile", error.Message);
            Assert.Equal(1, P8PoseCommand.Execute(unknown, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(1, P8PoseCommand.Execute(input, output, new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
        });
    }

    private void WithJar(Action<string, string, Dictionary<int, byte[]>, byte[]> action)
    {
        var reference = MobileCorpus.Package(paths.SampleBuildsDir, "04668905f46a41212fba074ed081d9d1dd28cab71873ca7046ed155d13095e6a",
            Path.Combine("Tony Hawk's Project 8 (J2ME - Variants)", "Variants", "04668905f46a41212fba074ed081d9d1dd28cab71873ca7046ed155d13095e6a"));
        Assert.SkipWhen(!File.Exists(reference), "Mobile corpus unavailable.");
        using var jar = ZipFile.OpenRead(reference);
        using var stream = jar.GetEntry("a.class")!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var canvas = buffer.ToArray();
        var directory = Path.Combine(Path.GetTempPath(), "p8-pose-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "original.jar");
            var resources = P8PoseFileTests.Fixture();
            P8SceneFileTests.WriteJar(input, resources, canvasBytes: canvas);
            Assert.Equal(2, P8PoseFile.Read(input).Data.Poses.Count);
            action(input, Path.Combine(directory, "output"), resources, canvas);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}