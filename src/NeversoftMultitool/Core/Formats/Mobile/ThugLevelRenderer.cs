namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>
///     Authored Screen scene preview. Tile/parallax drawing and sprite projection
///     follow the Java renderer; gameplay, collision-selected split sprites and
///     generated shadows are not simulated. Tick means an isolated h(int) call.
/// </summary>
public static class ThugLevelRenderer
{
    public static byte[] RenderTileLayer(ThugLevel level)
    {
        var output = Allocate(level.PixelWidth, level.PixelHeight);
        var sheet = level.TileSet.Image;
        var columns = sheet.Width / 8;
        for (var module = 0; module < level.ModuleIds.Length; module++)
        {
            var tiles = level.TileSet.Modules[level.ModuleIds[module]];
            for (var tile = 0; tile < 8; tile++)
            {
                for (var row = 0; row < 8; row++)
                {
                    var source = ((tiles[tile] / columns * 8 + row) * sheet.Width + tiles[tile] % columns * 8) * 4;
                    var x = module % level.ModuleWidth * 32 + tile % 4 * 8;
                    var y = module / level.ModuleWidth * 16 + tile / 4 * 8 + row;
                    sheet.Pixels.AsSpan(source, 32).CopyTo(output.AsSpan((y * level.PixelWidth + x) * 4, 32));
                }
            }
        }

        return output;
    }

    public static byte[] RenderBackdrop(ThugLevel level, ThugSceneView view)
    {
        var output = Allocate(view.Width, view.Height);
        if (level.Backdrop is not { } image)
        {
            return output;
        }

        var cameraX = view.CameraX >> 2;
        var cameraY = checked(view.CameraY - 120) >> 2;
        for (var y = 0; y < view.Height; y++)
        {
            for (var x = 0; x < view.Width; x++)
            {
                var sourceY = checked(y + cameraY);
                var destination = (y * view.Width + x) * 4;
                if (sourceY < 0 || sourceY >= image.Height)
                {
                    var edge = sourceY < 0 ? 0 : image.Pixels.Length - 4;
                    // Screen.a(short) fills using nibble*16+15, whereas Nokia
                    // RGB444 image pixels expand as nibble*17.
                    for (var channel = 0; channel < 3; channel++)
                    {
                        output[destination + channel] = (byte)(image.Pixels[edge + channel] / 17 * 16 + 15);
                    }

                    output[destination + 3] = 255;
                }
                else
                {
                    var sourceX = (int)(((long)x + cameraX) % image.Width + image.Width) % image.Width;
                    image.Pixels.AsSpan((sourceY * image.Width + sourceX) * 4, 4).CopyTo(output.AsSpan(destination, 4));
                }
            }
        }

        return output;
    }

    public static IReadOnlyList<ThugObjectPose> ResolveObjects(ThugLevelFile file, ThugLevel level, int tick = 0)
    {
        if (tick is < 0 or > 4095)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }

        var programs = new Dictionary<(int Animation, int Sprite, byte Flags), ThugAnimation>();
        var poses = new List<ThugObjectPose>(level.Objects.Count);
        foreach (var item in level.Objects)
        {
            var initialSprite = item.AnimationIndex == 1 ? item.Type : 0;
            var key = (item.AnimationIndex, initialSprite, item.SpawnFlags);
            if (!programs.TryGetValue(key, out var animation))
            {
                animation = file.Sprites.TraceAnimation(item.AnimationIndex, initialSprite: initialSprite,
                    initialFlags: item.SpawnFlags);
                programs.Add(key, animation);
            }

            var frameIndex = tick;
            var cycles = 0;
            if (frameIndex >= animation.Frames.Count && animation.CycleStartFrame is { } start)
            {
                var length = animation.Frames.Count - start;
                cycles = (frameIndex - start) / length;
                frameIndex = start + (frameIndex - start) % length;
            }

            var frame = frameIndex < animation.Frames.Count ? animation.Frames[frameIndex] : null;
            var x = checked(item.X + (frame?.X ?? 0) + cycles * animation.CycleDeltaX);
            var y = checked(item.AdjustedY + (frame?.Y ?? 0) + cycles * animation.CycleDeltaY);
            var flags = frame?.Flags ?? item.SpawnFlags;
            poses.Add(new ThugObjectPose(item.Index, frame?.SpriteIndex, x, y, item.Depth,
                x - item.Depth, y + item.Depth + level.PixelHeight + file.ObjectTypes[item.Type].Fields[1],
                flags, frame?.EventFlags ?? 0, frame == null, frame != null && (flags & 3) == 0));
        }

