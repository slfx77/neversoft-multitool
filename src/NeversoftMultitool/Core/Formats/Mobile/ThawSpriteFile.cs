using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Native s sprite banks: eight shorts per frame; no animation clock is encoded here.</summary>
public sealed class ThawSpriteFile
{
    public IReadOnlyList<ThawSpriteBank> Banks { get; }
    private readonly ThawAssetGraph _graph;

    private ThawSpriteFile(ThawAssetGraph graph, IReadOnlyList<ThawSpriteBank> banks)
    {
        _graph = graph; Banks = banks;
    }

    public static ThawSpriteFile Parse(ThawGraphBundleFile bundle, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return Parse(bundle.Graphs, 40_000, 16 * 1024 * 1024, token);
    }

    internal static ThawSpriteFile Parse(IReadOnlyList<ThawGraphFile> graphs, int maximumFrames,
        int maximumPixels, CancellationToken token = default)
    {
        if (maximumFrames is <= 0 or > 40_000 || maximumPixels is <= 0 or > 16 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(maximumFrames));
        var graph = new ThawAssetGraph(graphs);
        var banks = new List<ThawSpriteBank>();
        long frames = 0, pixels = 0;
        for (var member = 0; member < graphs.Count; member++)
        {
            foreach (var node in graphs[member].Nodes)
            {
                token.ThrowIfCancellationRequested();
                if (node.Type != 10) continue;
                var binding = new ThawGraphNodeBinding(member, node.Index);
                var tableBinding = graph.Reference(binding, "s.m") ?? throw Invalid("Sprite bank has no frame table");
                var imageBinding = graph.Reference(binding, "s.b") ?? throw Invalid("Sprite bank has no image");
                var table = graph.Node(tableBinding);
                if (table.Type != 11 || table.IntegerValues is not { } values || values.Length % 8 != 0)
                    throw Invalid("Sprite bank requires the exact type-11 eight-short frame table");
                var image = graph.Image(imageBinding);
                frames += values.Length / 8;
                if (frames > maximumFrames) throw Invalid("Sprite frame count exceeds the aggregate budget");
                var decoded = new List<ThawSpriteFrame>();
                for (var offset = 0; offset < values.Length; offset += 8)
                {
                    token.ThrowIfCancellationRequested();
                    var frame = new ThawSpriteFrame(offset / 8, values[offset], values[offset + 1], values[offset + 2],
                        values[offset + 3], values[offset + 4], values[offset + 5], values[offset + 6], values[offset + 7]);
                    if (frame.SourceX < 0 || frame.SourceY < 0 || frame.Width < 0 || frame.Height < 0 ||
                        (long)frame.SourceX + frame.Width > image.Width || (long)frame.SourceY + frame.Height > image.Height)
                        throw Invalid("Sprite source rectangle extends beyond its image");
                    pixels += (long)frame.Width * frame.Height;
                    if (pixels > maximumPixels) throw Invalid("Sprite frame pixels exceed the aggregate budget");
                    decoded.Add(frame);
                }
                banks.Add(new(binding, tableBinding, imageBinding, decoded));
            }
        }
        return new(graph, banks);
    }

    public byte[] RenderFrame(ThawGraphNodeBinding bankBinding, int frameIndex, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var bank = Banks.FirstOrDefault(item => item.Binding == bankBinding) ?? throw Invalid("Unknown sprite bank");
        if ((uint)frameIndex >= bank.Frames.Count) throw new ArgumentOutOfRangeException(nameof(frameIndex));
        var frame = bank.Frames[frameIndex];
        var image = _graph.Image(bank.Image);
        var pixels = new byte[checked(frame.Width * frame.Height * 4)];
        for (var row = 0; row < frame.Height; row++)
        {
            token.ThrowIfCancellationRequested();
            image.Pixels!.AsSpan(((frame.SourceY + row) * image.Width + frame.SourceX) * 4, frame.Width * 4)
                .CopyTo(pixels.AsSpan(row * frame.Width * 4));
        }
        return pixels;
    }

    private static InvalidDataException Invalid(string message) => new("THAW sprites: " + message + ".");
}

public sealed record ThawSpriteBank(ThawGraphNodeBinding Binding, ThawGraphNodeBinding Table,
    ThawGraphNodeBinding Image, IReadOnlyList<ThawSpriteFrame> Frames);

public sealed record ThawSpriteFrame(int Index, int SourceX, int SourceY, int Width, int Height,
    int OffsetX, int OffsetY, int LogicalWidth, int LogicalHeight)
{
    public bool Empty => Width == 0 || Height == 0;
}

internal sealed class ThawAssetGraph(IReadOnlyList<ThawGraphFile> graphs)
{
    private readonly Dictionary<ThawGraphNodeBinding, IReadOnlyDictionary<string, ThawGraphNativeField>> _fields = [];

    public ThawGraphNode Node(ThawGraphNodeBinding binding)
    {
        if ((uint)binding.MemberIndex >= graphs.Count || !graphs[binding.MemberIndex].Complete ||
            (uint)binding.NodeIndex >= graphs[binding.MemberIndex].Nodes.Count)
            throw new InvalidDataException("THAW asset binding is outside a complete graph.");
        var node = graphs[binding.MemberIndex].Nodes[binding.NodeIndex];
        if (node.Index != binding.NodeIndex || !node.Parsed) throw new InvalidDataException("THAW asset binding names an incomplete allocation slot.");
        return node;
    }

    public ThawGraphNode Image(ThawGraphNodeBinding binding)
    {
        var node = Node(binding);
        if (node.Type is not (2 or 7) || node.Width <= 0 || node.Height <= 0 || node.Pixels == null ||
            (long)node.Width * node.Height * 4 != node.Pixels.Length)
            throw new InvalidDataException("THAW asset binding requires a decoded PNG image.");
        return node;
    }

    public ThawGraphNativeField Field(ThawGraphNodeBinding binding, string name)
    {
        if (!_fields.TryGetValue(binding, out var fields))
        {
            fields = Node(binding).NativeFields.ToDictionary(field => field.Name);
            _fields.Add(binding, fields);
        }
        return fields.TryGetValue(name, out var field) ? field : throw new InvalidDataException($"THAW asset field {name} is absent.");
    }

    public int Value(ThawGraphNodeBinding binding, string name) => Field(binding, name).Value
        ?? throw new InvalidDataException($"THAW asset field {name} is not a scalar.");

    public ThawGraphNodeBinding? Reference(ThawGraphNodeBinding binding, string name)
    {
        var field = Field(binding, name);
        if (field.Storage != "object reference") throw new InvalidDataException($"THAW asset field {name} is not an object reference.");
        return field.NodeIndex is { } index ? new(field.MemberIndex ?? binding.MemberIndex, index) : null;
    }
}
