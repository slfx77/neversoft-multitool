namespace NeversoftMultitool.Core.Formats.Mobile;

internal sealed class ThawSkaterRenderBudget
{
    private readonly int _maximumPixels, _maximumOperations;
    private readonly long _maximumRasterPixels;
    private int _operations;
    private long _pixels, _rasterPixels;

    public ThawSkaterRenderBudget(int maximumPixels = 16 * 1024 * 1024, int maximumOperations = 100_000,
        long maximumRasterPixels = 64 * 1024 * 1024)
    {
        if (maximumPixels is <= 0 or > 16 * 1024 * 1024 || maximumOperations is <= 0 or > 100_000 ||
            maximumRasterPixels is <= 0 or > 64 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumPixels));
        }

        _maximumPixels = maximumPixels;
        _maximumOperations = maximumOperations;
        _maximumRasterPixels = maximumRasterPixels;
    }

    public void AllocateCanvas(int width, int height)
    {
        if (width <= 0 || height <= 0 || (_pixels += (long)width * height) > _maximumPixels)
        {
            throw new InvalidDataException("THAW skater pose output exceeds its aggregate pixel budget.");
        }
    }

    public void Draw(int width, int height)
    {
        if (++_operations > _maximumOperations)
        {
            throw new InvalidDataException("THAW skater pose draw operations exceed their aggregate budget.");
        }

        if (width > 0 && height > 0)
        {
            _rasterPixels += (long)width * height;
        }

        if (_rasterPixels > _maximumRasterPixels)
        {
            throw new InvalidDataException("THAW skater pose raster work exceeds its aggregate budget.");
        }
    }
}