        return poses;
    }

    /// <summary>Native non-player depth/X sort and type-dependent player insertion.</summary>
    public static IReadOnlyList<ThugObjectPose> GetDrawOrder(ThugLevelFile file, ThugLevel level,
        IReadOnlyList<ThugObjectPose> poses)
    {
        var player = poses.LastOrDefault(pose => level.Objects[pose.ObjectIndex].Type == 0);
        var sorted = poses.Where(pose => pose != player && !pose.Deleted)
            .OrderBy(pose => pose.Depth).ThenBy(pose => pose.X).ToList();
        if (player == null || player.Deleted)
        {
            return sorted;
        }

        var insert = sorted.Count;
        while (insert > 0)
        {
            var other = sorted[insert - 1];
            var type = level.Objects[other.ObjectIndex].Type;
            var fields = file.ObjectTypes[type].Fields;
            var threshold = other.Depth + fields[6];
            var subtract = type switch
            {
                1 or 4 or 5 or 16 or 17 => true,
                3 or 6 or 12 or 15 or 18 => player.X > other.X - fields[2],
                10 or 11 or 13 or 14 => player.X > other.X - fields[2] + fields[3],
                7 or 8 or 9 => false,
                _ => player.X > other.X
            };
            if (subtract)
            {
                threshold -= fields[7];
            }

            if (player.Depth >= threshold)
            {
                break;
            }

            insert--;
        }

        sorted.Insert(insert, player);
        return sorted;
    }

    public static byte[] RenderObjects(ThugLevelFile file, IReadOnlyList<ThugObjectPose> drawOrder, ThugSceneView view)
    {
        var output = Allocate(view.Width, view.Height);
        foreach (var pose in drawOrder)
        {
            if (!pose.Visible || pose.SpriteIndex is not { } index)
            {
                continue;
            }

            var sprite = file.Sprites.Sprites[index];
            var flip = (pose.Flags & 4) != 0;
            var left = checked(pose.ScreenX - view.CameraX + (flip ? sprite.OriginX - sprite.Width : -sprite.OriginX));
            var top = checked(pose.ScreenY - view.CameraY - sprite.OriginY);
            for (var y = Math.Max(0, -top); y < Math.Min(sprite.Height, view.Height - top); y++)
            {
                for (var x = Math.Max(0, -left); x < Math.Min(sprite.Width, view.Width - left); x++)
                {
                    var sourceX = flip ? sprite.Width - x - 1 : x;
                    Blend(sprite.Pixels.AsSpan((y * sprite.Width + sourceX) * 4, 4),
                        output.AsSpan(((top + y) * view.Width + left + x) * 4, 4));
                }
            }
        }

        return output;
    }

    public static ThugSceneLayers Render(ThugLevelFile file, ThugLevel level, ThugSceneView view, int tick = 0)
    {
        var fullTiles = RenderTileLayer(level);
        var tiles = view is { CameraX: 0, CameraY: 0 } && view.Width == level.PixelWidth &&
                    view.Height == level.PixelHeight
            ? fullTiles
            : CropTiles(fullTiles, level, view);

        var backdrop = RenderBackdrop(level, view);
        var poses = ResolveObjects(file, level, tick);
        var order = GetDrawOrder(file, level, poses);
        var objects = RenderObjects(file, order, view);
        var composite = (byte[])backdrop.Clone();
        for (var offset = 0; offset < composite.Length; offset += 4)
        {
            Blend(tiles.AsSpan(offset, 4), composite.AsSpan(offset, 4));
            Blend(objects.AsSpan(offset, 4), composite.AsSpan(offset, 4));
        }

        return new ThugSceneLayers(tiles, backdrop, objects, composite, poses,
            order.Select(pose => pose.ObjectIndex).ToArray());
    }

    private static byte[] CropTiles(byte[] fullTiles, ThugLevel level, ThugSceneView view)
    {
        var tiles = Allocate(view.Width, view.Height);
        var left = Math.Max(0L, -(long)view.CameraX);
        var right = Math.Min(view.Width, (long)level.PixelWidth - view.CameraX);
        if (right <= left)
        {
            return tiles;
        }
        var rowBytes = (int)(right - left) * 4;
        var destinationX = (int)left;
        var sourceX = view.CameraX + destinationX;
        for (var y = 0; y < view.Height; y++)
        {
            var sourceY = (long)y + view.CameraY;
            if (sourceY < 0 || sourceY >= level.PixelHeight)
            {
                continue;
            }
            fullTiles.AsSpan(((int)sourceY * level.PixelWidth + sourceX) * 4, rowBytes)
                .CopyTo(tiles.AsSpan((y * view.Width + destinationX) * 4, rowBytes));
        }
        return tiles;
    }

    private static byte[] Allocate(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > 16 * 1024 * 1024)
        {
            throw new InvalidDataException("THUG scene view exceeds sixteen megapixels or has invalid dimensions.");
        }

        return new byte[checked(width * height * 4)];
    }

    private static void Blend(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var alpha = source[3];
        if (alpha == 0)
        {
            return;
        }

        if (alpha == 255 || destination[3] == 0)
        {
            source.CopyTo(destination);
            return;
        }

        var combined = alpha * 255 + destination[3] * (255 - alpha);
        for (var channel = 0; channel < 3; channel++)
        {
            destination[channel] = (byte)((source[channel] * alpha * 255 +
                                           destination[channel] * destination[3] * (255 - alpha) + combined / 2) /
                                          combined);
        }

        destination[3] = (byte)((combined + 127) / 255);
    }
}
