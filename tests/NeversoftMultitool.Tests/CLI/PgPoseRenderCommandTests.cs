using NeversoftMultitool.Tests.Helpers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class PgPoseRenderCommandTests(TestPaths paths)
{
    private static readonly bool[] RemovalCases = [false, true];

    [CorpusFact]
    public void OriginalExportsVersionedPoseAndProvenanceAndAllowsRepeatOutput()
    {
        WithOriginal((input, output) =>
        {
            var bytes = File.ReadAllBytes(input);
            var state = new PgPoseState(0, 32768, true, -300, 400, 50, -100);
            Assert.Equal(0, PgPoseRenderCommand.Execute(input, output, state, true));
            using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "pose.json")));
            var root = document.RootElement;
            var render = root.GetProperty("render");
            Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)),
                root.GetProperty("sourceSha256").GetString());
            Assert.Equal(9, root.GetProperty("resources").GetArrayLength());
            Assert.Equal(25, root.GetProperty("joints").GetArrayLength());
            Assert.Equal(18, render.GetProperty("components").GetArrayLength());
            Assert.Equal(23, render.GetProperty("pose").GetProperty("decisions").GetArrayLength());
            Assert.Equal("MidpRegions", render.GetProperty("profile").GetProperty("mode").GetString());
            Assert.True(render.GetProperty("profile").GetProperty("sourceMethods").GetArrayLength() >= 3);
            Assert.Equal(-300, render.GetProperty("state").GetProperty("x").GetInt32());
            Assert.Equal(400, render.GetProperty("state").GetProperty("y").GetInt32());
            Assert.Equal(["pose.json", "pose.png"],
                Directory.GetFiles(output).Select(Path.GetFileName).Order());
            Assert.True(File.ReadAllBytes(Path.Combine(output, "pose.png")).AsSpan(0, 8)
                .SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
            Assert.Equal(0, PgPoseRenderCommand.Execute(input, output, state, true));
            Assert.Equal(bytes, File.ReadAllBytes(input));
        });
    }

    [CorpusFact]
    public void LastManifestCollisionPreservesExistingImageAndAdjacentOriginal()
    {
        WithOriginal((input, output) =>
        {
            var source = File.ReadAllBytes(input);
            var adjacent = Path.Combine(Path.GetDirectoryName(input)!, "original-data.bin");
            byte[] reserved = [13, 37, 4, 2, 0, 255, 128];
            File.WriteAllBytes(adjacent, reserved);
            Assert.Equal(0, PgPoseRenderCommand.Execute(input, output + "-control", new PgPoseState(0)));
            Directory.CreateDirectory(output);
            var manifest = Path.Combine(output, "pose.json");
            File.Copy(adjacent, manifest);
            var png = Path.Combine(output, "pose.png");
            byte[] prior = [9, 8, 7, 6, 5];
            File.WriteAllBytes(png, prior);
            Assert.Equal(1, PgPoseRenderCommand.Execute(input, output, new PgPoseState(0)));
            Assert.Equal(reserved, File.ReadAllBytes(manifest));
            Assert.Equal(reserved, File.ReadAllBytes(adjacent));
            Assert.Equal(prior, File.ReadAllBytes(png));
            Assert.Equal(source, File.ReadAllBytes(input));
            Assert.Equal(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
        });
    }

    [CorpusFact]
    public void UndefinedPhaseStateCancellationAndChangedClassFailBeforeOutputAtIntendedGates()
    {
        WithOriginal((input, output) =>
        {
            var file = PgBodyFile.Read(input);
            Assert.Equal(0, PgPoseRenderCommand.Execute(input, output + "-control", new PgPoseState(0)));
            Assert.Contains("zero denominator",
                Assert.Throws<InvalidDataException>(() => PgPoseRenderer.Plan(file, new PgPoseState(24, 65535)))
                    .Message);
            Assert.Equal(1, PgPoseRenderCommand.Execute(input, output, new PgPoseState(24, 65535)));
            Assert.False(Directory.Exists(output));
            Assert.Contains("one million",
                Assert.Throws<InvalidDataException>(() => PgPoseRenderer.Plan(file, new PgPoseState(0, X: -1_000_001)))
                    .Message);
            Assert.Equal(1, PgPoseRenderCommand.Execute(input, output, new PgPoseState(0, X: -1_000_001)));
            Assert.False(Directory.Exists(output));
            Assert.Equal(1,
                PgPoseRenderCommand.Execute(input, output, new PgPoseState(0), token: new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
            foreach (var remove in RemovalCases)
            {
                var changed = Path.Combine(Path.GetDirectoryName(input)!, remove ? "missing.jar" : "changed.jar");
                using (var source = ZipFile.OpenRead(input))
                using (var target = ZipFile.Open(changed, ZipArchiveMode.Create))
                {
                    foreach (var entry in source.Entries)
                    {
                        if (remove && entry.FullName == "p.class")
                        {
                            continue;
                        }

                        using var original = entry.Open();
                        using var buffer = new MemoryStream();
                        original.CopyTo(buffer);
                        var bytes = buffer.ToArray();
                        if (!remove && entry.FullName == "p.class")
                        {
                            bytes[^1] ^= 1;
                        }

                        using var stream = target.CreateEntry(entry.FullName).Open();
                        stream.Write(bytes);
                    }
                }

                Assert.Contains("class profile",
                    Assert.Throws<InvalidDataException>(() => PgBodyFile.Read(changed)).Message);
                Assert.Equal(1, PgPoseRenderCommand.Execute(changed, output, new PgPoseState(0)));
                Assert.False(Directory.Exists(output));
            }
        });
    }

    private void WithOriginal([JetBrains.Annotations.InstantHandle] Action<string, string> action)
    {
        var original = MobileCorpus.Package(paths.SampleBuildsDir, "06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e",
            Path.Combine("Tony Hawk's Proving Ground (J2ME - Variants)", "Variants", "06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e"));
        Assert.SkipUnless(File.Exists(original), "PG original class corpus required.");
        var directory = Path.Combine(Path.GetTempPath(), "pg-pose-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "original.jar");
            File.Copy(original, input);
            action(input, Path.Combine(directory, "output"));
        }
        finally
        {
            TestDirectoryCleanup.Delete(directory, Path.GetTempPath(), "pg-pose-command-");
        }
    }
}