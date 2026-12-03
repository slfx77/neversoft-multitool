// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Renders explicitly advanced THPS3 sprite steps on a common source-origin canvas.</summary>
internal sealed class GbcThps3SpriteStepSequence
{
    private const ushort PreviewRate = 256;
    private const int PreviewSteps = 120;
    private readonly GbcThps3SpriteCatalog _sprites;
    private readonly int _context;
    private readonly IReadOnlyList<GbcThps3SpriteTimeline.FrameStep> _steps;
    private readonly Dictionary<int, GbcThps3SpriteCatalog.Frame> _frames;
    private readonly Dictionary<(int Frame, byte Flip), GbcThps3SpriteCatalog.Layout> _layouts = [];

    internal sealed record PreviewClip(ushort Address, GbcThps3SpriteStepSequence Sequence)
    {
        public override string ToString() => FormattableString.Invariant($"0x{Address:X4}");
    }

    internal GbcThps3SpriteStepSequence(GbcThps3SpriteCatalog sprites, int context,
        IReadOnlyList<GbcThps3SpriteTimeline.FrameStep> steps, CancellationToken token)
    {
        _sprites = sprites;
        _context = context;
        _steps = steps;
        _frames = sprites.Contexts[context].Frames.ToDictionary(frame => frame.SourceFrameIndex);
        RasterKeys = steps.Select(step => (Frame: step.SourceFrameIndex, Flip: step.Orientation))
            .Distinct().OrderBy(key => key.Frame).ThenBy(key => key.Flip).ToArray();
        foreach (var key in RasterKeys)
        {
            token.ThrowIfCancellationRequested();
            if (!_frames.TryGetValue(key.Frame, out var frame) || frame.Reference.Template is null ||
                frame.Reference.Art is null)
            {
                throw new InvalidDataException("Selected clip frame has no source artwork in the requested group");
            }

            _layouts.Add(key, sprites.GetLayout(context, key.Frame, key.Flip));
        }

        Left = _layouts.Values.Min(layout => layout.PixelOriginOffsetX);
        Top = _layouts.Values.Min(layout => layout.PixelOriginOffsetY);
        Width = _layouts.Values.Max(layout => checked(layout.PixelOriginOffsetX + layout.PixelWidth)) - Left;
        Height = _layouts.Values.Max(layout => checked(layout.PixelOriginOffsetY + layout.PixelHeight)) - Top;
        if (Width is < 1 or > 512 || Height is < 1 or > 512)
        {
            throw new InvalidDataException("THPS3 animation union canvas exceeds 512x512");
        }
    }

    internal int Left { get; }
    internal int Top { get; }
    internal int Width { get; }
    internal int Height { get; }
    internal int StepCount => _steps.Count;
    internal IReadOnlyList<(int Frame, byte Flip)> RasterKeys { get; }

    internal static IReadOnlyList<PreviewClip> LoadPreviews(AssetSource source, CancellationToken token)
    {
        if (GbcTextureSourceCache.Get(source, token).Thps3Sprites is not { } sprites)
        {
            return [];
        }

        using var input = source.OpenRead(token);
        if (input.Length != GbcThps3SpriteClipCatalog.SupportedRomBytes)
        {
            throw new InvalidDataException("THPS3 sprite animation requires the verified 1 MiB cartridge");
        }

        var rom = new byte[(int)input.Length];
        input.ReadExactly(rom);
        var clips = GbcThps3SpriteClipCatalog.Load(rom, token);
        // Each of these clip/group pairs has an independent original-instruction and raster comparison.
        return [Load(0x4160, 0), Load(0x408C, 0), Load(0x7004, 4)];

        PreviewClip Load(ushort address, byte context)
        {
            var seed = new byte[GbcThps3SpriteTimeline.NativeObjectBytes];
            seed[12] = context;
            var timeline = GbcThps3SpriteTimeline.Restore(clips, seed);
            timeline.InitializeClip(address, PreviewRate, token: token);
            var advanced = timeline.AdvanceFrames(PreviewSteps, token: token);
            return new PreviewClip(address, new GbcThps3SpriteStepSequence(sprites, context, advanced.Steps, token));
        }
    }

    internal GbcThps3SpriteCatalog.Frame GetSourceFrame(int frame) => _frames[frame];

    internal GbcThps3SpriteCatalog.Layout GetLayout((int Frame, byte Flip) key) => _layouts[key];

    internal DecodedImage RenderStep(int index, CancellationToken token)
    {
        var step = _steps[index];
        return RenderFrame((step.SourceFrameIndex, step.Orientation), out _, token);
    }

    internal void WriteStepPng(string path, int index, string? original, CancellationToken token)
    {
        var image = RenderStep(index, token);
        TransactionalOutputFile.WriteTransactionally(path, [original], temporary =>
        {
            using var output = File.Create(temporary);
            PngExporter.WriteAsync(image, output, token).GetAwaiter().GetResult();
        }, token);
    }

    internal DecodedImage RenderFrame((int Frame, byte Flip) key, out DecodedImage isolated, CancellationToken token)
    {
        var layout = _layouts[key];
        isolated = _sprites.RenderFrameTransformed(_context, key.Frame, key.Flip, token: token);
        var rgba = new byte[checked(Width * Height * 4)];
        var x = layout.PixelOriginOffsetX - Left;
        var y = layout.PixelOriginOffsetY - Top;
        var rowBytes = isolated.Width * 4;
        for (var row = 0; row < isolated.Height; row++)
        {
            isolated.Pixels.Span.Slice(row * rowBytes, rowBytes).CopyTo(rgba.AsSpan(((y + row) * Width + x) * 4));
        }

        return new DecodedImage(Width, Height, rgba);
    }
}
