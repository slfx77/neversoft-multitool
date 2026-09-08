namespace NeversoftMultitool.Core.Formats.Mobile;

internal sealed record ThawRenderLimits(int CanvasPixels, int Operations, long RasterPixels)
{
    public static ThawRenderLimits Default { get; } = new(16 * 1024 * 1024, 100_000, 64 * 1024 * 1024);

    public void Validate()
    {
        if (CanvasPixels is <= 0 or > 16 * 1024 * 1024 || Operations is <= 0 or > 100_000 ||
            RasterPixels is <= 0 or > 64 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(CanvasPixels));
        }
    }
}
