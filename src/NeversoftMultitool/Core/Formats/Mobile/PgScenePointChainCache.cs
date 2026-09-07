using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Original PG indexed triangle-cache algorithm, independent of scene drawing.</summary>
public static class PgScenePointChainCache
{
    public static IReadOnlyList<PgSceneCachedPointChain> Generate(PgSceneSource source, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(source); token.ThrowIfCancellationRequested();
        if (!source.Profile.CachePointChains) return [];
        // The loader binds flat scale index 8 for both axes. This is not the
        // eventual placement layer's arbitrary X/Y pair.
        var divisor = unchecked(source.Profile.Projection * source.Data.Scales[4].X) >> 8;
        if (divisor <= 0) throw Invalid("Nonpositive point-chain cache divisor.");
        var result = new List<PgSceneCachedPointChain>();
        long pixels = 0;
        foreach (var group in source.Data.Definitions)
        foreach (var definition in group.Records.Where(item => (item.Flags & 8) != 0))
        {
            token.ThrowIfCancellationRequested();
            int Project(short coordinate) => unchecked(coordinate * 10 << 8) / divisor;
            var points = definition.Points.Select(point => new PgSceneScreenPoint(Project(point.X), Project(point.Y))).ToArray();
            var segments = new List<PgSceneCachedSegment>();
            for (var segment = 0; segment + 1 < points.Length; segment++)
            {
                var first = points[segment]; var last = points[segment + 1];
                var width = Math.Abs(last.X - first.X); var height = Math.Abs(last.Y - first.Y);
                var count = (long)width * height;
                if (count > 4_194_304 || (pixels += count) > 16_777_216)
                    throw Invalid("Generated cache images exceed the source pixel budget.");
                var rgba = count == 0 ? [] : new byte[checked((int)count * 4)];
                for (var y = 0; y < height && width != 0; y++)
                {
                    token.ThrowIfCancellationRequested();
                    for (var x = 0; x < width; x++)
                    {
                        var oriented = last.Y > first.Y ? x : width - 1 - x;
                        if ((long)oriented * height + (long)y * width + ((width + height) >> 1) < count) continue;
                        var offset = (y * width + x) * 4;
                        definition.Color.CopyTo(rgba, offset); rgba[offset + 3] = 255;
                    }
                }
                segments.Add(new(segment, first, last, width, height, count != 0,
                    count == 0 ? null : $"images/point-chains/layer_{group.Layer:D2}_definition_{definition.Index:D2}_segment_{segment:D2}.png",
                    count == 0 ? "" : Convert.ToHexStringLower(SHA256.HashData(rgba)), rgba));
            }
            result.Add(new(group.Layer, definition.Index, definition.Offset, 8, divisor,
                PgSceneRenderer.NativeBounds(definition.Points), definition.Color.ToArray(), points, segments));
        }
        return result;
    }
    private static InvalidDataException Invalid(string message) => new("PG scene: " + message);
}

public sealed record PgSceneCachedPointChain(int Layer, int Definition, int SourceDefinitionOffset,
    int SourceScaleIndex, int ProjectionDivisor, PgSceneScreenPoint NativeBounds, byte[] Color,
    IReadOnlyList<PgSceneScreenPoint> ProjectedPoints, IReadOnlyList<PgSceneCachedSegment> Segments);
public sealed record PgSceneCachedSegment(int Index, PgSceneScreenPoint First, PgSceneScreenPoint Last,
    int Width, int Height, bool Generated, string? File, string RgbaSha256, [property: JsonIgnore] byte[] Pixels)
{
    public int DrawAnchor => 36;
    public byte[] PaletteZeroRgb => [255, 0, 255];
    public bool PaletteZeroTransparent => true;
}
