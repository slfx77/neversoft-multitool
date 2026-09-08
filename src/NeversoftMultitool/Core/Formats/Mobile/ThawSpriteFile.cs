namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Native s sprite banks: eight shorts per frame; no animation clock is encoded here.</summary>
public sealed class ThawSpriteFile
{
    private readonly ThawAssetGraph _graph;

    private ThawSpriteFile(ThawAssetGraph graph, IReadOnlyList<ThawSpriteBank> banks)
    {
        _graph = graph;
        Banks = banks;
    }

    public IReadOnlyList<ThawSpriteBank> Banks { get; }

    public static ThawSpriteFile Parse(ThawGraphBundleFile bundle, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return Parse(bundle.Graphs, 40_000, 16 * 1024 * 1024, token);
    }

    internal static ThawSpriteFile Parse(IReadOnlyList<ThawGraphFile> graphs, int maximumFrames,
        int maximumPixels, CancellationToken token = default)
    {
        if (maximumFrames is <= 0 or > 40_000 || maximumPixels is <= 0 or > 16 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumFrames));
        }

        var graph = new ThawAssetGraph(graphs);
        var banks = new List<ThawSpriteBank>();
        long frames = 0, pixels = 0;
        for (var member = 0; member < graphs.Count; member++)
        {
            foreach (var node in graphs[member].Nodes)
            {
                token.ThrowIfCancellationRequested();
                if (node.Type != 10)
                {
                    continue;
                }

                var binding = new ThawGraphNodeBinding(member, node.Index);
                var tableBinding = graph.Reference(binding, "s.m") ?? throw Invalid("Sprite bank has no frame table");
                var imageBinding = graph.Reference(binding, "s.b") ?? throw Invalid("Sprite bank has no image");
                var table = graph.Node(tableBinding);
                if (table.Type != 11 || table.IntegerValues is not { } values || values.Length % 8 != 0)
                {
                    throw Invalid("Sprite bank requires the exact type-11 eight-short frame table");
                }

                var image = graph.Image(imageBinding);
                frames += values.Length / 8;
                if (frames > maximumFrames)
                {
                    throw Invalid("Sprite frame count exceeds the aggregate budget");
                }

                var decoded = new List<ThawSpriteFrame>();
                for (var offset = 0; offset < values.Length; offset += 8)
                {
                    token.ThrowIfCancellationRequested();
                    var frame = new ThawSpriteFrame(offset / 8, values[offset], values[offset + 1], values[offset + 2],
                        values[offset + 3], values[offset + 4], values[offset + 5], values[offset + 6],
                        values[offset + 7]);
                    if (frame.SourceX < 0 || frame.SourceY < 0 || frame.Width < 0 || frame.Height < 0 ||
                        (long)frame.SourceX + frame.Width > image.Width ||
                        (long)frame.SourceY + frame.Height > image.Height)
                    {
                        throw Invalid("Sprite source rectangle extends beyond its image");
                    }

                    pixels += (long)frame.Width * frame.Height;
                    if (pixels > maximumPixels)
                    {
                        throw Invalid("Sprite frame pixels exceed the aggregate budget");
                    }

                    decoded.Add(frame);
                }

                banks.Add(new ThawSpriteBank(binding, tableBinding, imageBinding, decoded));
            }
        }

        return new ThawSpriteFile(graph, banks);
    }

    public byte[] RenderFrame(ThawGraphNodeBinding bankBinding, int frameIndex, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var bank = Banks.FirstOrDefault(item => item.Binding == bankBinding) ?? throw Invalid("Unknown sprite bank");
        if ((uint)frameIndex >= bank.Frames.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(frameIndex));
        }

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

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("THAW sprites: " + message + ".");
    }
}
