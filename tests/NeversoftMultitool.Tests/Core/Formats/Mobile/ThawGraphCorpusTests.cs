using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawGraphCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void AllElevenImportedBundles_CloseOnlyProvenGraphsAndMatchEveryDecodedValue()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        using var golden = JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "ThawGraph.json")));
        var variants = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(item => item.GetProperty("status").GetString() == "imported" &&
                           item.GetProperty("title").GetProperty("id").GetString() == "thaw-j2me").ToArray();
        Assert.Equal(11, variants.Length);
        foreach (var variant in variants)
        {
            var first = Path.Combine(root, variant.GetProperty("outputPath").GetString()!, "Contents", "game.0");
            var joined = JamdatArchive.ReadData(first);
            var before = SHA256.HashData(joined);
            var profile = Assert.Single(golden.RootElement.EnumerateArray(), item =>
                item.GetProperty("joinedSha256").GetString() == Convert.ToHexStringLower(before));
            var complete = profile.GetProperty("complete").EnumerateArray()
                .ToDictionary(item => item.GetProperty("index").GetInt32());
            var entries = JamdatArchive.GetFileList(joined);
            Assert.Equal(profile.GetProperty("members").GetInt32(), entries.Count);
            var pngs = 0;
            var midi = 0;
            for (var index = 0; index < entries.Count; index++)
            {
                var entry = entries[index];
                var data = joined.AsSpan((int)entry.Offset, (int)entry.Size).ToArray();
                var graph = ThawGraphFile.Parse(data);
                Assert.Equal(complete.ContainsKey(index), graph.Complete);
                if (!graph.Complete)
                {
                    Assert.NotNull(graph.UnsupportedReason);
                    continue;
                }

                var expected = complete[index];
                Assert.Equal(expected.GetProperty("sourceSha256").GetString(),
                    Convert.ToHexStringLower(SHA256.HashData(data)));
                Assert.Equal(expected.GetProperty("decodedDigest").GetString(), Digest(graph));
                Assert.Equal(data.Length, graph.ParsedEndOffset);
                Assert.All(graph.Nodes, node => Assert.True(node.Parsed));
                pngs += graph.Nodes.Count(node => node.Png != null);
                midi += graph.Nodes.Count(node => node.PayloadKind == "SMF MIDI");
            }

            Assert.Equal(profile.GetProperty("completeGraphs").GetInt32(), complete.Count);
            Assert.Equal(32, pngs);
            Assert.Equal(4, midi);
            Assert.Equal(before, SHA256.HashData(joined));
        }
    }

    internal static string Digest(ThawGraphFile graph)
    {
        using var stream = new MemoryStream();
        Integer(graph.RawFlag);
        Integer(graph.DependencyMetadata.Count);
        foreach (var value in graph.DependencyMetadata)
        {
            Integer(value);
        }

        Integer(graph.DeclaredRoots);
        Integer(graph.DeclaredNodes);
        Integer(graph.DataOffset);
        foreach (var root in graph.Roots)
        {
            Integer(root ?? -1);
        }

        foreach (var node in graph.Nodes)
        {
            Integer(node.Index);
            Integer(node.Type);
            Integer(node.Offset);
            Integer(node.EndOffset!.Value);
            Integer(node.ScalarValue ?? 0);
            Integer(node.IntegerValues?.Length ?? -1);
            foreach (var value in node.IntegerValues ?? [])
            {
                Integer(value);
            }

            Integer(node.Bytes?.Length ?? -1);
            if (node.Bytes != null)
            {
                stream.Write(SHA256.HashData(node.Bytes));
            }

            Integer(node.Png != null ? 1 : 0);
            if (node.Png != null)
            {
                stream.Write(SHA256.HashData(node.Png));
                stream.Write(SHA256.HashData(node.Pixels!));
                Integer(node.Width);
                Integer(node.Height);
                Integer(node.PaletteNode!.Value);
                Integer(node.TemplateNode ?? -1);
                Integer((int?)node.RawRetainTemplate ?? -1);
            }

            Integer(node.NativeFields.Count);
            foreach (var field in node.NativeFields)
            {
                String(field.Name);
                Integer(field.Offset);
                String(field.Storage);
                Integer(field.Value.HasValue ? 1 : 0);
                if (field.Value.HasValue)
                {
                    Integer(field.Value.Value);
                }

                Integer(field.NodeIndex ?? -1);
            }
        }

        Integer(graph.References.Count);
        foreach (var reference in graph.References)
        {
            Integer(reference.Offset);
            Integer(reference.Tag);
            Integer(reference.NodeIndex ?? -1);
            String(reference.Scope);
        }

        return Convert.ToHexStringLower(SHA256.HashData(stream.ToArray()));

        void Integer(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            stream.Write(bytes);
        }

        void String(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            Integer(bytes.Length);
            stream.Write(bytes);
        }
    }
}