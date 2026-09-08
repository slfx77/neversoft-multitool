using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Down2Mobile THPS4 BOX bounds, SEQ frame lists and horizontal PNG cells.</summary>
public sealed class Thps4J2meSpriteFile
{
    private Thps4J2meSpriteFile(int cellWidth, int cellHeight, byte[] starts,
        IReadOnlyList<Thps4J2meSprite> sprites, IReadOnlyList<Thps4J2meAnimation> animations)
    {
        CellWidth = cellWidth;
        CellHeight = cellHeight;
        RawStarts = starts;
        Sprites = sprites;
        Animations = animations;
    }

    public int CellWidth { get; }
    public int CellHeight { get; }
    public IReadOnlyList<byte> RawStarts { get; }
    public IReadOnlyList<Thps4J2meSprite> Sprites { get; }
    public IReadOnlyList<Thps4J2meAnimation> Animations { get; }

    public static Thps4J2meSpriteFile Read(AssetSource source)
    {
        var stem = Path.GetFileNameWithoutExtension(source.EntryName);
        var (width, height) = GetCellSize(stem);
        return Parse(source.ReadBytes(), Companion(stem + ".seq"), Companion(stem + ".png"), width, height);

        byte[] Companion(string name)
        {
            return source.TryReadCompanion(name)
                   ?? throw new InvalidDataException($"THPS4 J2ME companion {name} is missing.");
        }
    }

    public static (int Width, int Height) GetCellSize(string stem)
    {
        // c.b() constructs j objects with these dimensions; b.k/b.aC hold
        // the five ss sheet sizes. BOX width is a clip width, not the stride.
        return stem.ToLowerInvariant() switch
        {
            "tl" or "tr" => (25, 29),
            "hb" => (34, 14),
            "vb" => (9, 33),
            "ss1l" or "ss1r" => (23, 20),
            "ss2l" or "ss2r" => (24, 17),
            "ss3l" or "ss3r" => (24, 18),
            "ss4l" or "ss4r" => (20, 26),
            "ss5l" or "ss5r" => (20, 19),
            _ => throw new NotSupportedException($"No verified THPS4 J2ME cell size for {stem}.")
        };
    }

    public static Thps4J2meSpriteFile Parse(byte[] box, byte[] seq, byte[] png, int cellWidth, int cellHeight)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(seq);
        ArgumentNullException.ThrowIfNull(png);
        if (cellWidth is <= 0 or > 2048 || cellHeight is <= 0 or > 2048)
        {
            throw new ArgumentOutOfRangeException(nameof(cellWidth), "Sprite cell dimensions must be within 1..2048.");
        }

        if (box.Length == 0 || box[0] == 0 || box.Length != 1 + 4 * box[0])
        {
            throw new InvalidDataException(
                $"THPS4 BOX length is {box.Length}; expected {(box.Length == 0 ? 1 : 1 + 4 * box[0])}. Source bytes are not repaired.");
        }

        var image = StandardImageFile.Parse(png);
        if (!image.Success || image.Textures.Count != 1 || image.Textures[0].Pixels == null)
        {
            throw new InvalidDataException($"THPS4 sprite sheet could not be decoded: {image.ErrorMessage}");
        }

        var sheet = image.Textures[0];
        if (sheet.Width % cellWidth != 0 || sheet.Width / cellWidth < box[0] || sheet.Height != cellHeight)
        {
            throw new InvalidDataException("THPS4 sprite records exceed the verified single-row sheet layout.");
        }

