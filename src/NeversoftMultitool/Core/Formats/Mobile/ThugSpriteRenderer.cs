namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Relative sprite animation preview, preserving Screen's origins and horizontal flip.</summary>
public static class ThugSpriteRenderer
{
    public static ThugAnimationCanvas GetCanvas(ThugSpriteFile file, ThugAnimation animation)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(animation);
        var left = 0;
        var top = 0;
        var right = 1;
        var bottom = 1;
        foreach (var frame in animation.Frames)
        {
            if (frame.SpriteIndex is not { } index)
            {
                continue;
            }

            var sprite = file.Sprites[index];
            var x = frame.X + (frame.FlipHorizontal ? sprite.OriginX - sprite.Width : -sprite.OriginX);
            var y = frame.Y - sprite.OriginY;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x + sprite.Width);
            bottom = Math.Max(bottom, y + sprite.Height);
        }

        var width = checked(right - left);
        var height = checked(bottom - top);
        if ((long)width * height > 4 * 1024 * 1024)
        {
            throw new InvalidDataException("THUG animation preview exceeds four megapixels.");
        }

        return new ThugAnimationCanvas(left, top, width, height);
    }

    public static byte[] RenderFrame(ThugSpriteFile file, ThugAnimationFrame frame, ThugAnimationCanvas canvas)
    {
        if (canvas.Width <= 0 || canvas.Height <= 0 || (long)canvas.Width * canvas.Height > 4 * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(canvas));
        }

        var output = new byte[checked(canvas.Width * canvas.Height * 4)];
        if (frame.SpriteIndex is not { } index)
        {
            return output;
        }

        var sprite = file.Sprites[index];
        var left = frame.X + (frame.FlipHorizontal ? sprite.OriginX - sprite.Width : -sprite.OriginX) - canvas.Left;
        var top = frame.Y - sprite.OriginY - canvas.Top;
        if (left < 0 || top < 0 || left + sprite.Width > canvas.Width || top + sprite.Height > canvas.Height)
        {
            throw new InvalidDataException("THUG sprite lies outside the supplied animation canvas.");
        }

        for (var y = 0; y < sprite.Height; y++)
        {
            for (var x = 0; x < sprite.Width; x++)
            {
                var sourceX = frame.FlipHorizontal ? sprite.Width - 1 - x : x;
                sprite.Pixels.AsSpan((y * sprite.Width + sourceX) * 4, 4)
                    .CopyTo(output.AsSpan(((top + y) * canvas.Width + left + x) * 4, 4));
            }
        }

        return output;
    }
}
