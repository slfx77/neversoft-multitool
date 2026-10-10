using System.IO.Compression;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgAnimationFileTests(TestPaths paths)
{
    private const string Package = "06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e";

    [CorpusTheory]
    [InlineData("unknown-class")]
    [InlineData("missing-graph")]
    [InlineData("missing-scene")]
    public void SourceBindingRejectsUnknownCallersAndBrokenGraphDependencies(string kind)
    {
        var source = MobileCorpus.Package(paths.SampleBuildsDir, Package,
            Path.Combine("Tony Hawk's Proving Ground (J2ME - Variants)", "Variants", Package));
        Assert.SkipWhen(!File.Exists(source), "Imported PG corpus unavailable.");
        Assert.Equal(Package, Hash(File.ReadAllBytes(source)));
        var original = PgAnimationFile.Read(source, TestContext.Current.CancellationToken);
        using var scratch = new Scratch();
        using (var input = ZipFile.OpenRead(source))
        using (var output = ZipFile.Open(scratch.Input, ZipArchiveMode.Create))
        {
            foreach (var entry in input.Entries)
            {
                if (kind == "missing-graph" && entry.FullName == original.Resource.Archive)
                {
                    continue;
                }

                using var entryStream = entry.Open();
                using var buffer = new MemoryStream();
                entryStream.CopyTo(buffer);
                var bytes = buffer.ToArray();
                if (kind == "unknown-class" && entry.FullName == original.Profile.Loader.ClassEntry)
                {
                    bytes[^1] ^= 1;
                }

                if (kind == "missing-scene" && entry.FullName == original.Resource.Archive)
                {
                    bytes[checked((int)original.Resource.ArchiveOffset!.Value) + original.Graph.Areas[0].Offset + 3] =
                        255;
                }

                using var saved = output.CreateEntry(entry.FullName).Open();
                saved.Write(bytes);
            }
        }

        var error = Assert.Throws<InvalidDataException>(() =>
            PgAnimationFile.Read(scratch.Input, TestContext.Current.CancellationToken));
        Assert.Contains(kind switch { "unknown-class" => "class profile", "missing-graph" => "missing", _ => "scene" },
            error.Message);
        Assert.Equal(Package, Hash(File.ReadAllBytes(source)));
    }

    [Fact]
    public void OriginalByteBudgetAndCancellationAreCheckedBeforeBodyParsing()
    {
        using var scratch = new Scratch();
        using (var stream = File.Create(scratch.Input))
        {
            stream.SetLength(16 * 1024 * 1024 + 1);
        }

        var error = Assert.Throws<InvalidDataException>(() => PgAnimationFile.Read(scratch.Input, TestContext.Current.CancellationToken));
        Assert.Contains("byte budget", error.Message);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => PgAnimationFile.Read(scratch.Input, cancellation.Token));
        Assert.Equal(16 * 1024 * 1024 + 1, new FileInfo(scratch.Input).Length);
    }

    private static string Hash(byte[] raw)
    {
        return Convert.ToHexStringLower(SHA256.HashData(raw));
    }

    private sealed class Scratch : IDisposable
    {
        private readonly string _name = "nmt-pg-animation-reader-" + Guid.NewGuid().ToString("N");
        private readonly string _parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        private readonly string _root;

        public Scratch()
        {
            _root = Path.Combine(_parent, _name);
            Directory.CreateDirectory(_root);
            Input = Path.Combine(_root, "original.jar");
        }

        public string Input { get; }

        public void Dispose()
        {
            DeleteOwnedDirectory();
        }

        private void DeleteOwnedDirectory()
        {
            var full = Path.GetFullPath(_root);
            if (Path.GetDirectoryName(full) != _parent || Path.GetFileName(full) != _name)
            {
                throw new InvalidOperationException("Scratch escaped its verified parent.");
            }

            Directory.Delete(full, true);
        }
    }
}