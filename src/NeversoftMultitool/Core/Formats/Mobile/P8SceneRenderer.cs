namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Static front-plane authored layers. Does not simulate the skater, gameplay or camera tracking.</summary>
public static class P8SceneRenderer
{
    public static P8SceneBounds GetBounds(P8SceneFile file, P8Level level)
    {
        var commands = Commands(file, level);
        if (commands.Count == 0)
        {
            return new P8SceneBounds(0, 0, file.ViewportWidth, file.ViewportHeight);
        }

        return new P8SceneBounds(commands.Min(item => item.Left), commands.Min(item => item.Top),
            commands.Max(item => item.Right), commands.Max(item => item.Bottom));
    }

    public static P8SceneView Overview(P8SceneBounds bounds, int maximumAxis = 2048)
    {
        if (maximumAxis is < 64 or > 2048)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumAxis));
        }

        var width = checked(bounds.Right - bounds.Left);
        var height = checked(bounds.Bottom - bounds.Top);
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("P8 scene bounds are empty.");
        }

        var scale = Math.Max(1, Math.Max((width - 1) / maximumAxis + 1, (height - 1) / maximumAxis + 1));
        return new P8SceneView(bounds.Left, bounds.Top, (width - 1) / scale + 1, (height - 1) / scale + 1, scale);
    }

    public static P8SceneRender Render(P8SceneFile file, P8Level level, P8SceneView view)
    {
        Preflight(file, level, view);
        var layers = Enumerable.Range(0, 5).Select(_ => new byte[view.Width * view.Height * 4]).ToArray();
        var backdrop = new byte[view.Width * view.Height * 4];
        var environment = file.Environments[level.Environment];
        for (var y = 0; y < view.Height; y++)
        {
            for (var x = 0; x < view.Width; x++)
            {
                WriteColor(backdrop, (y * view.Width + x) * 4,
                view.Y + y * view.Scale < file.ViewportHeight / 2 ? environment.UpperColor : environment.LowerColor);
            }
        }

        foreach (var command in Commands(file, level))
        {
            var x0 = Math.Clamp(Ceil(command.Left - view.X, view.Scale), 0, view.Width);
            var x1 = Math.Clamp(Ceil(command.Right - view.X, view.Scale), 0, view.Width);
            var y0 = Math.Clamp(Ceil(command.Top - view.Y, view.Scale), 0, view.Height);
            var y1 = Math.Clamp(Ceil(command.Bottom - view.Y, view.Scale), 0, view.Height);
            var output = layers[command.Layer];
            for (var y = y0; y < y1; y++)
            {
                for (var x = x0; x < x1; x++)
                {
                    var px = view.X + x * view.Scale;
                    var py = view.Y + y * view.Scale;
                    var destination = (y * view.Width + x) * 4;
                    if (command.Triangle is { } triangle && !InTriangle(px, py, triangle))
                    {
                        continue;
                    }

                    if (command.Image is not { } image)
                    {
                        WriteColor(output, destination, command.Color);
                        continue;
                    }

                    var sx = px - command.ImageX;
                    var sy = py - command.ImageY;
                    if (command.Tiled)
                    {
                        sx %= image.Width;
                        sy %= image.Height;
                    }

                    if (sx < 0 || sy < 0 || sx >= image.Width || sy >= image.Height)
                    {
                        continue;
                    }

                    var source = (sy * image.Width + sx) * 4;
                    if (image.Pixels[source + 3] != 0)
                    {
                        image.Pixels.AsSpan(source, 4).CopyTo(output.AsSpan(destination, 4));
                    }
                }
            }
        }

        var composite = (byte[])backdrop.Clone();
        foreach (var layer in layers)
        {
            for (var pixel = 0; pixel < layer.Length; pixel += 4)
            {
                if (layer[pixel + 3] != 0)
                {
                    layer.AsSpan(pixel, 4).CopyTo(composite.AsSpan(pixel, 4));
                }
            }
        }

        return new P8SceneRender(backdrop, layers, composite);
    }

    public static void Preflight(P8SceneFile file, P8Level level, P8SceneView view)
    {
        if (view.Width is < 1 or > 2048 || view.Height is < 1 or > 2048 || view.Scale is < 1 or > 65536 ||
            Math.Abs((long)view.X) > 16_777_216 || Math.Abs((long)view.Y) > 16_777_216)
        {
            throw new InvalidDataException("P8 scene view exceeds the preview budget.");
        }

        _ = checked(view.X + view.Width * view.Scale);
        _ = checked(view.Y + view.Height * view.Scale);
        long work = 0;
        foreach (var command in Commands(file, level))
        {
            var x0 = Math.Clamp(Ceil(command.Left - view.X, view.Scale), 0, view.Width);
            var x1 = Math.Clamp(Ceil(command.Right - view.X, view.Scale), 0, view.Width);
            var y0 = Math.Clamp(Ceil(command.Top - view.Y, view.Scale), 0, view.Height);
            var y1 = Math.Clamp(Ceil(command.Bottom - view.Y, view.Scale), 0, view.Height);
            work += (long)(x1 - x0) * (y1 - y0);
            if (work > 67_108_864)
            {
                throw new InvalidDataException("P8 scene exceeds the raster work budget.");
            }
        }
    }

    private static List<Primitive> Commands(P8SceneFile file, P8Level level)
    {
        var result = new List<Primitive>();
        var images = file.Images.ToDictionary(image => (image.Slot, image.Id));
        foreach (var image in file.GeneratedSlopeImages)
        {
            images[(image.Slot, image.Id)] = image.AsRenderImage();
        }

        var types = file.ObjectTypes.ToDictionary(type => (type.Layer, type.Id));
        var environment = file.Environments[level.Environment];
        var patterns = environment.Patterns.ToDictionary(pattern => pattern.TypeId);
        var presentSlots = file.Images.Select(image => image.Slot).ToHashSet();

        P8SceneImage? Image(int layer, int id)
        {
            if (!presentSlots.Contains(layer))
            {
                return null; // Source accessor tolerates a null whole bank.
            }

            if (!images.TryGetValue((layer, id), out var image))
            {
                throw new InvalidDataException("P8 drawing references an out-of-range logical image.");
            }

            return image.Missing ? null : image;
        }

        int X(int layer, int coordinate)
        {
            return checked(file.ViewportWidth / 2 + (int)((long)coordinate * 256 /
                                                          (((long)file.Projection * file.Scales[layer + 1].X) >> 8)));
        }

        int Y(int layer, int coordinate)
        {
            return checked(file.ViewportHeight / 2 + (int)((long)coordinate * 256 /
                                                           (((long)file.Projection * file.Scales[layer + 1].Y) >> 8)));
        }

        void Add(Primitive primitive)
        {
            if (primitive.Right <= primitive.Left || primitive.Bottom <= primitive.Top)
            {
                return;
            }

            if (result.Count >= 100_000 || new[] { primitive.Left, primitive.Top, primitive.Right, primitive.Bottom }
                    .Any(value => Math.Abs((long)value) > 16_777_216))
            {
                throw new InvalidDataException("P8 scene primitives exceed preview bounds.");
            }

            result.Add(primitive);
        }

        void Sprite(int layer, int id, int x, int y, int clipLeft = int.MinValue, int clipRight = int.MaxValue)
        {
            if (Image(layer, id) is not { } image)
            {
                return;
            }

            Add(new Primitive(layer, Math.Max(x, clipLeft), y, Math.Min(checked(x + image.Width), clipRight),
                checked(y + image.Height),
                image, x, y, false, 0, null));
        }

        void Fill(int layer, int left, int top, int right, int bottom, int color)
        {
            Add(new Primitive(layer, left, top, right, bottom, null, 0, 0, false, color, null));
        }

        void Triangle(int layer, int color, int ax, int ay, int bx, int by, int cx, int cy)
        {
            Add(new Primitive(layer, Math.Min(ax, Math.Min(bx, cx)), Math.Min(ay, Math.Min(by, cy)),
                checked(Math.Max(ax, Math.Max(bx, cx)) + 1), checked(Math.Max(ay, Math.Max(by, cy)) + 1),
                null, 0, 0, false, color, new TrianglePoints(ax, ay, bx, by, cx, cy)));
        }

        for (var layer = 0; layer < 5; layer++)
        {
            if (!file.EnabledLayers[layer] || layer == 3)
            {
                continue; // Native layer 3 draws the simulated skater.
            }

            if (environment.DisplayLayer == layer)
            {
                foreach (var placement in level.Placements.Where(item => item.Layer == environment.SourceLayer))
                {
                    var type = types[(placement.Layer, placement.TypeId)];
                    if ((type.Flags & 1) == 0 || !patterns.TryGetValue(placement.TypeId, out var pattern))
                    {
                        continue;
                    }

                    var left = X(layer, placement.X);
                    var top = Y(layer, placement.Y);
                    var right = X(layer, placement.X + placement.Width);
                    var bottom = Y(layer, placement.Y + placement.Height);
                    var period = (pattern.PeriodFraction * file.ViewportWidth) >> 8;
                    var tangent = (type.Flags & 2) != 0 && type.Angle is > -90 and < 90 && type.Angle % 90 != 0
                        ? (Sin(type.Angle) << 10) / Cos(type.Angle)
                        : 0;
                    var slopeStart = tangent == 0 ? 0 : Math.Max(0, right - left + ((bottom - top) << 10) / tangent);
                    if ((long)(right - left) / period * pattern.Parts.Count > 100_000)
                    {
                        throw new InvalidDataException("P8 decoration repeats exceed the preview budget.");
                    }

                    for (var origin = left; origin < right; origin += period)
                    {
                        foreach (var part in pattern.Parts)
                        {
                            if (Image(layer, part.ImageId) is not { } image)
                            {
                                continue;
                            }

                            var x = origin + ((part.XFraction * period) >> 8);
                            if (x >= right)
                            {
                                continue;
                            }

                            var y = top + ((part.YFraction * period) >> 8);
                            if (x - left > slopeStart)
                            {
                                y -= checked((int)(((long)(x - left - slopeStart) * tangent) >> 10));
                            }

                            Sprite(layer, part.ImageId, x - image.Width / 2, y - image.Height / 2);
                        }
                    }
                }
            }

            foreach (var placement in level.Placements.Where(item => item.Layer == layer))
            {
                var type = types[(layer, placement.TypeId)];
                var image = Image(layer, placement.TypeId);
                var left = X(layer, placement.X);
                var top = Y(layer, placement.Y);
                if ((type.Flags & 1) == 0)
                {
                    if (image != null)
                    {
                        Sprite(layer, placement.TypeId, left - image.Width / 2, top - image.Height + 1);
                    }

                    continue;
                }

                var right = X(layer, placement.X + placement.Width);
                var bottom = Y(layer, placement.Y + placement.Height);
                if ((type.Flags & 2) != 0)
                {
                    var cosine = Cos(type.Angle);
                    var sine = Sin(type.Angle);
                    if (cosine == 0 || sine == 0)
                    {
                        throw new InvalidDataException("P8 slope has an unsupported zero divisor.");
                    }

                    var tangent = type.Angle is 30 or -30 ? 37837 : Math.Abs(((long)sine << 16) / cosine);
                    var width = right + 1 - left;
                    var height = bottom + 1 - top;
                    if (width <= 0 || height <= 0)
                    {
                        continue;
                    }

                    var dx = (int)Math.Min(width, ((long)height << 16) / tangent);
                    var dy = (int)Math.Min(height, (width * tangent) >> 16);
                    var positive = type.Angle > 0;
                    var front = type.Angle is > -90 and < 90;
                    var ox = positive ? 0 : width - dx;
                    var oy = front ? 0 : height - dy;
                    var ax = left + ox;
                    var ay = top + oy;
                    if (file.CachedSlopeCellSize != 0)
                    {
                        if (image == null)
                        {
                            throw new InvalidDataException("P8 cached slope image is absent.");
                        }

                        var tiles = ((long)dx + image.Width - 1) / image.Width;
                        if (tiles > 100_000)
                        {
                            throw new InvalidDataException("P8 slope tile repeats exceed the preview budget.");
                        }
                        // Native setClip covers BOTH the tile and its completing
                        // rectangle. Retain the authored tile phase in world
                        // overviews; output clipping replaces handset x-culling.
                        for (var index = 0; index < tiles; index++)
                        {
                            var tileX = checked(ax + index * image.Width);
                            var tileY = checked(ay + (cosine * sine < 0
                                ? (int)(((long)index * image.Width * tangent) >> 16)
                                : dy - (int)(((long)(index + 1) * image.Width * tangent) >> 16) + 1));
                            Add(new Primitive(layer, Math.Max(tileX, ax), Math.Max(tileY, ay),
                                Math.Min(tileX + image.Width, ax + dx), Math.Min(tileY + image.Height, ay + dy),
                                image, tileX, tileY, false, 0, null));
                            var fillTop = front ? tileY + image.Height : top;
                            // Native uses the original bottom, without +1 here.
                            var fillBottom = front ? bottom : tileY;
                            Fill(layer, Math.Max(tileX, ax), Math.Max(fillTop, ay),
                                Math.Min(tileX + image.Width, ax + dx), Math.Min(fillBottom, ay + dy), type.Color);
                        }
                        // The native helper restores the canvas clip before the
                        // remaining horizontal/vertical rectangle below.
                    }
                    else if (type.Angle > 90)
                    {
                        Triangle(layer, type.Color, ax, ay, ax + dx, ay, ax + dx, ay + dy);
                    }
                    else if (type.Angle > 0)
                    {
                        Triangle(layer, type.Color, ax, ay + dy, ax + dx, ay, ax + dx, ay + dy);
                    }
                    else if (type.Angle > -90)
                    {
                        Triangle(layer, type.Color, ax, ay, ax, ay + dy, ax + dx, ay + dy);
                    }
                    else
                    {
                        Triangle(layer, type.Color, ax, ay, ax, ay + dy, ax + dx, ay);
                    }

                    if (dx != width)
                    {
                        Fill(layer, positive ? left + dx : left, top,
                            positive ? right + 1 : left + width - dx, top + dy, type.Color);
                    }
                    else if (dy != height)
                    {
                        Fill(layer, ax, front ? top + dy : top,
                            ax + dx, front ? bottom + 1 : top + height - dy, type.Color);
                    }
                }
                else if (image == null)
                {
                    Fill(layer, left, top, right, bottom, type.Color);
                }
                else if ((type.Flags & 4) != 0)
                {
                    var leftCap = Image(layer, placement.TypeId + 1)?.Width ?? 0;
                    var rightCap = Image(layer, placement.TypeId + 2)?.Width ?? 0;
                    Sprite(layer, placement.TypeId + 1, left, top);
                    if ((long)(right - left) / image.Width > 100_000)
                    {
                        throw new InvalidDataException("P8 cap repeats exceed the preview budget.");
                    }

                    for (var x = left + leftCap; x < right - rightCap; x += image.Width)
                    {
                        Sprite(layer, placement.TypeId, x, checked(top + (x - left) * type.CapRise / type.CapRun),
                            left + leftCap, right - rightCap);
                    }

                    Sprite(layer, placement.TypeId + 2, right - rightCap,
                        checked(top + (right - rightCap - left) * type.CapRise / type.CapRun));
                }
                else
                {
                    Add(new Primitive(layer, left, top, right, bottom, image, left, top, true, 0, null));
                }
            }
        }

        return result;
    }

    // Integer approximations used by the native Java renderer, including its signed shifts.
    internal static int Sin(int angle)
    {
        angle = Normalize(angle);
        if (angle > 135)
        {
            return Sin(180 - angle);
        }

        if (angle > 45)
        {
            return Cos(angle - 90);
        }

        if (angle < -135)
        {
            return -Sin(angle + 180);
        }

        if (angle < -45)
        {
            return -Cos(angle + 90);
        }

        var x = (angle * 143) >> 3;
        var t = (((x * x) >> 11) * x / 3) >> 10;
        return x - t + ((((t * x) >> 12) * x / 5) >> 10);
    }

    internal static int Cos(int angle)
    {
        angle = Normalize(angle);
        if (angle > 135)
        {
            return -Cos(180 - angle);
        }

        if (angle > 45)
        {
            return Sin(90 - angle);
        }

        if (angle < -135)
        {
            return -Cos(angle + 180);
        }

        if (angle < -45)
        {
            return Sin(90 + angle);
        }

        var x = (angle * 143) >> 3;
        var t = (x * x) >> 11;
        return 1024 - t + ((((t * x / 3) >> 10) * x) >> 12);
    }

    private static int Normalize(int angle)
    {
        angle %= 360;
        return angle switch { > 180 => angle - 360, < -180 => angle + 360, _ => angle };
    }

    private static int Ceil(int value, int divisor)
    {
        return value / divisor + (value % divisor > 0 ? 1 : 0);
    }

    private static void WriteColor(byte[] pixels, int position, int color)
    {
        pixels[position] = (byte)(color >> 16);
        pixels[position + 1] = (byte)(color >> 8);
        pixels[position + 2] = (byte)color;
        pixels[position + 3] = 255;
    }

    private static bool InTriangle(int x, int y, TrianglePoints t)
    {
        static long Cross(int x, int y, int ax, int ay, int bx, int by)
        {
            return (long)(x - ax) * (by - ay) - (long)(y - ay) * (bx - ax);
        }

        var a = Cross(x, y, t.Ax, t.Ay, t.Bx, t.By);
        var b = Cross(x, y, t.Bx, t.By, t.Cx, t.Cy);
        var c = Cross(x, y, t.Cx, t.Cy, t.Ax, t.Ay);
        return !(a < 0 || b < 0 || c < 0) || !(a > 0 || b > 0 || c > 0);
    }

    private sealed record Primitive(
        int Layer,
        int Left,
        int Top,
        int Right,
        int Bottom,
        P8SceneImage? Image,
        int ImageX,
        int ImageY,
        bool Tiled,
        int Color,
        TrianglePoints? Triangle);

    private sealed record TrianglePoints(int Ax, int Ay, int Bx, int By, int Cx, int Cy);
}
