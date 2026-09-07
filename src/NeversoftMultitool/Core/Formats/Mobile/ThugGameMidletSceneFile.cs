using System.Buffers.Binary;
using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>
/// Authored GameMIDlet scene tables, retained before the Java loader mutates
/// spawn state, visibility, camera caches and collision state. No simulation.
/// </summary>
public sealed class ThugGameMidletSceneFile
{
    private ThugGameMidletSceneFile(ThugGameMidletFile resourceFile) => ResourceFile = resourceFile;

    public ThugGameMidletFile ResourceFile { get; }
    public byte DefinitionMarker { get; private set; }
    public byte BackgroundMarker { get; private set; }
    public int DefinitionTableOffset { get; private set; }
    public int BackgroundDefinitionTableOffset { get; private set; }
    public int LayerTableOffset { get; private set; }
    public int SegmentTableOffset { get; private set; }
    public int InstanceTableOffset { get; private set; }
    public int AdjacencyHeaderOffset { get; private set; }
    public int AdjacencyDataOffset => AdjacencyHeaderOffset + 2;
    public int MetadataEnd { get; private set; }
    public IReadOnlyList<ThugGameMidletObjectDefinition> Definitions { get; private set; } = [];
    public IReadOnlyList<ThugGameMidletBackgroundDefinition> BackgroundDefinitions { get; private set; } = [];
    public IReadOnlyList<ThugGameMidletBackgroundLayer> Layers { get; private set; } = [];
    public IReadOnlyList<ThugGameMidletBackgroundSegment> Segments { get; private set; } = [];
    public IReadOnlyList<ThugGameMidletObjectInstance> Instances { get; private set; } = [];
    public IReadOnlyList<ushort> AdjacencyOffsets { get; private set; } = [];
    public IReadOnlyList<ThugGameMidletAdjacencyList> Adjacency { get; private set; } = [];
    [JsonIgnore] public byte[] AdjacencyBytes { get; private set; } = [];

    public static ThugGameMidletSceneFile Read(AssetSource source) => Parse(ThugGameMidletFile.Read(source));
    public static ThugGameMidletSceneFile Parse(byte[] data) => Parse(ThugGameMidletFile.Parse(data));

    public static ThugGameMidletSceneFile Parse(ThugGameMidletFile resourceFile)
    {
        ArgumentNullException.ThrowIfNull(resourceFile);
        var file = new ThugGameMidletSceneFile(resourceFile);
        var reader = new SceneReader(resourceFile.Metadata, resourceFile.DescriptorTableEnd);
        file.DefinitionTableOffset = reader.Position;
        // h.a(InputStream,false) consumes these markers without interpreting
        // them. Preserve observed values rather than inventing new opcodes.
        file.DefinitionMarker = reader.Byte();
        var count = reader.Count16(19);
        var definitions = new ThugGameMidletObjectDefinition[count];
        for (var index = 0; index < count; index++)
        {
            var offset = reader.Position;
            var image = reader.SByte();
            RequireReference(image, resourceFile.Resources.Count, "object image");
            definitions[index] = new ThugGameMidletObjectDefinition(index, offset, image,
                reader.Short(), reader.Short(), reader.Short(), reader.Short(),
                reader.Short(), reader.Short(), reader.Short(), reader.Int());
        }
        file.Definitions = definitions;

        file.BackgroundDefinitionTableOffset = reader.Position;
        file.BackgroundMarker = reader.Byte();
        count = reader.Count8(15);
        var backgrounds = new ThugGameMidletBackgroundDefinition[count];
        for (var index = 0; index < count; index++)
        {
            var offset = reader.Position;
            var image = reader.SByte();
            RequireReference(image, resourceFile.Resources.Count, "background image");
            backgrounds[index] = new ThugGameMidletBackgroundDefinition(index, offset, image,
                reader.SByte(), reader.Short(), reader.SByte(), reader.SByte(), reader.SByte(),
                reader.Short(), reader.Short(), reader.Short(), reader.Short());
        }
        file.BackgroundDefinitions = backgrounds;

        file.LayerTableOffset = reader.Position;
        count = reader.Count8(2);
        var layers = new ThugGameMidletBackgroundLayer[count];
        for (var index = 0; index < count; index++)
            layers[index] = new ThugGameMidletBackgroundLayer(index, reader.Position, reader.SByte(), reader.SByte());
        file.Layers = layers;

        file.SegmentTableOffset = reader.Position;
        count = reader.Count8(8);
        var segments = new ThugGameMidletBackgroundSegment[count];
        var lastLayer = 0;
        var cursor = 0;
        for (var index = 0; index < count; index++)
        {
            var offset = reader.Position;
            var layer = reader.SByte();
            var definition = reader.SByte();
            var repeatOrGapLength = reader.Short();
            var elevation = reader.Short();
            var depth = reader.Short();
            RequireReference(layer, layers.Length, "segment layer");
            if (definition >= 0) RequireReference(definition, backgrounds.Length, "segment background");
            if (layer != lastLayer) { cursor = 0; lastLayer = layer; }
            var start = cursor;
            // The Java source uses signed int multiplication/addition. Keep
            // native overflow behavior even for unusual authored values.
            cursor = unchecked(cursor + (definition < 0 ? repeatOrGapLength :
                repeatOrGapLength * backgrounds[definition].TileWidth));
            segments[index] = new ThugGameMidletBackgroundSegment(index, offset, layer, definition,
                repeatOrGapLength, elevation, depth, start, cursor);
        }
        file.Segments = segments;
        foreach (var layer in layers)
            RequireReference(layer.InitialSegmentIndex, segments.Length, "initial layer segment");

        file.InstanceTableOffset = reader.Position;
        count = reader.Count16(20);
        var instances = new ThugGameMidletObjectInstance[count];
        for (var index = 0; index < count; index++)
        {
            var offset = reader.Position;
            var definition = reader.SByte();
            RequireReference(definition, definitions.Length, "instance definition");
            var x = reader.Short();
            var elevation = reader.Short();
            var depth = reader.Short();
            var state = reader.Short();
            var layer = reader.SByte();
            RequireReference(layer, layers.Length, "instance layer");
            instances[index] = new ThugGameMidletObjectInstance(index, offset, definition,
                x, elevation, depth, state, layer, reader.Short(), reader.Short(), reader.Short(), reader.Short(), reader.Short());
        }
        file.Instances = instances;

        file.AdjacencyHeaderOffset = reader.Position;
        var length = reader.Count16(1);
        file.AdjacencyBytes = reader.Bytes(length);
        file.MetadataEnd = reader.Position;
        if (reader.Position != resourceFile.MetadataLength)
            throw new InvalidDataException("THUG GameMIDlet scene contains bytes after the adjacency block.");
        var tableLength = checked((instances.Length + 1) * 2);
        if (length < tableLength)
            throw new InvalidDataException("THUG GameMIDlet adjacency offset table is truncated.");
        var offsets = new ushort[instances.Length + 1];
        for (var index = 0; index < offsets.Length; index++)
        {
            offsets[index] = BinaryPrimitives.ReadUInt16LittleEndian(file.AdjacencyBytes.AsSpan(index * 2));
            if (offsets[index] < tableLength || offsets[index] > length ||
                index > 0 && offsets[index] < offsets[index - 1])
                throw new InvalidDataException("THUG GameMIDlet adjacency offsets are outside the block or not monotone.");
        }
        if (offsets[0] != tableLength || offsets[^1] != length)
            throw new InvalidDataException("THUG GameMIDlet adjacency offsets do not close the table and block exactly.");
        var adjacency = new ThugGameMidletAdjacencyList[instances.Length];
        for (var index = 0; index < adjacency.Length; index++)
        {
            var ids = new int[offsets[index + 1] - offsets[index]];
            for (var item = 0; item < ids.Length; item++)
            {
                ids[item] = file.AdjacencyBytes[offsets[index] + item];
                RequireReference(ids[item], instances.Length, "adjacency instance");
            }
            adjacency[index] = new ThugGameMidletAdjacencyList(index, offsets[index], offsets[index + 1], ids);
        }
        file.AdjacencyOffsets = offsets;
        file.Adjacency = adjacency;
        return file;
    }

