using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugGameMidletSceneFileTests
{
    [Fact]
    public void Parse_PreservesSignedAuthoredFieldsReferencesAndAdjacencyOrder()
    {
        var fixture = GameMidletSceneFixture.Create();
        var file = ThugGameMidletSceneFile.Parse(fixture.Resource);
        Assert.Equal((byte)2, file.DefinitionMarker);
        Assert.Equal((byte)1, file.BackgroundMarker);
        Assert.Equal(file.ResourceFile.MetadataLength, file.MetadataEnd);
        Assert.Equal(new ThugGameMidletObjectDefinition(1, fixture.Offsets["definitions"] + 22,
            1, -2, 3, 40, 5, 6, 7, 8, int.MinValue), file.Definitions[1]);
        Assert.Null(file.ResourceFile.Resources[file.Definitions[0].ImageIndex].Pixels);
        Assert.Equal(new ThugGameMidletBackgroundDefinition(0, fixture.Offsets["backgrounds"] + 2,
            1, -124, -30, 12, -5, -6, 2, 3, 7, 9), file.BackgroundDefinitions[0]);
        Assert.Equal(new ThugGameMidletObjectInstance(0, fixture.Offsets["instances"] + 2,
            1, 120, -12, 21, short.MinValue, 1, 30, 40, 50, -7, -8), file.Instances[0]);
        Assert.Equal(new ThugGameMidletBackgroundLayer(0, fixture.Offsets["layers"] + 1, 0, 1), file.Layers[0]);
        Assert.Equal([6, 8, 9], file.AdjacencyOffsets);
        Assert.Equal([1, 0], file.Adjacency[0].InstanceIds);
        Assert.Equal([1], file.Adjacency[1].InstanceIds);
        Assert.Equal(6, file.Adjacency[0].Offset);
        Assert.Equal(9, file.Adjacency[1].EndOffset);
        Assert.Equal(new byte[] { 6, 0, 8, 0, 9, 0, 1, 0, 1 }, file.AdjacencyBytes);
        Assert.Equal(fixture.Offsets["adjacency"] + 2, file.AdjacencyDataOffset);
    }

    [Fact]
    public void BackgroundSegments_UseNativeGapAndLayerResetRules()
    {
        var file = ThugGameMidletSceneFile.Parse(GameMidletSceneFixture.Create().Resource);
        Assert.Equal([0, 14, 0], file.Segments.Select(item => item.CumulativeStartX));
        Assert.Equal([14, 19, 21], file.Segments.Select(item => item.CumulativeEndXExclusive));
        Assert.Equal([13, 18, 20], file.Segments.Select(item => item.NativeEndX));
        Assert.True(file.Segments[1].IsGap);
        Assert.Equal(-2, file.Segments[1].DefinitionIndex); // Native test is <0, not ==-1.
        Assert.Equal(-4, file.Segments[1].Elevation);
        Assert.Equal(11, file.Segments[1].Depth);
    }

    [Fact]
    public void CumulativeCoordinates_RetainJavaSignedIntOverflow()
    {
        var fixture = GameMidletSceneFixture.Create();
        fixture.Write16("backgrounds", 2 + 11, short.MaxValue);
        for (var index = 0; index < 3; index++)
        {
            fixture.Write8("segments", 1 + index * 8, 0);
            fixture.Write8("segments", 2 + index * 8, 0);
            fixture.Write16("segments", 3 + index * 8, short.MaxValue);
        }

        var file = ThugGameMidletSceneFile.Parse(fixture.Resource);
        Assert.Equal(-1073938429, file.Segments[2].CumulativeEndXExclusive);
    }

    [Fact]
    public void IgnoredNativeMarkersAndUnknownFlags_AreRetained()
    {
        var fixture = GameMidletSceneFixture.Create();
        fixture.Write8("definitions", 0, 77);
        fixture.Write8("backgrounds", 0, 88);
        var file = ThugGameMidletSceneFile.Parse(fixture.Resource);
        Assert.Equal((byte)77, file.DefinitionMarker);
        Assert.Equal((byte)88, file.BackgroundMarker);
        Assert.Equal(int.MinValue, file.Definitions[1].Flags);
    }

    [Theory]
    [InlineData("definitions", 1, true)]
    [InlineData("backgrounds", 1, false)]
    [InlineData("layers", 0, false)]
    [InlineData("segments", 0, false)]
    [InlineData("instances", 0, true)]
    [InlineData("adjacency", 0, true)]
    public void NegativeNativeCounts_AreRejected(string section, int relative, bool wide)
    {
        var fixture = GameMidletSceneFixture.Create();
        if (wide)
        {
            fixture.Write16(section, relative, -1);
        }
        else
        {
            fixture.Write8(section, relative, 255);
        }

        Assert.Throws<InvalidDataException>(() => ThugGameMidletSceneFile.Parse(fixture.Resource));
    }

    [Theory]
    [InlineData("definitions", 3)]
    [InlineData("backgrounds", 2)]
    [InlineData("layers", 1)]
    [InlineData("segments", 1)]
    [InlineData("segments", 2)]
    [InlineData("instances", 2)]
    [InlineData("instances", 11)]
    public void InvalidImageDefinitionLayerAndInitialSegmentReferences_AreRejected(string section, int relative)
    {
        var fixture = GameMidletSceneFixture.Create();
        fixture.Write8(section, relative, 127);
        Assert.Throws<InvalidDataException>(() => ThugGameMidletSceneFile.Parse(fixture.Resource));
    }

    [Theory]
    [InlineData("definitions")]
    [InlineData("backgrounds")]
    [InlineData("layers")]
    [InlineData("segments")]
    [InlineData("instances")]
    [InlineData("adjacency")]
    public void TruncatedTable_IsRejectedEvenWithValidOuterPngs(string section)
    {
        var fixture = GameMidletSceneFixture.Create();
        var metadata = ThugGameMidletFile.Parse(fixture.Resource).Metadata;
        fixture.ReplaceMetadata(metadata[..(fixture.Offsets[section] + 1)]);
        Assert.Throws<InvalidDataException>(() => ThugGameMidletSceneFile.Parse(fixture.Resource));
    }

    [Theory]
    [InlineData("first")]
    [InlineData("descending")]
    [InlineData("last")]
    [InlineData("outside")]
    [InlineData("reference")]
    [InlineData("trailing")]
    public void MalformedAdjacency_IsRejected(string kind)
    {
        var fixture = GameMidletSceneFixture.Create();
        switch (kind)
        {
            case "first": fixture.Write16("adjacency", 2, 7); break;
            case "descending": fixture.Write16("adjacency", 4, 5); break;
            case "last": fixture.Write16("adjacency", 6, 8); break;
            case "outside": fixture.Write16("adjacency", 4, 10); break;
            case "reference": fixture.Write8("adjacency", 8, 2); break;
            case "trailing":
                fixture.ReplaceMetadata([.. ThugGameMidletFile.Parse(fixture.Resource).Metadata, 0]); break;
        }

        Assert.Throws<InvalidDataException>(() => ThugGameMidletSceneFile.Parse(fixture.Resource));
    }
}

