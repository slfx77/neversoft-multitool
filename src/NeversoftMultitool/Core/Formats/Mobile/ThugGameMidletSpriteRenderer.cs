namespace NeversoftMultitool.Core.Formats.Mobile;

public static class ThugGameMidletSpriteRenderer
{
    public static ThugAnimationCanvas GetCanvas(ThugGameMidletSpriteFile file, ThugGameMidletAnimation animation)
    {
        var left = 0;
        var top = 0;
        var right = 1;
        var bottom = 1;
        foreach (var step in animation.Steps)
        {
            var sprite = file.Sprites[step.SpriteIndex];
            left = Math.Min(left, -sprite.OriginX);
            top = Math.Min(top, -sprite.OriginY);
            right = Math.Max(right, sprite.Width - sprite.OriginX);
            bottom = Math.Max(bottom, sprite.Height - sprite.OriginY);
        }

        return new ThugAnimationCanvas(left, top, right - left, bottom - top);
    }

    public static byte[] RenderStep(ThugGameMidletSpriteFile file, ThugGameMidletAnimationStep step,
        ThugAnimationCanvas canvas)
    {
        if (canvas.Width <= 0 || canvas.Height <= 0 || (long)canvas.Width * canvas.Height > 1024 * 1024)
        {
            throw new InvalidDataException("THUG GameMIDlet animation canvas exceeds one megapixel.");
        }

        var sprite = file.Sprites[step.SpriteIndex];
        var left = -sprite.OriginX - canvas.Left;
        var top = -sprite.OriginY - canvas.Top;
        if (left < 0 || top < 0 || left + sprite.Width > canvas.Width || top + sprite.Height > canvas.Height)
        {
            throw new InvalidDataException("THUG GameMIDlet sprite exceeds the supplied canvas.");
        }

        var pixels = new byte[canvas.Width * canvas.Height * 4];
        for (var row = 0; row < sprite.Height; row++)
        {
            sprite.Pixels.AsSpan(row * sprite.Width * 4, sprite.Width * 4)
                .CopyTo(pixels.AsSpan(((top + row) * canvas.Width + left) * 4, sprite.Width * 4));
        }

        return pixels;
    }
}
