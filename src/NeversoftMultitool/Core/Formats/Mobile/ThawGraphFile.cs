using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>A bounded, source-proven slice of THAW's serialized resource graphs.</summary>
public sealed partial class ThawGraphFile
{
    public const int MaximumBytes = 16 * 1024 * 1024;
    public const int MaximumNodes = 100_000;
    public const int MaximumIntegerElements = 4 * 1024 * 1024;
    public byte RawFlag { get; private set; }
    public IReadOnlyList<short> DependencyMetadata { get; private set; } = [];
    public int DeclaredRoots { get; private set; }
    public int DeclaredNodes { get; private set; }
    public int DataOffset { get; private set; }
    public int ParsedEndOffset { get; private set; }
    public bool Complete { get; private set; }
    public string? UnsupportedReason { get; private set; }
    public IReadOnlyList<int?> Roots { get; private set; } = [];
    public IReadOnlyList<int?> RootMemberIndices { get; private set; } = [];
    public IReadOnlyList<ThawGraphExternalTableInfo> ExternalTables { get; private set; } = [];
    internal IReadOnlyList<ThawGraphResolvedRoot> RootObjects { get; private set; } = [];
    public IReadOnlyList<ThawGraphNode> Nodes { get; private set; } = [];
    public IReadOnlyList<ThawGraphReference> References { get; private set; } = [];

    public static ThawGraphFile Parse(byte[] data)
    {
        return Parse(data, 16 * 1024 * 1024, 64 * 1024 * 1024);
    }

