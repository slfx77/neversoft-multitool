using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugGameMidletSceneCorpusTests(TestPaths paths)
{
    private static readonly int[] ExpectedDefinitionCounts = [37, 43, 38, 37, 40, 30, 19];
    private static readonly int[] ExpectedInstanceCounts = [70, 80, 106, 78, 87, 72, 94];
    private static readonly int[] ExpectedAdjacencyLengths = [1292, 1425, 2466, 1159, 1573, 1441, 735];
    private static readonly int[] ExpectedSceneTotals = [244, 39, 26, 220, 587];

    // Generated independently of struct decoding and the static Java
    // loader/draw source by tools/research/mobile-jamdat/inspect_gamemidlet_scene.py.
    private static readonly string[] TypedHashes =
    [
        "03e20abbe520096015bed9bb214fc83c8b37d9d59ecfbc3083dbfa1d702e35c8",
        "7ed5cc81d4e0a28183606fadd9f6bd387273bd0c01cc46364829ec4b8628eb03",
        "cf4d16b003509e7775d666363d991520014a22e5dd92957846b1fabe5e34805d",
        "a433dab73322b5579b3295527034f0bd328a2de3096a3d26be2807b0d62df3d4",
        "af41aaf6bf9e66d116a378ae85071c6f8fca073ed4efcca64f75f49c444b08d2",
        "10cfbb4f2f76f57f09fc0bf2713af6b4d30a2ecbfa85547a0bab995aff40e84a",
        "cd547748c6e2b89c830c402408e51a698497cf5485a683a7b94275d19b56d9e0"
    ];

    [CorpusFact]
    public void BothReleases_AllSceneFieldsPlacementsBackgroundsAndAdjacencyMatchIndependentReference()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported GameMIDlet corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var directories = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(item => item.GetProperty("status").GetString() == "imported" &&
                           item.GetProperty("title").GetProperty("platform").GetString() == "J2ME")
            .SelectMany(item => Directory.GetFiles(Path.Combine(root, item.GetProperty("outputPath").GetString()!),
                "s.box", SearchOption.AllDirectories))
            .Select(path => Path.GetDirectoryName(path)!).ToArray();
        Assert.Equal(2, directories.Length);
        foreach (var directory in directories)
        {
            var total = new int[5];
            for (var level = 0; level < 7; level++)
            {
                var file = ThugGameMidletSceneFile.Parse(File.ReadAllBytes(Path.Combine(directory, $"l{level}.bin")));
                Assert.Equal(TypedHashes[level], Fingerprint(file));
                Assert.Equal(ExpectedDefinitionCounts[level], file.Definitions.Count);
                Assert.Equal(ExpectedInstanceCounts[level], file.Instances.Count);
                Assert.Equal(ExpectedAdjacencyLengths[level], file.AdjacencyBytes.Length);
                Assert.Equal(file.ResourceFile.MetadataLength, file.MetadataEnd);
                Assert.Equal(file.Instances.Count, file.Adjacency.Count);
                Assert.Equal(file.AdjacencyBytes,
                    file.ResourceFile.Metadata.AsSpan(file.AdjacencyDataOffset).ToArray());
                Assert.All(file.Instances,
                    instance => Assert.NotNull(file.ResourceFile
                        .Resources[file.Definitions[instance.DefinitionIndex].ImageIndex].Pixels));
                Assert.All(file.Segments.Where(item => !item.IsGap), segment =>
                    Assert.NotNull(file.ResourceFile
                        .Resources[file.BackgroundDefinitions[segment.DefinitionIndex].ImageIndex].Pixels));
                var indexed = file.Adjacency.SelectMany(item => item.InstanceIds).ToHashSet();
                foreach (var instance in file.Instances.Where(item => !indexed.Contains(item.Index)))
                {
                    var flags = file.Definitions[instance.DefinitionIndex].Flags;
                    Assert.True((flags & 1) != 0 || (flags & 0x400000) != 0);
                }

                total[0] += file.Definitions.Count;
                total[1] += file.BackgroundDefinitions.Count;
                total[2] += file.Layers.Count;
                total[3] += file.Segments.Count;
                total[4] += file.Instances.Count;
            }

            Assert.Equal(ExpectedSceneTotals, total);
        }
    }

    private static string Fingerprint(ThugGameMidletSceneFile file)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Add(file.DefinitionMarker, file.DefinitionTableOffset, file.Definitions.Count);
        foreach (var item in file.Definitions)
        {
            Add(item.Index, item.MetadataOffset, item.ImageIndex, item.SourceX, item.SourceY, item.ClipWidth,
                item.ClipHeight,
                item.ExtentX, item.ExtentY, item.ExtentDepth, item.Flags);
        }

        Add(file.BackgroundMarker, file.BackgroundDefinitionTableOffset, file.BackgroundDefinitions.Count);
        foreach (var item in file.BackgroundDefinitions)
        {
            Add(item.Index, item.MetadataOffset, item.ImageIndex, item.Flags, item.VerticalOrigin, item.DepthExtent,
                item.AuthoredE, item.AuthoredF, item.SourceX, item.SourceY, item.TileWidth, item.TileHeight);
        }

        Add(file.LayerTableOffset, file.Layers.Count);
        foreach (var item in file.Layers)
        {
            Add(item.Index, item.MetadataOffset, item.InitialSegmentIndex, item.ParallaxShift);
        }

        Add(file.SegmentTableOffset, file.Segments.Count);
        foreach (var item in file.Segments)
        {
            Add(item.Index, item.MetadataOffset, item.Layer, item.DefinitionIndex, item.RepeatOrGapLength,
                item.Elevation,
                item.Depth, item.CumulativeStartX, item.CumulativeEndXExclusive);
        }

        Add(file.InstanceTableOffset, file.Instances.Count);
        foreach (var item in file.Instances)
        {
            Add(item.Index, item.MetadataOffset, item.DefinitionIndex, item.X, item.Elevation, item.Depth,
                item.StateBits,
                item.Layer, item.ExtentX, item.ExtentY, item.ExtentDepth, item.AuthoredJ, item.AuthoredK);
        }

        Add(file.AdjacencyHeaderOffset, file.AdjacencyBytes.Length, file.AdjacencyOffsets.Count);
        foreach (var offset in file.AdjacencyOffsets)
        {
            Add(offset);
        }

        foreach (var item in file.Adjacency)
        {
            Add(item.Index, item.Offset, item.EndOffset, item.InstanceIds.Count);
            foreach (var id in item.InstanceIds)
            {
                Add(id);
            }
        }

        Add(file.MetadataEnd);
        return Convert.ToHexStringLower(hash.GetHashAndReset());

        void Add(params int[] values)
        {
            Span<byte> bytes = stackalloc byte[4];
            foreach (var value in values)
            {
                BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
                hash.AppendData(bytes);
            }
        }
    }
}