    private static void RequireReference(int value, int count, string description)
    {
        if (value < 0 || value >= count)
            throw new InvalidDataException($"THUG GameMIDlet {description} reference {value} is outside its table.");
    }

    private sealed class SceneReader(byte[] bytes, int start)
    {
        public int Position { get; private set; } = start;
        public byte Byte() { Require(1); return bytes[Position++]; }
        public sbyte SByte() => unchecked((sbyte)Byte());
        public short Short() { Require(2); var value = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(Position)); Position += 2; return value; }
        public int Int() { Require(4); var value = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(Position)); Position += 4; return value; }
        public byte[] Bytes(int count) { Require(count); var value = bytes.AsSpan(Position, count).ToArray(); Position += count; return value; }
        public int Count8(int stride) { var count = SByte(); RequireCount(count, stride); return count; }
        public int Count16(int stride) { var count = Short(); RequireCount(count, stride); return count; }
        private void RequireCount(int count, int stride)
        {
            if (count < 0) throw new InvalidDataException("THUG GameMIDlet scene count is negative in the native signed representation.");
            Require(checked(count * stride));
        }
        private void Require(int count)
        {
            if (Position < 0 || count < 0 || Position > bytes.Length - count)
                throw new InvalidDataException("THUG GameMIDlet scene table is truncated.");
        }
    }
}

public sealed record ThugGameMidletObjectDefinition(int Index, int MetadataOffset, sbyte ImageIndex,
    short SourceX, short SourceY, short ClipWidth, short ClipHeight,
    short ExtentX, short ExtentY, short ExtentDepth, int Flags);

public sealed record ThugGameMidletBackgroundDefinition(int Index, int MetadataOffset, sbyte ImageIndex,
    sbyte Flags, short VerticalOrigin, sbyte DepthExtent, sbyte AuthoredE, sbyte AuthoredF,
    short SourceX, short SourceY, short TileWidth, short TileHeight);

public sealed record ThugGameMidletBackgroundLayer(int Index, int MetadataOffset, sbyte InitialSegmentIndex, sbyte ParallaxShift);

public sealed record ThugGameMidletBackgroundSegment(int Index, int MetadataOffset, sbyte Layer,
    sbyte DefinitionIndex, short RepeatOrGapLength, short Elevation, short Depth,
    int CumulativeStartX, int CumulativeEndXExclusive)
{
    public bool IsGap => DefinitionIndex < 0;
    public int NativeEndX => unchecked(CumulativeEndXExclusive - 1);
}

public sealed record ThugGameMidletObjectInstance(int Index, int MetadataOffset, sbyte DefinitionIndex,
    short X, short Elevation, short Depth, short StateBits, sbyte Layer,
    short ExtentX, short ExtentY, short ExtentDepth, short AuthoredJ, short AuthoredK);

/// <param name="Offset">Relative to the adjacency block, not metadata or outer-file start.</param>
public sealed record ThugGameMidletAdjacencyList(int Index, int Offset, int EndOffset, IReadOnlyList<int> InstanceIds);