internal sealed class GameMidletSceneFixture
{
    internal byte[] Resource { get; private set; } = [];
    internal Dictionary<string, int> Offsets { get; } = [];

    internal static GameMidletSceneFixture Create()
    {
        var fixture = new GameMidletSceneFixture { Resource = GameMidletFixture.Create().Resource };
        var resource = ThugGameMidletFile.Parse(fixture.Resource);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write(resource.Metadata.AsSpan(0, resource.DescriptorTableEnd));
        Start("definitions");
        writer.Write((byte)2);
        writer.Write((short)2);
        writer.Write((sbyte)0);
        Shorts(0, 0, 1, 1, 1, 1, 1);
        writer.Write(4);
        writer.Write((sbyte)1);
        Shorts(-2, 3, 40, 5, 6, 7, 8);
        writer.Write(int.MinValue);
        Start("backgrounds");
        writer.Write((byte)1);
        writer.Write((sbyte)1);
        writer.Write((sbyte)1);
        writer.Write((sbyte)-124);
        writer.Write((short)-30);
        writer.Write((sbyte)12);
        writer.Write((sbyte)-5);
        writer.Write((sbyte)-6);
        Shorts(2, 3, 7, 9);
        Start("layers");
        writer.Write((sbyte)2);
        writer.Write(new byte[] { 0, 1, 2, 0 });
        Start("segments");
        writer.Write((sbyte)3);
        writer.Write((sbyte)0);
        writer.Write((sbyte)0);
        Shorts(2, 4, 10);
        writer.Write((sbyte)0);
        writer.Write((sbyte)-2);
        Shorts(5, -4, 11);
        writer.Write((sbyte)1);
        writer.Write((sbyte)0);
        Shorts(3, 6, 12);
        Start("instances");
        writer.Write((short)2);
        writer.Write((sbyte)1);
        Shorts(120, -12, 21, short.MinValue);
        writer.Write((sbyte)1);
        Shorts(30, 40, 50, -7, -8);
        writer.Write((sbyte)1);
        Shorts(-120, 12, -21, 1024);
        writer.Write((sbyte)0);
        Shorts(3, 4, 5, 7, 8);
        Start("adjacency");
        writer.Write((short)9);
        Shorts(6, 8, 9);
        writer.Write(new byte[] { 1, 0, 1 });
        fixture.ReplaceMetadata(stream.ToArray());
        return fixture;

        void Start(string name)
        {
            fixture.Offsets.Add(name, checked((int)stream.Position));
        }

        void Shorts(params short[] values)
        {
            foreach (var value in values)
            {
                writer.Write(value);
            }
        }
    }

    internal void Write8(string section, int relative, byte value)
    {
        Resource[4 + Offsets[section] + relative] = value;
    }

    internal void Write16(string section, int relative, short value)
    {
        BinaryPrimitives.WriteInt16LittleEndian(Resource.AsSpan(4 + Offsets[section] + relative), value);
    }

    internal void ReplaceMetadata(byte[] metadata)
    {
        var oldLength = BinaryPrimitives.ReadInt32LittleEndian(Resource);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(metadata.Length);
        writer.Write(metadata);
        writer.Write(Resource.AsSpan(4 + oldLength));
        Resource = output.ToArray();
    }

    internal void WriteDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        for (var index = 0; index < 7; index++)
        {
            File.WriteAllBytes(Path.Combine(directory, $"l{index}.bin"), Resource);
        }
    }
}