        var sprites = new List<Thps4J2meSprite>(box[0]);
        for (var index = 0; index < box[0]; index++)
        {
            var offset = 1 + index * 4;
            var x = (sbyte)box[offset];
            var y = (sbyte)box[offset + 1];
            var width = (sbyte)box[offset + 2];
            var height = (sbyte)box[offset + 3];
            var sourceX = index * cellWidth;
            if (width <= 0 || height <= 0 || sourceX + width > sheet.Width || height > sheet.Height)
            {
                throw new InvalidDataException(
                    $"THPS4 sprite {index} has invalid signed dimensions or exceeds its PNG.");
            }

            var pixels = new byte[width * height * 4];
            for (var row = 0; row < height; row++)
            {
                sheet.Pixels!.AsSpan((row * sheet.Width + sourceX) * 4, width * 4)
                    .CopyTo(pixels.AsSpan(row * width * 4));
            }

            sprites.Add(new Thps4J2meSprite(index, x, y, width, height, sourceX, pixels));
        }

        if (seq.Length < 3 || seq[0] < 2 || seq.Length < seq[0] + 1)
        {
            throw new InvalidDataException("THPS4 SEQ requires at least two sequences and a complete start table.");
        }

        var starts = seq.AsSpan(1, seq[0]).ToArray();
        var lengths = new int[starts.Length];
        for (var index = 0; index < lengths.Length - 1; index++)
        {
            lengths[index] = unchecked((sbyte)(starts[index + 1] - starts[index]));
        }
        // i.a(String,g) derives the final length from the preceding one. It
        // reads frame data sequentially; offsets are not arbitrary seek targets.
        lengths[^1] = lengths[^2];
        var cursor = 1 + starts.Length;
        var animations = new List<Thps4J2meAnimation>(starts.Length);
        for (var index = 0; index < starts.Length; index++)
        {
            var length = lengths[index];
            if (length <= 0 || length > seq.Length - cursor)
            {
                throw new InvalidDataException($"THPS4 sequence {index} has an invalid signed length or is truncated.");
            }

            var frames = new int[length];
            for (var tick = 0; tick < length; tick++)
            {
                var frame = (sbyte)seq[cursor++];
                if (frame < 0 || frame >= sprites.Count)
                {
                    throw new InvalidDataException($"THPS4 sequence {index} refers to invalid sprite {frame}.");
                }

                frames[tick] = frame;
            }

            animations.Add(new Thps4J2meAnimation(index, frames));
        }

        if (cursor != seq.Length)
        {
            throw new InvalidDataException("THPS4 SEQ has bytes beyond the loader's final sequence.");
        }

        return new Thps4J2meSpriteFile(cellWidth, cellHeight, starts, sprites, animations);
    }

    public Thps4J2meCanvas GetCanvas(Thps4J2meAnimation animation)
    {
        var frames = animation.Frames.Select(index => Sprites[index]).ToArray();
        var left = frames.Min(frame => frame.X);
        var top = frames.Min(frame => frame.Y);
        return new Thps4J2meCanvas(left, top, frames.Max(frame => frame.X + frame.Width) - left,
            frames.Max(frame => frame.Y + frame.Height) - top);
    }

    public byte[] RenderFrame(int spriteIndex, Thps4J2meCanvas canvas)
    {
        if (spriteIndex < 0 || spriteIndex >= Sprites.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(spriteIndex));
        }

        if (canvas.Width <= 0 || canvas.Height <= 0 || (long)canvas.Width * canvas.Height > 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(canvas));
        }

        var sprite = Sprites[spriteIndex];
        var x = (long)sprite.X - canvas.X;
        var y = (long)sprite.Y - canvas.Y;
        if (x < 0 || y < 0 || x + sprite.Width > canvas.Width || y + sprite.Height > canvas.Height)
        {
            throw new ArgumentException("Sprite is outside the animation canvas.", nameof(canvas));
        }

        var pixels = new byte[canvas.Width * canvas.Height * 4];
        for (var row = 0; row < sprite.Height; row++)
        {
            sprite.Pixels.AsSpan(row * sprite.Width * 4, sprite.Width * 4)
                .CopyTo(pixels.AsSpan(((int)(y + row) * canvas.Width + (int)x) * 4));
        }

        return pixels;
    }
}
