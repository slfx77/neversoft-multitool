using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawGraphBundleCorpusTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void BothAuditedProfiles_AllNativeSelectorsCloseEveryMemberAndBinding(int language)
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        using var golden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir!, "ThawGraphResolved.json")));
        var seen = new HashSet<string>();
        var examined = 0;
        foreach (var variant in catalog.RootElement.GetProperty("variants").EnumerateArray()
                     .Where(item =>
                         item.GetProperty("status").GetString() == "imported" &&
                         item.GetProperty("title").GetProperty("id").GetString() == "thaw-j2me"))
        {
            var directory = Path.Combine(root, variant.GetProperty("outputPath").GetString()!, "Contents");
            var loader = File.ReadAllBytes(Path.Combine(directory, "i.class"));
            var loaderSha = Hash(loader);
            if (!seen.Add(loaderSha) && language != 7)
            {
                continue;
            }

            var joined = JamdatArchive.ReadData(Path.Combine(directory, "game.0"));
            var before = Hash(joined);
            var bundle = ThawGraphBundleFile.Parse(joined, loader, language);
            var profile = Assert.Single(golden.RootElement.EnumerateArray()
, item => item.GetProperty("loaderSha256").GetString() == loaderSha);
            var selected = Assert.Single(profile.GetProperty("languages").EnumerateArray()
, item => item.GetProperty("code").GetInt32() == language);
            Assert.Equal(profile.GetProperty("joinedSha256").GetString(), before);
            Assert.Equal(loaderSha, bundle.LoaderSha256);
            Assert.Equal(language, bundle.LanguageCode);
            Assert.Equal(profile.GetProperty("profile").GetString(), bundle.Profile);
            Assert.Equal(
                selected.GetProperty("resourceKeys").EnumerateArray().Select(item =>
                    item.ValueKind == JsonValueKind.Null ? (int?)null : item.GetInt32()), bundle.ResourceKeys);
            Assert.Equal(profile.GetProperty("memberCount").GetInt32(), bundle.Graphs.Count);
            Assert.Equal(profile.GetProperty("images").GetInt32(),
                bundle.Graphs.Sum(graph => graph.Nodes.Count(node => node.Png != null)));
            var entries = JamdatArchive.GetFileList(joined);
            foreach (var expected in selected.GetProperty("members").EnumerateArray())
            {
                var index = expected.GetProperty("index").GetInt32();
                var graph = bundle.Graphs[index];
                Assert.True(graph.Complete);
                Assert.Null(graph.UnsupportedReason);
                Assert.Equal(graph.Roots.Count, graph.RootMemberIndices.Count);
                Assert.Equal(graph.DependencyMetadata.Count, graph.ExternalTables.Count);
                Assert.Equal(expected.GetProperty("decodedDigest").GetString(), Digest(graph, index));
                var entry = entries[index];
                Assert.Equal(expected.GetProperty("sourceSha256").GetString(),
                    Hash(joined.AsSpan((int)entry.Offset, (int)entry.Size).ToArray()));
            }

            Assert.Equal(before, Hash(joined));
            Assert.Equal(loaderSha, Hash(loader));
            examined++;
        }

        Assert.Equal(language == 7 ? 11 : 2, examined);
    }

    [CorpusFact]
    public void LoaderClassFromOtherProfile_DoesNotRebindItsDifferentTables()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var representatives = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(item => item.GetProperty("status").GetString() == "imported" &&
                           item.GetProperty("title").GetProperty("id").GetString() == "thaw-j2me")
            .Select(item => Path.Combine(root, item.GetProperty("outputPath").GetString()!, "Contents"))
            .GroupBy(directory => Hash(File.ReadAllBytes(Path.Combine(directory, "i.class"))))
            .Select(group => group.First()).ToArray();
        Assert.Equal(2, representatives.Length);
        for (var index = 0; index < 2; index++)
        {
            var joined = JamdatArchive.ReadData(Path.Combine(representatives[index], "game.0"));
            var wrongLoader = File.ReadAllBytes(Path.Combine(representatives[1 - index], "i.class"));
            Assert.Throws<InvalidDataException>(() => ThawGraphBundleFile.Parse(joined, wrongLoader));
        }
    }

    internal static string Digest(ThawGraphFile graph, int member)
    {
        using var stream = new MemoryStream();
        stream.Write(Convert.FromHexString(ThawGraphCorpusTests.Digest(graph)));
        for (var index = 0; index < graph.Roots.Count; index++)
        {
            Integer(graph.Roots[index].HasValue ? graph.RootMemberIndices[index] ?? member : -1);
            Integer(graph.Roots[index] ?? -1);
        }

        foreach (var node in graph.Nodes)
        {
            Integer(node.PaletteNode.HasValue ? node.PaletteMemberIndex ?? member : -1);
            Integer(node.TemplateNode.HasValue ? node.TemplateMemberIndex ?? member : -1);
            foreach (var field in node.NativeFields)
            {
                Integer(field.NodeIndex.HasValue ? field.MemberIndex ?? member : -1);
            }
        }

        foreach (var reference in graph.References)
        {
            Integer(reference.MemberIndex ?? (reference.NodeIndex.HasValue ? member : -1));
        }

        Integer(graph.ExternalTables.Count);
        foreach (var table in graph.ExternalTables)
        {
            Integer(table.MemberIndex);
            Integer(table.FlatRootStart);
            Integer(table.Roots.Count);
            foreach (var binding in table.Roots)
            {
                Integer(binding?.MemberIndex ?? -1);
                Integer(binding?.NodeIndex ?? -1);
            }
        }

        return Hash(stream.ToArray());

        void Integer(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
            stream.Write(bytes);
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}