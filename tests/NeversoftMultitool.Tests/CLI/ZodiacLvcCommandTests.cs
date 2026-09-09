using System.Text;
using System.Text.Json;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ZodiacLvcCommandTests
{
    [Fact]
    public void Execute_StandaloneLvcWritesDecodedBinaryAndManifestPreservingSource()
    {
        InTemporaryDirectory(root =>
        {
            var input = Path.Combine(root, "[sample].lvc");
            byte[] encoded = [0x70, 3, 0, 0, 3, 1, 2, 3];
            File.WriteAllBytes(input, encoded);
            var output = Path.Combine(root, "decoded");
            Assert.Equal(0, ZodiacLvcCommand.Execute(input, output, TestContext.Current.CancellationToken));
            Assert.Equal(encoded, File.ReadAllBytes(input));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(output, "[sample].bin")));
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "lvc-manifest.json")));
            var entry = Assert.Single(manifest.RootElement.GetProperty("entries").EnumerateArray());
            Assert.Equal("[sample].lvc", entry.GetProperty("sourceName").GetString());
            Assert.Equal(3, entry.GetProperty("decodedBytes").GetInt32());
        });
    }

    [Fact]
    public void Execute_ArchiveDecodesAllLvcMembersDirectly()
    {
        InTemporaryDirectory(root =>
        {
            var input = Path.Combine(root, "THSL.dat");
            var archive = BuildArchive(("first.lvc", [0x70, 1, 0, 0, 1, 0x41]),
                ("second.lvc", [0x70, 2, 0, 0, 0x80, 0, 2, 0x42]));
            File.WriteAllBytes(input, archive);
            var output = Path.Combine(root, "decoded");
            Assert.Equal(0, ZodiacLvcCommand.Execute(input, output, TestContext.Current.CancellationToken));
            Assert.Equal("A"u8.ToArray(), File.ReadAllBytes(Path.Combine(output, "first.bin")));
            Assert.Equal("BB"u8.ToArray(), File.ReadAllBytes(Path.Combine(output, "second.bin")));
            Assert.Equal(archive, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void Execute_InvalidLaterLvcCreatesNoOutputs()
    {
        InTemporaryDirectory(root =>
        {
            var input = Path.Combine(root, "THSL.dat");
            File.WriteAllBytes(input, BuildArchive(("first.lvc", [0x70, 1, 0, 0, 1, 0x41]),
                ("second.lvc", [0x70, 2, 0, 0, 0x80])));
            var output = Path.Combine(root, "decoded");
            Assert.Equal(1, ZodiacLvcCommand.Execute(input, output, TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void Execute_OutputAliasCannotOverwriteSource()
    {
        InTemporaryDirectory(root =>
        {
            var input = Path.Combine(root, "source.bin");
            byte[] encoded = [0x70, 1, 0, 0, 1, 0x41];
            File.WriteAllBytes(input, encoded);
            Assert.Equal(1, ZodiacLvcCommand.Execute(input, root, TestContext.Current.CancellationToken));
            Assert.Equal(encoded, File.ReadAllBytes(input));
            Assert.False(File.Exists(Path.Combine(root, "lvc-manifest.json")));
        });
    }

    [Fact]
    public void Execute_PreCancelledStopsBeforeReadingOrWriting()
    {
        InTemporaryDirectory(root =>
        {
            var output = Path.Combine(root, "decoded");
            Assert.Throws<OperationCanceledException>(() => ZodiacLvcCommand.Execute(
                Path.Combine(root, "missing.lvc"), output, new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
        });
    }

    private static byte[] BuildArchive(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write((uint)entries.Length);
        var offset = 4 + entries.Length * 76;
        foreach (var entry in entries)
        {
            var name = Encoding.ASCII.GetBytes("\\PALM\\PROGRAMS\\TonyHawk-THSL\\" + entry.Name);
            writer.Write(name);
            writer.Write(new byte[64 - name.Length]);
            writer.Write(0u);
            writer.Write((uint)offset);
            writer.Write((uint)entry.Data.Length);
            offset += entry.Data.Length;
        }

        foreach (var entry in entries)
        {
            writer.Write(entry.Data);
        }

        return stream.ToArray();
    }

    private static void InTemporaryDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "nmt-zodiac-lvc-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}