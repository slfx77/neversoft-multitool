using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Down2Mobile THPS4 BOX bounds, SEQ frame lists and horizontal PNG cells.</summary>
public sealed class Thps4J2MeSpriteFile
{
    private Thps4J2MeSpriteFile(int cellWidth, int cellHeight, int boxBytes, byte[] starts,
        IReadOnlyList<Thps4J2MeSprite> sprites, IReadOnlyList<Thps4J2MeAnimation> animations)
    {
        CellWidth = cellWidth;
        CellHeight = cellHeight;
        BoxBytes = boxBytes;
        RawStarts = starts;
        Sprites = sprites;
        Animations = animations;
    }

    public int CellWidth { get; }
    public int CellHeight { get; }
    public int BoxBytes { get; }
    public IReadOnlyList<byte> RawStarts { get; }
    public IReadOnlyList<Thps4J2MeSprite> Sprites { get; }
    public IReadOnlyList<Thps4J2MeAnimation> Animations { get; }

    public static Thps4J2MeSpriteFile Read(AssetSource source)
    {
        var stem = Path.GetFileNameWithoutExtension(source.EntryName);
        var (width, height) = GetCellSize(stem);
        var box = source.ReadBytes();
        // The shipped loader consumes exactly four InputStream.read() calls per declared BOX.
        // Only use that behavior on irregular files when their original loader and draw code are present.
        var retailClipping = box.Length > 0 && box.Length != 1 + 4 * box[0] &&
                             Thps4J2MeSceneFile.HasOriginalSpriteReader(source);
        return Parse(box, ReadCompanion(source, stem + ".seq"), ReadCompanion(source, stem + ".png"),
            width, height, retailClipping);
    }

    internal static byte[] ReadCompanion(AssetSource source, string name) =>
        (source is ArchiveAssetSource ? source.TryReadRelativeCompanion(name) : source.TryReadCompanion(name))
        ?? throw new InvalidDataException($"THPS4 J2ME companion {name} is missing.");

    public static (int Width, int Height) GetCellSize(string stem) =>
        CellSize(stem) ?? throw new NotSupportedException($"No verified THPS4 J2ME cell size for {stem}.");

    internal static bool IsSpriteTable(string name) =>
        Path.GetExtension(name).Equals(".box", StringComparison.OrdinalIgnoreCase) &&
        CellSize(Path.GetFileNameWithoutExtension(name)) is not null;

    private static (int Width, int Height)? CellSize(string stem)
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
            _ => null
        };
    }

    public static Thps4J2MeSpriteFile Parse(byte[] box, byte[] seq, byte[] png, int cellWidth, int cellHeight) =>
        Parse(box, seq, png, cellWidth, cellHeight, false);

    private static Thps4J2MeSpriteFile Parse(byte[] box, byte[] seq, byte[] png, int cellWidth, int cellHeight,
        bool retailClipping)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(seq);
        ArgumentNullException.ThrowIfNull(png);
        if (cellWidth is <= 0 or > 2048 || cellHeight is <= 0 or > 2048)
        {
            throw new ArgumentOutOfRangeException(nameof(cellWidth), "Sprite cell dimensions must be within 1..2048.");
        }

        if (box.Length == 0 || box[0] == 0 || !retailClipping && box.Length != 1 + 4 * box[0])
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

        var sprites = new List<Thps4J2MeSprite>(box[0]);
        for (var index = 0; index < box[0]; index++)
        {
            var offset = 1 + index * 4;
            var x = SignedBoxByte(offset);
            var y = SignedBoxByte(offset + 1);
            var width = SignedBoxByte(offset + 2);
            var height = SignedBoxByte(offset + 3);
            var sourceX = index * cellWidth;
            if (!retailClipping && (width <= 0 || height <= 0 || sourceX + width > sheet.Width || height > sheet.Height))
            {
                throw new InvalidDataException(
                    $"THPS4 sprite {index} has invalid signed dimensions or exceeds its PNG.");
            }

            // j.a sets a clip in destination coordinates, then draws the entire offset sheet.
            // A wide clip can expose its next column. Outside the sheet the destination stays transparent.
            var pixels = new byte[Math.Max(0, width) * Math.Max(0, height) * 4];
            var copyWidth = Math.Min(Math.Max(0, width), sheet.Width - sourceX);
            for (var row = 0; copyWidth > 0 && row < Math.Min(height, sheet.Height); row++)
            {
                sheet.Pixels!.AsSpan((row * sheet.Width + sourceX) * 4, copyWidth * 4)
                    .CopyTo(pixels.AsSpan(row * width * 4));
            }

            sprites.Add(new Thps4J2MeSprite(index, x, y, width, height, sourceX, pixels));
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
        var animations = new List<Thps4J2MeAnimation>(starts.Length);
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

            animations.Add(new Thps4J2MeAnimation(index, frames));
        }

        if (cursor != seq.Length)
        {
            throw new InvalidDataException("THPS4 SEQ has bytes beyond the loader's final sequence.");
        }

        return new Thps4J2MeSpriteFile(cellWidth, cellHeight, box.Length, starts, sprites, animations);

        int SignedBoxByte(int index) => index < box.Length ? unchecked((sbyte)box[index]) : -1;
    }

    public Thps4J2MeCanvas GetCanvas(Thps4J2MeAnimation animation)
    {
        var frames = animation.Frames.Select(index => Sprites[index]).Where(sprite => sprite.Pixels.Length > 0).ToArray();
        if (frames.Length == 0)
        {
            return new Thps4J2MeCanvas(0, 0, 1, 1);
        }
        var left = frames.Min(frame => frame.X);
        var top = frames.Min(frame => frame.Y);
        return new Thps4J2MeCanvas(left, top, frames.Max(frame => frame.X + frame.Width) - left,
            frames.Max(frame => frame.Y + frame.Height) - top);
    }

    public byte[] RenderFrame(int spriteIndex, Thps4J2MeCanvas canvas)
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
        var pixels = new byte[canvas.Width * canvas.Height * 4];
        if (sprite.Pixels.Length == 0)
        {
            return pixels;
        }
        var x = (long)sprite.X - canvas.X;
        var y = (long)sprite.Y - canvas.Y;
        if (x < 0 || y < 0 || x + sprite.Width > canvas.Width || y + sprite.Height > canvas.Height)
        {
            throw new ArgumentException("Sprite is outside the animation canvas.", nameof(canvas));
        }

        for (var row = 0; row < sprite.Height; row++)
        {
            sprite.Pixels.AsSpan(row * sprite.Width * 4, sprite.Width * 4)
                .CopyTo(pixels.AsSpan(((int)(y + row) * canvas.Width + (int)x) * 4));
        }

        return pixels;
    }
}