    // Tests may lower limits to exercise cumulative accounting with tiny images;
    // callers cannot use this overload to weaken the public production bounds.
    internal static ThawGraphFile Parse(byte[] data, int maximumDecodedPixels, int maximumEncodedPngBytes,
        int maximumIntegerElements = MaximumIntegerElements)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length > MaximumBytes)
        {
            throw Invalid("Graph exceeds sixteen MiB");
        }

        if (maximumDecodedPixels is <= 0 or > 16 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumDecodedPixels));
        }

        if (maximumEncodedPngBytes is <= 0 or > 64 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumEncodedPngBytes));
        }

        if (maximumIntegerElements is <= 0 or > MaximumIntegerElements)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumIntegerElements));
        }

        return new GraphReader(data, maximumDecodedPixels, maximumEncodedPngBytes, maximumIntegerElements).Read();
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("THAW graph: " + message + ".");
    }

    private static string Hash(byte[] data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }

    private static bool MidiContainer(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith("MThd"u8))
        {
            return false;
        }

        if (data.Length < 14 || BinaryPrimitives.ReadInt32BigEndian(data[4..]) != 6 ||
            BinaryPrimitives.ReadUInt16BigEndian(data[8..]) > 2 ||
            BinaryPrimitives.ReadUInt16BigEndian(data[12..]) == 0)
        {
            throw Invalid("SMF media header is invalid");
        }

        var tracks = BinaryPrimitives.ReadUInt16BigEndian(data[10..]);
        if (tracks == 0 || (BinaryPrimitives.ReadUInt16BigEndian(data[8..]) == 0 && tracks != 1))
        {
            throw Invalid("SMF media track count is invalid");
        }

        var position = 14;
        for (var index = 0; index < tracks; index++)
        {
            if (data.Length - position < 8 || !data.Slice(position, 4).SequenceEqual("MTrk"u8))
            {
                throw Invalid("SMF media track header is invalid");
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 4)..]);
            if (length > data.Length - position - 8)
            {
                throw Invalid("SMF media track exceeds its serialized payload");
            }

            position += checked((int)length + 8);
        }

        if (position != data.Length)
        {
            throw Invalid("SMF media has trailing bytes after its declared tracks");
        }

        return true;
    }

    private sealed partial class GraphReader(
        byte[] data,
        int maximumDecodedPixels,
        int maximumEncodedPngBytes,
        int maximumIntegerElements)
    {
        private readonly byte[] _data = data;
        private readonly ThawGraphFile _graph = new();
        private readonly List<ThawGraphNode> _nodes = [];
        private readonly List<ThawGraphReference> _references = [];
        private long _integerElements;
        private long _pixels, _encodedImages;
        private int _position, _depth;

        public ThawGraphFile Read()
        {
            _graph.RawFlag = Byte();
            _graph.DependencyMetadata = Enumerable.Range(0, Count(Integer(), "dependency metadata"))
                .Select(_ => Compact()).ToArray();
            _graph.DeclaredRoots = Count(Integer(), "root");
            _graph.DeclaredNodes = Count(Integer(), "node");
            _graph.DataOffset = _position;
            ConfigureExternalTables();
            var roots = new List<int?>();
            try
            {
                for (var index = 0; index < _graph.DeclaredRoots; index++)
                {
                    roots.Add(Object());
                }

                if (_position != _data.Length || _nodes.Count != _graph.DeclaredNodes)
                {
                    throw Invalid("Root/node counts or member EOF do not close exactly");
                }

                _graph.Complete = true;
            }
            catch (NotSupportedException ex)
            {
                _graph.UnsupportedReason = ex.Message;
            }

            _graph.Roots = roots.Select(HandleNodeIndex).ToArray();
            _graph.RootMemberIndices = roots.Select(HandleMemberIndex).ToArray();
            _graph.RootObjects = roots.Select(value => value.HasValue
                ? ResolveHandle(value.Value)
                : new ThawGraphResolvedRoot(_externalContext?.MemberIndex ?? -1, null)).ToArray();
            _graph.Nodes = _nodes;
            _graph.References = _references;
            _graph.ParsedEndOffset = _position;
            return _graph;
        }

        private int? Object(short type = 0, bool typed = true)
        {
            if (++_depth > 128)
            {
                throw Invalid("Object nesting exceeds 128 levels");
            }

            try
            {
                var offset = _position;
                var tag = Compact();
                if (_references.Count >= MaximumNodes)
                {
                    throw Invalid("Reference budget exceeded");
                }

                if (tag == 1)
                {
                    _references.Add(new ThawGraphReference(offset, tag, null, "null"));
                    return null;
                }

                if (tag != 0)
                {
                    if (tag < 2)
                    {
                        throw Invalid("Negative object reference tag");
                    }

                    if (_graph.DependencyMetadata.Count != 0 && _externalContext == null)
                    {
                        _references.Add(
                            new ThawGraphReference(offset, tag, null, "unresolved external/local reference"));
                        throw new NotSupportedException(
                            $"Reference tag {tag} at offset {offset} requires the caller's external object tables.");
                    }

                    var target = tag - 2;
                    if (_externalContext != null)
                    {
                        if (target < _externalContext.FlatRoots.Count)
                        {
                            var external = _externalContext.FlatRoots[target];
                            _references.Add(new ThawGraphReference(offset, tag, external.Node?.Index, "external",
                                external.MemberIndex));
                            return external.Node == null ? null : -1 - target;
                        }

                        target -= _externalContext.FlatRoots.Count;
                    }

                    if (target >= _nodes.Count || !_nodes[target].Parsed)
                    {
                        throw Invalid("Object reference precedes its completed local node");
                    }

                    _references.Add(new ThawGraphReference(offset, tag, target, "local"));
                    return target;
                }

                if (typed)
                {
                    type = Compact();
                }

                if (_nodes.Count >= _graph.DeclaredNodes || _nodes.Count >= MaximumNodes)
                {
                    throw Invalid("New object exceeds declared node count");
                }

                var node = new ThawGraphNode(_nodes.Count, type, offset);
                _nodes.Add(node); // Reserve before recursively reading children.
                _references.Add(new ThawGraphReference(offset, tag, node.Index, "new"));
                switch (type)
                {
                    case 2:
                    case 7: ReadImage(node); break;
                    case 3:
                        var colors = Compact();
                        if (colors is <= 0 or > 256)
                        {
                            throw Invalid("Palette count is outside 1–256");
                        }

                        SetBytes(node, Raw(checked(colors * 3 + 4)).ToArray(), "palette RGB and CRC");
                        break;
                    case 12:
                        var media = Raw(Integer()).ToArray();
                        SetBytes(node, media, MidiContainer(media) ? "SMF MIDI" : "media bytes");
                        break;
                    case 17: SetBytes(node, Raw(Compact()).ToArray(), "byte string"); break;
                    case 13: node.ScalarValue = Integer(); break;
                    case -4: node.ScalarValue = Compact(); break;
                    case -3: node.ScalarValue = unchecked((sbyte)Byte()); break;
                    case -2: node.ScalarValue = Byte(); break;
                    case 22:
                        var count = ReserveIntegers(Count(Compact(), "integer array"));
                        node.IntegerValues = Enumerable.Range(0, count).Select(_ => Integer()).ToArray();
                        break;
                    default:
                        ReadNativeObject(node);
                        break;
                }

                node.EndOffset = _position;
                node.Parsed = true;
                return node.Index;
            }
            finally
            {
                _depth--;
            }
        }

        private void ReadImage(ThawGraphNode node)
        {
            byte[] template;
            var retain = false;
            if (node.Type == 2)
            {
                var length = Integer();
                var colors = Compact();
                var transparency = Compact();
                node.RawRetainTemplate = Byte();
                retain = node.RawRetainTemplate != 0;
                if (colors is <= 0 or > 256 || transparency is < 0 or > 256 || length < 21)
                {
                    throw Invalid("Invalid packed indexed-PNG metadata");
                }

                var ihdr = Raw(17).ToArray();
                var alpha = transparency > 0 ? Raw(transparency + 4).ToArray() : [];
                var idatLength = Raw(4).ToArray();
                var idat = Raw(checked(length - (transparency > 0 ? transparency + 4 : 0) - 21)).ToArray();
                var total = checked(16 + 17 + colors * 3 + 12 + (transparency > 0 ? transparency + 12 : 0) + 4 + 4 +
                                    idat.Length + 10);
                if (total > MaximumBytes)
                {
                    throw Invalid("Reconstructed PNG exceeds sixteen MiB");
                }

                using var stream = new MemoryStream(total);
                stream.Write(Convert.FromHexString("89504e470d0a1a0a0000000d49484452"));
                stream.Write(ihdr);
                stream.Write(new byte[colors * 3 + 12]);
                if (transparency > 0)
                {
                    Span<byte> size = stackalloc byte[4];
                    BinaryPrimitives.WriteInt32BigEndian(size, transparency);
                    stream.Write(size);
                    stream.Write("tRNS"u8);
                    stream.Write(alpha);
                }

                stream.Write(idatLength);
                stream.Write("IDAT"u8);
                stream.Write(idat);
                // The packed tail contains the first two zero IEND-length bytes.
                stream.Write(Convert.FromHexString("000049454e44ae426082"));
                template = stream.ToArray();
            }
            else
            {
                var source = Object(-21)
                             ?? throw Invalid("Palette variant has a null source template");
                node.TemplateNode = HandleNodeIndex(source);
                node.TemplateMemberIndex = HandleMemberIndex(source);
                template = ResolveHandle(source).Node!.RetainedTemplate
                           ?? throw Invalid("Palette variant's source template was not retained");
            }

            var paletteHandle = Object(3, false) ?? throw Invalid("Image has a null palette");
            node.PaletteNode = HandleNodeIndex(paletteHandle);
            node.PaletteMemberIndex = HandleMemberIndex(paletteHandle);
            var palette = ResolveHandle(paletteHandle).Node!;
            if (palette.Type != 3 || palette.Bytes == null || palette.Bytes.Length > template.Length - 41)
            {
                throw Invalid("Image palette reference or bounds are invalid");
            }

            BinaryPrimitives.WriteInt32BigEndian(template.AsSpan(33), palette.Bytes.Length - 4);
            "PLTE"u8.CopyTo(template.AsSpan(37));
            palette.Bytes.CopyTo(template, 41);
            if ((_encodedImages += template.Length) > maximumEncodedPngBytes)
            {
                throw Invalid("Graph PNG snapshots exceed the encoded-byte budget");
            }

            var width = BinaryPrimitives.ReadUInt32BigEndian(template.AsSpan(16));
            var height = BinaryPrimitives.ReadUInt32BigEndian(template.AsSpan(20));
            if (width == 0 || height == 0 || width > 16384 || height > 16384 ||
                (_pixels += (long)width * height) > maximumDecodedPixels)
            {
                throw Invalid("Graph images exceed the pixel decode budget");
            }

            var parsed = StandardImageFile.Parse(template);
            if (!parsed.Success || parsed.Textures.Count != 1 || parsed.Textures[0].Pixels == null)
            {
                throw Invalid(parsed.ErrorMessage ?? "Reconstructed PNG failed validation");
            }

            var image = parsed.Textures[0];
            // Snapshot bytes before a later palette variant mutates the shared template.
            node.Png = template.ToArray();
            node.Pixels = image.Pixels;
            node.Width = image.Width;
            node.Height = image.Height;
            node.PngSha256 = Hash(node.Png);
            node.RgbaSha256 = Hash(node.Pixels!);
            if (retain)
            {
                node.RetainedTemplate = template;
            }
        }

        private static void SetBytes(ThawGraphNode node, byte[] bytes, string kind)
        {
            node.Bytes = bytes;
            node.PayloadKind = kind;
            node.PayloadSha256 = Hash(bytes);
        }

        private ReadOnlySpan<byte> Raw(int count)
        {
            if (count < 0 || count > _data.Length - _position)
            {
                throw Invalid($"Truncated/invalid length {count} at offset {_position}");
            }

            var result = _data.AsSpan(_position, count);
            _position += count;
            return result;
        }

        private byte Byte()
        {
            return Raw(1)[0];
        }

        private int Integer()
        {
            return BinaryPrimitives.ReadInt32BigEndian(Raw(4));
        }

        private short Compact()
        {
            var value = 0;
            for (var group = 0; group < 3; group++)
            {
                var part = Byte();
                value |= (part >> 1) << (group * 7);
                if ((part & 1) != 0)
                {
                    continue;
                }

                if ((part & 128) != 0)
                {
                    value |= -1 << ((group + 1) * 7);
                }

                if (value is < short.MinValue or > short.MaxValue ||
                    (group > 0 && value >= -(1 << (group * 7 - 1)) && value < 1 << (group * 7 - 1)))
                {
                    throw Invalid("Noncanonical or out-of-range compact short");
                }

                return (short)value;
            }

            throw Invalid("Unterminated compact short");
        }

        private static int Count(int value, string name)
        {
            return value is >= 0 and <= MaximumNodes ? value : throw Invalid($"Invalid {name} count");
        }

        private int ReserveIntegers(int count)
        {
            if ((_integerElements += count) > maximumIntegerElements)
            {
                throw Invalid("Graph arrays exceed the aggregate integer-element budget");
            }

            return count;
        }
    }
}
